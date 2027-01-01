import type { IDrnOnmount, MountCallback } from '@/types/drnOnmount.types';

const registrationKeys = new Map<string, string>();
let pollPending = false;
let retryNeeded = false;

// HTMX inserts new body children before removing old ones, including newly appended portals.
function swappingBody() {
    return document.body?.classList.contains('htmx-swapping');
}

function poll() {
    pollPending = false;
    if (swappingBody()) return;
    retryNeeded = false;
    window.onmount();
}

function registerBehavior(selector: string, mount: MountCallback, unmount: MountCallback) {
    // A failed callback must not interrupt cleanup and initialization of unrelated elements.
    const cleanup: MountCallback = function (options) {
        try {
            return unmount.call(this, options);
        } catch (error) {
            globalThis.reportError(error);
            return undefined;
        }
    };

    onmount(
        selector,
        function (options) {
            try {
                if (mount.call(this, options) !== false) return undefined;
            } catch (error) {
                globalThis.reportError(error);
            }
            retryNeeded = true;
            if (options.disposable) cleanup.call(this, options);
            return false;
        },
        cleanup,
    );
}

const drnOnmount: IDrnOnmount = {
    listRegistrationKeys() {
        return [...registrationKeys.values()];
    },

    schedulePoll(event) {
        // HTMX drives all registrations. A newly available dependency only matters after a failed mount.
        if (pollPending || (!event && (!retryNeeded || document.readyState === 'loading'))) return;
        pollPending = true;
        queueMicrotask(poll);
    },

    unregister: function (options = {}) {
        if (!this) return;
        try {
            if (typeof options.disposable?.dispose === 'function') options.disposable.dispose();
        } finally {
            if (typeof options.disposable?.destroy === 'function') options.disposable.destroy();
        }
    },

    register(selector, registerCallback, idempotencyKey) {
        this.registerFull(selector, registerCallback, this.unregister, idempotencyKey);
    },

    registerFull(selector, registerCallback, unregisterCallback, idempotencyKey = '') {
        if (typeof selector !== 'string' || selector.trim() === '') {
            console.error('drnOnmount.registerFull: Invalid selector provided:', selector);
            return;
        }

        if (typeof registerCallback !== 'function') {
            console.error('drnOnmount.registerFull: Registration callback must be a function.');
            return;
        }
        if (typeof idempotencyKey !== 'string') {
            console.error('drnOnmount.registerFull: Idempotency key must be a string.');
            return;
        }

        // The public labels are ambiguous when either value contains underscores.
        const identity = JSON.stringify([selector, idempotencyKey]);
        if (!registrationKeys.has(identity)) {
            try {
                // Validate CSS once before onmount stores a selector that would fail every future poll.
                const normalized = onmount.selectify?.(selector) ?? selector;
                // onmount indexes selectors on a plain object.
                if (Object.hasOwn(Object.prototype, normalized)) {
                    console.error('drnOnmount.registerFull: Reserved selector:', selector);
                    return;
                }
                document.documentElement.matches(normalized);
            } catch {
                console.error('drnOnmount.registerFull: Invalid selector provided:', selector);
                return;
            }
            const cleanup = typeof unregisterCallback === 'function' ? unregisterCallback : drnOnmount.unregister;
            registerBehavior(selector, registerCallback, cleanup);
            registrationKeys.set(identity, selector + '_' + idempotencyKey);
        }

        if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', poll, { once: true });
        else if (!pollPending && !swappingBody()) onmount(selector);
    },
};

export default drnOnmount;
