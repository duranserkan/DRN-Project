import notificationPanel from './drn/drnNotificationPanel.ts';
import { installNotificationEvents } from './drn/drnNotificationEvents.ts';
import { installActionbarEvents } from './drn/drnActionbar.ts';
import { cleanupBootstrap } from './drn/drnBootstrap.ts';
import type { HtmxResponseInfo } from 'htmx.org';

declare global {
    interface DocumentEventMap {
        'htmx:afterSettle': CustomEvent<HtmxResponseInfo>;
    }
}

// A classic script can execute again in the same document even when served from cache.
const installed = Symbol.for('DRN.appPostload');
if (!Object.hasOwn(document, installed)) {
    installActionbarEvents();
    installNotificationEvents(notificationPanel);
    // Bootstrap creates instances on interaction. HTMX textContent swaps skip beforeCleanupElement.
    DRN.Onmount.registerFull(
        '[data-bs-toggle="dropdown"], .offcanvas, .collapse, .collapsing',
        () => {},
        cleanupBootstrap,
    );

    // HTMX emits load per inserted element and no load for an empty replacement or deletion.
    const schedule = DRN.Onmount.schedulePoll;
    if (schedule) {
        document.addEventListener('htmx:beforeCleanupElement', schedule);
        document.addEventListener('htmx:afterSwap', schedule);
    }
    document.addEventListener('htmx:load', schedule ?? window.onmount);

    // A boosted page link disappears with the old shell. Respect fragment targets and restored focus.
    document.addEventListener('htmx:afterSettle', ({ target, detail }) => {
        if (target !== document.body || !detail?.boosted || detail.pathInfo.anchor) return;
        if (detail.requestConfig.elt instanceof HTMLAnchorElement && document.activeElement === document.body)
            document.getElementById('page-title')?.focus({ preventScroll: true });
    });
    Object.defineProperty(document, installed, { value: true });
}
