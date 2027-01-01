import { expect, test, vi } from 'vitest';
import assert from 'node:assert/strict';
import type { MountCallback } from '../../../types/drnOnmount.types.ts';
import { installBrowserGlobals } from '../browserGlobals.ts';

async function registry(readyState: DocumentReadyState) {
    const classes = new Set<string>();
    const document = Object.assign(new EventTarget(), {
        readyState,
        documentElement: { matches: vi.fn() },
        body: { classList: { contains: (name: string) => classes.has(name) } },
    });
    const registrations: { selector: string; mount: MountCallback; cleanup: MountCallback }[] = [];
    const scan = vi.fn();
    function onmount(selector?: string, mount?: MountCallback, cleanup?: MountCallback) {
        if (selector && mount && cleanup) registrations.push({ selector, mount, cleanup });
        else scan(selector);
    }
    onmount.selectify = (selector: string) => selector;
    const reportError = vi.fn();
    installBrowserGlobals({ document, onmount, window: { onmount }, reportError });
    vi.resetModules();
    const { default: drnOnmount } = await import('../../../app/ts/drn/drnOnmount.ts');
    assert.deepEqual(drnOnmount.listRegistrationKeys(), []);
    return { drnOnmount, classes, document, registrations, scan, reportError };
}

test('invalid registrations reserve no keys and the default cleanup supports both disposable methods', async () => {
    const { drnOnmount } = await registry('complete');
    const before = drnOnmount.listRegistrationKeys();
    const callback = vi.fn();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    drnOnmount.registerFull('  ', callback);
    // @ts-expect-error A plain JavaScript caller can omit the mount function.
    drnOnmount.registerFull('.invalid', null);
    // @ts-expect-error Registration keys supplied by untyped bundles may be invalid.
    drnOnmount.registerFull('.invalid', callback, undefined, 42);
    assert.deepEqual(drnOnmount.listRegistrationKeys(), before);
    const dispose = vi.fn();
    const destroy = vi.fn();
    drnOnmount.unregister.call({} as Element, { disposable: { dispose, destroy } });
    assert.equal(dispose.mock.calls.length, 1);
    assert.equal(destroy.mock.calls.length, 1);
});

test('initial entries register each key once and share one scan after parsing', async () => {
    const { drnOnmount, document, registrations, scan } = await registry('loading');
    const selector = '[data-deferred-widget]';
    const first = vi.fn();
    const second = vi.fn();
    drnOnmount.register(selector, first, 'first');
    drnOnmount.register(selector, first, 'first');
    drnOnmount.register(selector, second, 'second');
    const keys = drnOnmount.listRegistrationKeys().splice(0);
    assert.deepEqual(keys, [`${selector}_first`, `${selector}_second`]);
    assert.deepEqual(drnOnmount.listRegistrationKeys(), keys);
    assert.equal(scan.mock.calls.length, 0);
    document.dispatchEvent(new Event('DOMContentLoaded'));
    document.dispatchEvent(new Event('DOMContentLoaded'));
    assert.equal(scan.mock.calls.length, 1);
    assert.deepEqual(
        registrations.map((item) => item.selector),
        [selector, selector],
    );
    for (const item of registrations) item.mount.call({} as Element, { id: 'test', selector });
    assert.equal(first.mock.calls.length, 1);
    assert.equal(second.mock.calls.length, 1);
    expect(first).toHaveBeenCalledBefore(second);
});

test('deferred entries poll their selector and keep distinct selector and key pairs', async () => {
    const { drnOnmount, registrations, scan } = await registry('interactive');
    drnOnmount.register('.a_b', vi.fn(), 'c');
    drnOnmount.register('.a', vi.fn(), 'b_c');
    drnOnmount.register('.a', vi.fn(), 'b_c');
    assert.deepEqual(
        registrations.map((item) => item.selector),
        ['.a_b', '.a'],
    );
    assert.deepEqual(scan.mock.calls, [['.a_b'], ['.a'], ['.a']]);
});

test('late registration and dependency retries respect the body swap guard', async () => {
    const { drnOnmount, classes, registrations, scan } = await registry('complete');
    classes.add('htmx-swapping');
    const selector = '[data-test-widget]';
    const mount = vi.fn(() => false as const);
    drnOnmount.register(selector, mount, 'widget');
    drnOnmount.register(selector, mount, 'widget');
    assert.equal(registrations.length, 1);
    const registration = registrations[0];
    assert.ok(registration);
    assert.equal(registration.selector, selector);
    drnOnmount.schedulePoll();
    await Promise.resolve();
    assert.equal(scan.mock.calls.length, 0);

    classes.delete('htmx-swapping');
    drnOnmount.register(selector, mount, 'widget');
    assert.deepEqual(scan.mock.calls, [[selector]]);
    drnOnmount.schedulePoll();
    await Promise.resolve();
    assert.deepEqual(scan.mock.calls, [[selector]]);
    assert.equal(registration.mount.call({} as Element, { id: 'test', selector }), false);
    assert.equal(mount.mock.calls.length, 1);
    drnOnmount.schedulePoll();
    drnOnmount.schedulePoll();
    drnOnmount.register(selector, mount, 'widget');
    await Promise.resolve();
    assert.deepEqual(scan.mock.calls, [[selector], [undefined]]);
});

test('failed initialization releases partial resources and a custom exit retains its return value', async () => {
    const { drnOnmount, registrations, reportError } = await registry('complete');
    const host = {} as Element;
    const dispose = vi.fn();
    const destroy = vi.fn();
    const failure = new Error('failed mount');
    let attempt = 0;
    const selector = '.retry';
    drnOnmount.registerFull(selector, function (options) {
        assert.equal(this, host);
        options.disposable = { dispose, destroy };
        attempt++;
        if (attempt === 1) throw failure;
        if (attempt === 2) return false;
        return undefined;
    });
    const entry = registrations[0]!;
    const options = { id: 'probe', selector };
    assert.equal(entry.mount.call(host, options), false);
    assert.equal(entry.mount.call(host, options), false);
    assert.deepEqual(reportError.mock.calls, [[failure]]);
    assert.equal(dispose.mock.calls.length, 2);
    assert.equal(destroy.mock.calls.length, 2);
    assert.equal(entry.mount.call(host, options), undefined);
    const cleanupFailure = new Error('failed cleanup');
    dispose.mockImplementationOnce(() => {
        throw cleanupFailure;
    });
    assert.equal(entry.cleanup.call(host, options), undefined);
    assert.equal(destroy.mock.calls.length, 3);
    assert.deepEqual(reportError.mock.calls[1], [cleanupFailure]);

    drnOnmount.registerFull('.custom', vi.fn(), () => false);
    assert.equal(registrations[1]!.cleanup.call(host, options), false);
});
