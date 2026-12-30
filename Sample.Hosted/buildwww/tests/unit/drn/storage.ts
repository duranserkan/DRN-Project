import { vi } from 'vitest';
import { installBrowserGlobals } from '../browserGlobals.ts';

export function memoryStorage() {
    const cache = new Map<string, string>();
    const storage: Pick<Storage, 'getItem' | 'setItem' | 'removeItem'> = {
        getItem: (key) => cache.get(key) ?? null,
        setItem: (key, value) => cache.set(key, value),
        removeItem: (key) => cache.delete(key),
    };
    return { cache, storage };
}

export function blockLocalStorage() {
    installBrowserGlobals({ localStorage: undefined });
    const blocked = vi.fn(() => {
        throw new DOMException('Blocked', 'SecurityError');
    });
    Object.defineProperty(globalThis, 'localStorage', { configurable: true, get: blocked });
    return blocked;
}
