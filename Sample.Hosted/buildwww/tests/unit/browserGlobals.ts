import { onTestFinished, vi } from 'vitest';

// Fakes implement only the members under test. Vitest saves descriptors without reading restricted getters.
export function installBrowserGlobals(globals: Partial<Record<keyof typeof globalThis, unknown>>) {
    onTestFinished(() => {
        vi.unstubAllGlobals();
    });
    for (const [name, value] of Object.entries(globals)) vi.stubGlobal(name, value);
}
