import type { DrnStorageRead, IDrnStorageArea, IDrnStorageManager } from '@/types/drnStorageManager.types';

// Resolving the browser property can itself throw. Retry on each operation.
class DrnStorageArea implements IDrnStorageArea {
    private readonly name: 'localStorage' | 'sessionStorage';

    constructor(name: 'localStorage' | 'sessionStorage') {
        this.name = name;
    }

    getRaw(key: string) {
        try {
            return globalThis[this.name].getItem(key);
        } catch {
            return undefined;
        }
    }

    get<T>(key: string, validate: (value: unknown) => value is T): DrnStorageRead<T> {
        const raw = this.getRaw(key);
        if (raw === undefined) return { status: 'unavailable' };
        if (raw === null) return { status: 'missing' };
        try {
            const value: unknown = JSON.parse(raw);
            if (validate(value)) return { status: 'ok', value };
        } catch {
            // Malformed JSON and rejected shapes both leave the original data intact.
        }
        return { status: 'invalid' };
    }

    has(key: string) {
        const raw = this.getRaw(key);
        return raw === undefined ? undefined : raw !== null;
    }

    setRaw(key: string, value: string) {
        try {
            globalThis[this.name].setItem(key, value);
            return true;
        } catch {
            return false;
        }
    }

    set(key: string, value: unknown) {
        try {
            const raw = JSON.stringify(value);
            return raw !== undefined && this.setRaw(key, raw);
        } catch {
            return false;
        }
    }

    remove(key: string) {
        try {
            globalThis[this.name].removeItem(key);
            return true;
        } catch {
            return false;
        }
    }
}

export class DrnStorageManager implements IDrnStorageManager {
    readonly local = new DrnStorageArea('localStorage');
    readonly session = new DrnStorageArea('sessionStorage');
}

export default new DrnStorageManager();
