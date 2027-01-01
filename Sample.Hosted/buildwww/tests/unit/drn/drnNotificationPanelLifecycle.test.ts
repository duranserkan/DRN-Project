import { test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { cleanupBootstrap } from '../../../app/ts/drn/drnBootstrap.ts';
import { installBrowserGlobals } from '../browserGlobals.ts';

test('HTMX cleanup of a panel being opened waits for Bootstrap to finish showing and hiding before disposal', async () => {
    const id = 'offCanvasSidebarActionCanvasNotifications';
    class Element extends EventTarget {
        dataset = {};
        classList = { contains: () => false };
    }
    const classes = new Set(['offcanvas']);
    const view = Object.assign(new Element(), {
        id,
        classList: { contains: (name: string) => classes.has(name) },
        matches: (selector: string) => selector.split(', ').some((name) => classes.has(name.slice(1))),
    });
    const document = Object.assign(new EventTarget(), {
        getElementById: (key: string) => (key === id ? view : null),
        querySelectorAll: () => [],
    });
    const instance = { hide: vi.fn(), dispose: vi.fn() };
    const store = { subscribe: vi.fn(), list: () => [], markSeen: vi.fn() };
    installBrowserGlobals({
        Element,
        HTMLElement: Element,
        document,
        window: { DRN: { Notifications: store }, bootstrap: { Offcanvas: { getInstance: () => instance } } },
    });
    vi.resetModules();
    const { default: panel } = await import('../../../app/ts/drn/drnNotificationPanel.ts');
    panel.install();
    assert.equal(store.subscribe.mock.calls.length, 1);
    classes.add('showing');
    cleanupBootstrap.call(new Element() as unknown as HTMLElement);
    view.dispatchEvent(new Event('shown.bs.offcanvas'));
    assert.equal(instance.hide.mock.calls.length, 0);
    document.dispatchEvent(new CustomEvent('htmx:beforeCleanupElement', { detail: { elt: view } }));
    cleanupBootstrap.call(view as unknown as HTMLElement);
    assert.equal(instance.hide.mock.calls.length, 0);
    assert.equal(instance.dispose.mock.calls.length, 0);
    view.dispatchEvent(new Event('shown.bs.offcanvas'));
    assert.equal(instance.hide.mock.calls.length, 1);
    assert.equal(instance.dispose.mock.calls.length, 0);
    view.dispatchEvent(new Event('hidden.bs.offcanvas'));
    view.dispatchEvent(new Event('hidden.bs.offcanvas'));
    assert.equal(instance.dispose.mock.calls.length, 1);
});

test('removing a transitioning menu waits for its own completion and disposes it once', () => {
    class Menu extends EventTarget {
        dataset = {};
        classList = { contains: (name: string) => name === 'collapsing' };
    }
    const dispose = vi.fn();
    const bootstrap = { Collapse: { getInstance: () => ({ dispose }) } };
    installBrowserGlobals({ HTMLElement: Menu, window: { bootstrap }, bootstrap });
    for (const type of ['shown.bs.collapse', 'hidden.bs.collapse']) {
        const menu = new Menu();
        dispose.mockClear();
        cleanupBootstrap.call(menu as unknown as HTMLElement);
        assert.equal(dispose.mock.calls.length, 0);
        menu.dispatchEvent(new Event(type));
        menu.dispatchEvent(new Event(type));
        assert.equal(dispose.mock.calls.length, 1);
    }
});
