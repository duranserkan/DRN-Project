import { test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { getEventListeners } from 'node:events';
import { installBrowserGlobals } from '../browserGlobals.ts';

test('preload preserves the existing namespace, installs error listeners and supplies a fallback React mount', async () => {
    const namespace = { marker: 'existing' };
    const window = Object.assign(new EventTarget(), { DRN: namespace, location: new URL('https://example.test') });
    const document = new EventTarget();
    installBrowserGlobals({ window, document });
    vi.resetModules();
    await import('../../../app/ts/appPreload.ts');
    assert.equal(globalThis.window.DRN, namespace);
    assert.equal(namespace.marker, 'existing');
    assert.equal(globalThis.window.DRN.React.mount('HelloReact', null, { title: 'Pending' }), null);
    assert.equal(typeof globalThis.window.DRN.Problem.fromResponse, 'function');
    assert.equal(typeof globalThis.window.DRN.Storage.local.get, 'function');
    assert.equal(typeof globalThis.window.DRN.Storage.session.set, 'function');
    assert.equal(getEventListeners(window, 'error').length, 1);
    assert.equal(getEventListeners(window, 'unhandledrejection').length, 1);
});

test('repeated postload keeps synchronous account checks and batches HTMX polls including removals', async () => {
    vi.resetModules();
    const { default: drnOnmount } = await import('../../../app/ts/drn/drnOnmount.ts');
    const scan = vi.fn();
    const sync = vi.fn();
    const document = Object.assign(new EventTarget(), {
        readyState: 'loading',
        querySelector: () => null,
        querySelectorAll: () => [],
        getElementById: () => null,
    });
    const DRN = {
        Onmount: { ...drnOnmount, registerFull: vi.fn() },
        Notifications: { sync, subscribe: vi.fn(), list: () => [] },
        Toast: { cleanup: vi.fn() },
    };
    const window = Object.assign(new EventTarget(), { DRN, onmount: scan, setInterval: () => 1 });
    installBrowserGlobals({ window, document, DRN });
    await import('../../../app/ts/appPostload.ts');
    vi.resetModules();
    await import('../../../app/ts/appPostload.ts');
    assert.equal(getEventListeners(document, 'htmx:afterSettle').length, 1);
    assert.equal(DRN.Onmount.registerFull.mock.calls.length, 1);
    drnOnmount.schedulePoll();
    await Promise.resolve();
    assert.equal(scan.mock.calls.length, 0);
    document.readyState = 'interactive';
    for (const type of ['DOMContentLoaded', 'DOMContentLoaded', 'htmx:afterSwap', 'htmx:load', 'htmx:load']) {
        document.dispatchEvent(new Event(type));
    }
    assert.equal(sync.mock.calls.length, 3);
    assert.equal(scan.mock.calls.length, 0);
    await Promise.resolve();
    assert.equal(scan.mock.calls.length, 1);
    document.dispatchEvent(new Event('htmx:beforeCleanupElement'));
    document.dispatchEvent(new Event('htmx:beforeCleanupElement'));
    await Promise.resolve();
    assert.equal(scan.mock.calls.length, 2);
    document.dispatchEvent(new Event('htmx:afterSwap'));
    await Promise.resolve();
    assert.equal(scan.mock.calls.length, 3);
});
