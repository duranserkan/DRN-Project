function version(control: HTMLElement) {
    return (
        control.dataset.actionbarAttentionVersion ||
        control.querySelector('[data-actionbar-count]')?.textContent?.trim() ||
        ''
    );
}

/** Opening an action panel acknowledges its attention highlight, not its count. */
export function installActionbarEvents() {
    const selector = '[data-js-actionbar-item] [data-bs-toggle="offcanvas"]';
    let contextKey = '';
    let storageKey = '';
    let legacyKey = '';
    let owner = '';
    let attended = new Map<string, string>();
    let unsaved = new Map<string, string>();

    function configure() {
        const marker = document.querySelector<HTMLElement>('[data-notification-context]');
        const app = marker?.dataset.notificationApp;
        const nextOwner = marker?.dataset.notificationOwner;
        if (!app || !nextOwner) return;
        const nextKey = JSON.stringify([app, nextOwner]);
        if (nextKey !== contextKey) {
            contextKey = nextKey;
            storageKey = `drn.actionbar.v3:${nextKey}:`;
            legacyKey = `drn.actionbar.v2:${nextKey}`;
            owner = nextOwner;
            attended = new Map<string, string>();
            unsaved = new Map<string, string>();
        }
        restoreLegacyAttendance();
        const controls = document.querySelectorAll<HTMLElement>(selector);
        for (const control of controls) {
            const target = control.dataset.bsTarget;
            if (!target) continue;
            const raw = window.DRN.Storage.local.getRaw(storageKey + target);
            if (typeof raw === 'string') attended.set(target, raw);
            if (unsaved.has(target)) attended.set(target, unsaved.get(target)!);
        }
        return controls;
    }

    function restoreLegacyAttendance() {
        const raw = window.DRN.Storage.local.getRaw(legacyKey);
        if (raw === undefined) return;
        try {
            const saved: unknown = raw && raw.length <= 65536 ? JSON.parse(raw) : null;
            attended = new Map<string, string>();
            if (!saved || typeof saved !== 'object' || !('owner' in saved) || saved.owner !== owner) return;
            if (!('entries' in saved) || !Array.isArray(saved.entries)) return;
            const entries: unknown[] = saved.entries;
            for (const entry of entries.slice(0, 100)) {
                if (!Array.isArray(entry) || entry.length !== 2) continue;
                if (typeof entry[0] === 'string' && typeof entry[1] === 'string') attended.set(entry[0], entry[1]);
            }
        } catch {
            /* Invalid legacy JSON leaves attention state in memory. */
        }
    }

    function save(target: string, current: string) {
        // Separate keys make acknowledgments of different panels independent across tabs.
        if (window.DRN.Storage.local.setRaw(storageKey + target, current)) unsaved.delete(target);
        else unsaved.set(target, current);
    }

    function refresh() {
        const controls = configure();
        if (!controls) return;
        for (const control of controls) {
            const current = version(control);
            control.classList.toggle(
                'text-bg-warning',
                !!current && current !== '0' && attended.get(control.dataset.bsTarget ?? '') !== current,
            );
        }
    }

    document.addEventListener('shown.bs.offcanvas', (event) => {
        const panelId = (event.target as Element | null)?.id;
        if (!panelId) return;
        const controls = configure();
        if (!controls) return;
        for (const control of controls) {
            if (control.dataset.bsTarget !== `#${panelId}`) continue;
            const current = version(control);
            attended.set(control.dataset.bsTarget, current);
            if (attended.size > 100) attended.delete(attended.keys().next().value!);
            control.classList.remove('text-bg-warning');
            save(control.dataset.bsTarget, current);
        }
    });
    document.addEventListener('htmx:load', refresh);
    document.addEventListener('drn:notification-context-changed', refresh);
    window.addEventListener('pageshow', refresh);
    window.addEventListener('storage', (event) => {
        if (event.key === legacyKey || (storageKey && event.key?.startsWith(storageKey)) || event.key === null)
            refresh();
    });
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', refresh, { once: true });
    else refresh();
}
