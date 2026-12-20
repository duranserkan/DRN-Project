import { onTestFinished, test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { importStatusMessages, installNotificationEvents } from '../app/ts/drn/drnNotificationEvents.ts';
import { createNotificationStore } from '../app/ts/drn/drnNotifications.ts';
import problem from '../app/ts/drn/drnProblem.ts';

function statusElement(id: string, message: string, persist = true) {
    return {
        dataset: { notificationStatus: id } as DOMStringMap,
        querySelector: () => ({ textContent: message }),
        closest: () => (persist ? null : { dataset: { notificationPersist: 'false' } }),
    };
}

function response(status = 200, contentType = 'text/html', headers: Record<string, string | undefined> = {}) {
    return {
        requestConfig: { triggeringEvent: { isTrusted: true } },
        xhr: {
            status,
            responseText: '',
            getResponseHeader: (name: string) => (name === 'Content-Type' ? contentType : (headers[name] ?? null)),
        },
        shouldSwap: status < 400,
        isError: status >= 400,
    };
}

// Test our event policy with real EventTargets and store. Browser tests own DOM and HTMX integration.
function fixture({
    start = true,
    statuses = [],
}: { start?: boolean; statuses?: ReturnType<typeof statusElement>[] } = {}) {
    const marker = { dataset: { notificationApp: '/app/', notificationOwner: 'account-a' } };
    const document = Object.assign(new EventTarget(), {
        readyState: 'loading',
        querySelector: (selector: string) => (selector === '[data-notification-context]' ? marker : null),
        querySelectorAll: (selector: string) => (selector === '[data-notification-status]' ? statuses : []),
        getElementById: () => null,
        body: {},
    });
    const timers = new Set<symbol>();
    const channels = new Set<Channel>();
    const window = Object.assign(new EventTarget(), {
        setInterval() {
            const id = Symbol();
            timers.add(id);
            return id;
        },
        clearInterval: (id: symbol) => timers.delete(id),
    });
    class Channel {
        onmessage!: (event: { data: { type: string; owner: string } }) => void;
        constructor() {
            channels.add(this);
        }
        postMessage() {}
        close() {
            channels.delete(this);
        }
    }
    let sequence = 0;
    const store = createNotificationStore({
        locks: null,
        storage: () => null,
        now: () => 100_000_000,
        newId: () => `event-${++sequence}`,
    });
    const DRN = {
        Notifications: store,
        ErrorHandler: { reportActionError: vi.fn<IDRN['ErrorHandler']['reportActionError']>() },
        Problem: { ...problem, show: vi.fn<typeof problem.show>(), clear: vi.fn(), clearAll: vi.fn() },
        Toast: { show: vi.fn<IDRN['Toast']['show']>(), cleanup: vi.fn() },
    };
    for (const [name, value] of Object.entries({
        document,
        window,
        DRN,
        BroadcastChannel: Channel,
        location: new URL('https://sample.test/app/'),
    })) {
        const original = Object.getOwnPropertyDescriptor(globalThis, name);
        Object.defineProperty(globalThis, name, { configurable: true, writable: true, value });
        onTestFinished(() => {
            if (original) Object.defineProperty(globalThis, name, original);
            else Reflect.deleteProperty(globalThis, name);
        });
    }
    function emit(name: string, detail: unknown = {}) {
        const event = new CustomEvent(name, { cancelable: true, detail });
        document.dispatchEvent(event);
        return event;
    }
    installNotificationEvents({ install() {}, refresh() {} });
    if (start) emit('DOMContentLoaded');
    return { emit, window, marker, statuses, store, timers, channels, ...DRN };
}

test('storage refresh follows the configured application and malformed request URLs stay out of feedback', () => {
    const { emit, window, store, Problem } = fixture();
    const sync = vi.spyOn(store, 'sync');
    for (const [key, expectedCalls] of [
        ['drn.notifications.v1:/other/', 0],
        ['drn.notifications.v1:/app/', 1],
        [null, 2],
    ] as const) {
        window.dispatchEvent(Object.assign(new Event('storage'), { key }));
        assert.equal(sync.mock.calls.length, expectedCalls);
    }
    const detail = response(422, 'application/problem+json');
    Object.assign(detail.requestConfig, { path: 'https://[?private=value' });
    emit('htmx:beforeSwap', detail);
    assert.equal(Problem.show.mock.calls[0]?.[1]?.operation, 'Request');
});

test('initial account binding preserves requests started before DOMContentLoaded', () => {
    const { emit, Problem } = fixture({ start: false });
    const detail = response();
    emit('htmx:beforeRequest', detail);
    emit('DOMContentLoaded');

    assert.equal(emit('htmx:beforeOnLoad', detail).defaultPrevented, false);
    emit('htmx:afterRequest', detail);
    assert.equal(Problem.clear.mock.calls.length, 1);
});

test('an account change rejects old responses before headers and still accepts new responses', () => {
    const { emit, marker, Problem, Toast } = fixture();
    const previous = response();
    emit('htmx:beforeRequest', previous);
    marker.dataset.notificationOwner = 'account-b';
    emit('htmx:load');

    assert.equal(emit('htmx:beforeOnLoad', previous).defaultPrevented, true);
    emit('showToast', { message: 'Previous account feedback' });
    emit('htmx:beforeSwap', previous);
    emit('htmx:responseError', previous);
    emit('htmx:afterRequest', previous);
    assert.equal(previous.shouldSwap, false);
    assert.equal(Problem.show.mock.calls.length, 0);
    assert.equal(Problem.clear.mock.calls.length, 0);
    assert.equal(Toast.show.mock.calls.length, 0);

    const current = response();
    emit('htmx:beforeRequest', current);
    assert.equal(emit('htmx:beforeOnLoad', current).defaultPrevented, false);
    emit('htmx:afterRequest', current);
    assert.equal(Problem.clear.mock.calls.length, 1);
});

for (const invalidation of ['cross-tab account change', 'store suspension']) {
    test(`${invalidation} blocks tracked/untracked responses, requests and status imports across refreshes`, () => {
        const { emit, window, channels, store, statuses, Problem, Toast } = fixture();
        store.publish({ message: 'Account A feedback' });
        const pending = response(500, 'application/problem+json');
        emit('htmx:beforeRequest', pending);
        if (invalidation === 'cross-tab account change')
            channels
                .values()
                .next()
                .value!.onmessage({ data: { type: 'account', owner: 'account-b' } });
        else store.suspend();
        statuses.push(statusElement('a'.repeat(32), 'Stale status'));
        emit('htmx:load');
        window.dispatchEvent(new Event('pageshow'));

        assert.equal(store.isActive(), false);
        assert.deepEqual(store.list(), []);
        assert.equal(statuses[0]!.dataset.notificationRecorded, undefined);
        assert.equal(emit('htmx:beforeRequest', response()).defaultPrevented, true);
        for (const detail of [pending, response(500, 'application/problem+json')]) {
            assert.equal(emit('htmx:beforeOnLoad', detail).defaultPrevented, true);
            emit('showToast', { message: 'Suspended feedback' });
            emit('htmx:responseError', detail);
        }
        emit('htmx:afterRequest', response());
        assert.equal(Problem.show.mock.calls.length, 0);
        assert.equal(Problem.clear.mock.calls.length, 0);
        assert.equal(Toast.show.mock.calls.length, 0);
        assert.equal(Problem.clearAll.mock.calls.length, 2);
    });
}

test('restoring a page recreates one timer and channel without replaying inline status', () => {
    const { emit, window, channels, timers, store } = fixture({
        statuses: [statusElement('a'.repeat(32), 'Profile updated')],
    });
    window.dispatchEvent(new Event('pagehide'));
    assert.equal(channels.size, 0);
    assert.equal(timers.size, 0);

    window.dispatchEvent(new Event('pageshow'));
    emit('htmx:load');
    assert.equal(channels.size, 1);
    assert.equal(timers.size, 1);
    assert.equal(store.list().length, 1);
});

test('Problem Details suppresses toast headers and presents one failure across HTMX callbacks', () => {
    const { emit, Problem, Toast, ErrorHandler } = fixture();
    const detail = response(409, ' Application/Problem+Json; charset=utf-8 ');
    detail.xhr.responseText = JSON.stringify({ title: 'Category is in use' });
    emit('htmx:beforeOnLoad', detail);
    emit('showToast', { type: 'error', message: 'Duplicate header message' });
    emit('htmx:beforeSwap', detail);
    emit('htmx:responseError', detail);
    emit('htmx:afterRequest', detail);

    assert.equal(detail.shouldSwap, false);
    assert.equal(detail.isError, true);
    assert.equal(Problem.show.mock.calls.length, 1);
    assert.equal(Problem.show.mock.calls[0]?.[0].title, 'Category is in use');
    assert.equal(ErrorHandler.reportActionError.mock.calls.length, 0);
    assert.equal(Problem.clear.mock.calls.length, 0);
    assert.equal(Toast.show.mock.calls.length, 0);
});

for (const [status, contentType, marker, allowed] of [
    [422, 'text/html; charset=utf-8', 'true', true],
    [422, 'text/html', undefined, false],
    [422, 'text/html', 'True', false],
    [422, 'text/plain', 'true', false],
    [500, 'text/html', 'true', false],
] as const) {
    test(`validation swap policy: ${status}, ${contentType}, marker ${marker}`, () => {
        const { emit } = fixture();
        const detail = response(status, contentType, { 'X-DRN-Validation': marker });
        emit('htmx:beforeSwap', detail);
        assert.equal(detail.shouldSwap, allowed);
        assert.equal(detail.isError, !allowed);
    });
}

for (const [event, title] of [
    ['htmx:sendError', 'Connection lost'],
    ['htmx:timeout', 'The request timed out'],
] as const) {
    test(`${event} gives recovery guidance once`, () => {
        const { emit, Problem, ErrorHandler } = fixture();
        const detail = response(0, '');
        emit(event, detail);
        emit('htmx:responseError', detail);
        assert.equal(Problem.show.mock.calls.length, 0);
        assert.equal(ErrorHandler.reportActionError.mock.calls.length, 1);
        const error = ErrorHandler.reportActionError.mock.calls[0]?.[0];
        assert.ok(error instanceof Error);
        assert.equal(error.message, title);
    });
}

test('intentional request aborts do not show failures', () => {
    const { emit, Problem } = fixture();
    emit('htmx:sendAbort', response(0, ''));
    assert.equal(Problem.show.mock.calls.length, 0);
});

test('background request failures stay silent and explicit action opt-in gets a client reference', () => {
    const { emit, Problem, ErrorHandler, Toast } = fixture();
    for (const event of ['htmx:responseError', 'htmx:sendError', 'htmx:timeout']) {
        emit(event, { ...response(500), requestConfig: {} });
    }
    emit('htmx:beforeOnLoad', { ...response(500), requestConfig: {} });
    emit('showToast', { type: 'error', message: 'Background failure' });
    assert.equal(Problem.show.mock.calls.length, 0);
    assert.equal(ErrorHandler.reportActionError.mock.calls.length, 0);
    assert.equal(Toast.show.mock.calls.length, 0);

    emit('htmx:sendError', {
        ...response(0),
        requestConfig: {
            elt: {
                closest: (selector: string) =>
                    selector === '[data-notification-user-action]'
                        ? { dataset: { notificationUserAction: 'true' } }
                        : null,
            },
        },
    });
    assert.equal(ErrorHandler.reportActionError.mock.calls.length, 1);
});

test('explicit background marking suppresses even a trusted action event', () => {
    const { emit, Problem, ErrorHandler } = fixture();
    const requestConfig = {
        triggeringEvent: { isTrusted: true },
        elt: {
            closest: (selector: string) =>
                selector === '[data-notification-user-action]'
                    ? { dataset: { notificationUserAction: 'false' } }
                    : null,
        },
    };
    emit('htmx:responseError', { ...response(500), requestConfig });
    emit('htmx:timeout', { ...response(0), requestConfig });
    assert.equal(Problem.show.mock.calls.length, 0);
    assert.equal(ErrorHandler.reportActionError.mock.calls.length, 0);
});

for (const contentType of ['application/json', 'text/html; charset=utf-8', 'text/plain']) {
    test(`a non-problem ${contentType} error toast owns feedback once and preserves request privacy`, () => {
        const { emit, Problem, Toast, ErrorHandler } = fixture();
        const element = {
            closest: (selector: string) =>
                selector === '[data-notification-persist]'
                    ? { dataset: { notificationPersist: 'false' } }
                    : selector === '[data-notification-operation]'
                      ? { dataset: { notificationOperation: 'Remove category' } }
                      : null,
        };
        const detail = {
            ...response(409, contentType),
            requestConfig: { elt: element, triggeringEvent: { isTrusted: true } },
        };
        emit('htmx:beforeOnLoad', detail);
        emit('showToast', { type: 'error', message: 'Category is in use', persist: true, duration: 9000 });
        emit('htmx:beforeSwap', detail);
        emit('htmx:responseError', detail);
        emit('showToast', { type: 'error', message: 'Duplicate message' });

        assert.equal(Toast.show.mock.calls.length, 1);
        assert.equal(ErrorHandler.reportActionError.mock.calls.length, 0);
        assert.deepEqual(Toast.show.mock.calls[0]?.[0], {
            type: 'error',
            message: 'Category is in use',
            duration: 9000,
            persist: false,
            operation: 'Remove category',
        });
        assert.equal(Problem.show.mock.calls.length, 0);
    });
}

for (const message of ['', '   ', null, 42]) {
    test(`an unusable toast message (${JSON.stringify(message)}) keeps the generic failure`, () => {
        const { emit, Problem, Toast } = fixture();
        const detail = response(409, 'text/plain');
        emit('htmx:beforeOnLoad', detail);
        emit('showToast', { type: 'error', message });
        emit('htmx:responseError', detail);
        assert.equal(Toast.show.mock.calls.length, 0);
        assert.equal(Problem.show.mock.calls.length, 1);
    });
}

test('toast events outside their response processing are ignored', async () => {
    const { emit, Toast } = fixture();
    emit('showToast', { message: 'Uncorrelated feedback' });
    emit('htmx:beforeOnLoad', response());
    await Promise.resolve();
    emit('showToast', { message: 'Delayed feedback' });
    assert.equal(Toast.show.mock.calls.length, 0);
});

test('request context retains the operation path without sensitive query parameters', () => {
    const { emit, Problem } = fixture();
    emit('htmx:responseError', {
        ...response(500),
        requestConfig: {
            verb: 'post',
            path: '/app/profile?token=private',
            triggeringEvent: { isTrusted: true },
        },
    });
    assert.equal(Problem.show.mock.calls[0]?.[1]?.operation, 'POST /app/profile');
});

test('status import survives stored history and does not resurrect dismissed messages or merge later actions', () => {
    const cache = new Map<string, string>();
    let sequence = 0;
    const options = {
        locks: null,
        storage: () => ({
            getItem: (key: string) => cache.get(key) ?? null,
            setItem: (key: string, value: string) => cache.set(key, value),
            removeItem: (key: string) => cache.delete(key),
        }),
        now: () => 100_000_000,
        newId: () => `status-${++sequence}`,
    };
    const context = { app: '/app/', owner: 'account-a' };
    const first = createNotificationStore(options);
    first.configure(context);
    const message = '<strong>Profile updated</strong>';
    const original = statusElement('a'.repeat(32), message);
    importStatusMessages({ querySelectorAll: () => [original] } as unknown as ParentNode, first);
    const record = first.list()[0]!;
    assert.equal(record.message, message);
    assert.equal(record.type, 'success');

    const restored = createNotificationStore(options);
    restored.configure(context);
    const copy = statusElement('a'.repeat(32), message);
    const root = { querySelectorAll: () => [copy] };
    importStatusMessages(root as unknown as ParentNode, restored);
    assert.deepEqual(restored.list(), [record]);
    restored.dismiss([record.id]);
    importStatusMessages(root as unknown as ParentNode, restored);
    assert.deepEqual(restored.list(), []);

    const later = statusElement('b'.repeat(32), message);
    importStatusMessages({ querySelectorAll: () => [copy, later] } as unknown as ParentNode, restored);
    assert.equal(restored.list().length, 1);
    assert.notEqual(restored.list()[0]!.sourceId, record.sourceId);
    restored.clear();
    importStatusMessages(root as unknown as ParentNode, restored);
    assert.deepEqual(restored.list(), []);
});

test('status import respects privacy, valid markup and suspended account state', () => {
    let saved = '';
    const store = createNotificationStore({
        locks: null,
        storage: () => ({
            getItem: () => null,
            setItem: (_key, value) => {
                saved = value;
            },
            removeItem() {},
        }),
        now: () => 100_000_000,
        newId: () => 'private-status',
    });
    store.configure({ app: '/app/', owner: 'account-a' });
    const privateStatus = statusElement('c'.repeat(32), 'Private feedback', false);
    const statuses = [statusElement('invalid', 'Invalid marker'), statusElement('d'.repeat(32), '  '), privateStatus];
    const root = { querySelectorAll: () => statuses };
    store.suspend();
    importStatusMessages(root as unknown as ParentNode, store);
    assert.deepEqual(store.list(), []);
    assert.equal(privateStatus.dataset.notificationRecorded, undefined);
    store.configure({ app: '/app/', owner: 'account-a' });
    importStatusMessages(root as unknown as ParentNode, store);
    assert.equal(store.list().length, 1);
    assert.equal(store.list()[0]!.persist, false);
    assert.ok(!saved.includes('Private feedback'));
    assert.equal(statuses[0]!.dataset.notificationRecorded, undefined);
    assert.equal(statuses[1]!.dataset.notificationRecorded, undefined);
});
