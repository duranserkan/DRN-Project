import notificationPanel from './drn/drnNotificationPanel.ts';
import { installNotificationEvents } from './drn/drnNotificationEvents.ts';
import { installActionbarEvents } from './drn/drnActionbar.ts';
import type { HtmxResponseInfo } from 'htmx.org';

declare global {
    interface DocumentEventMap {
        'htmx:afterSettle': CustomEvent<HtmxResponseInfo>;
    }
}

installActionbarEvents();
installNotificationEvents(notificationPanel);

// Reinitialize onmount after HTMX partial updates
document.addEventListener('htmx:load', window.onmount);

// A boosted page link disappears with the old shell. Respect fragment targets and restored focus.
document.addEventListener('htmx:afterSettle', ({ target, detail }) => {
    if (target !== document.body || !detail?.boosted || detail.pathInfo.anchor) return;
    if (detail.requestConfig.elt instanceof HTMLAnchorElement && document.activeElement === document.body)
        document.getElementById('page-title')?.focus({ preventScroll: true });
});
