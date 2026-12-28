import { test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { DrnStorageManager } from '../../../app/ts/drn/drnStorageManager.ts';
import { installBrowserGlobals } from '../browserGlobals.ts';

function cache() {
    const data = new Map<string, string>();
    return {
        getItem: (key: string) => data.get(key) ?? null,
        setItem: (key: string, value: string) => data.set(key, value),
        removeItem: (key: string) => data.delete(key),
    };
}

const isString = (value: unknown): value is string => typeof value === 'string';

test('raw strings, JSON strings and missing keys stay distinct across areas and scoped keys', () => {
    installBrowserGlobals({ localStorage: cache(), sessionStorage: cache() });
    const { local, session } = new DrnStorageManager();
    const key = 'panel:["/app/","alice"]';
    const other = 'panel:["/other/","alice"]';
    assert.equal(local.has(key), false);
    assert.equal(local.getRaw(key), null);
    assert.deepEqual(local.get(key, isString), { status: 'missing' });
    assert.equal(local.setRaw(key, 'false'), true);
    assert.equal(local.setRaw(other, ''), true);
    assert.equal(local.has(other), true);
    assert.equal(session.set(key, 'false'), true);
    assert.equal(session.getRaw(key), '"false"');
    assert.deepEqual(session.get(key, isString), { status: 'ok', value: 'false' });
    assert.equal(local.getRaw(key), 'false');
    assert.equal(local.remove(key), true);
    assert.equal(local.has(key), false);
    assert.equal(local.getRaw(other), '');
    assert.equal(session.has(key), true);
});

test('JSON preserves falsy values and rejects malformed or unexpected data without deleting it', () => {
    installBrowserGlobals({ localStorage: cache() });
    const { local } = new DrnStorageManager();
    for (const value of [false, 0, '', null] as const) {
        assert.equal(local.set('key', value), true);
        const matches = (input: unknown): input is typeof value => input === value;
        assert.deepEqual(local.get('key', matches), { status: 'ok', value });
    }
    for (const raw of ['{', '', '{"unexpected":true}']) {
        local.setRaw('key', raw);
        assert.deepEqual(local.get('key', isString), { status: 'invalid' });
        assert.equal(local.getRaw('key'), raw);
    }
});

test('blocked getters are lazy and unavailable areas can recover independently', () => {
    installBrowserGlobals({ localStorage: undefined, sessionStorage: undefined });
    const blocked = vi.fn(() => {
        throw new DOMException('Blocked', 'SecurityError');
    });
    Object.defineProperty(globalThis, 'localStorage', { configurable: true, get: blocked });
    const { local, session } = new DrnStorageManager();
    assert.deepEqual(session.get('key', isString), { status: 'unavailable' });
    assert.equal(blocked.mock.calls.length, 0);
    assert.equal(local.has('key'), undefined);
    assert.deepEqual(local.get('key', isString), { status: 'unavailable' });
    assert.equal(local.set('key', 'text'), false);
    assert.equal(local.remove('key'), false);
    Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: cache() });
    assert.equal(local.set('key', 'text'), true);
    assert.equal(local.has('key'), true);
});

test('reads and removal recover after storage methods throw on the same instance', () => {
    const storage = cache();
    installBrowserGlobals({ localStorage: storage });
    const { local } = new DrnStorageManager();
    assert.equal(local.set('key', 'original'), true);

    const blocked = () => {
        throw new DOMException('Blocked', 'SecurityError');
    };
    const read = vi.spyOn(storage, 'getItem').mockImplementation(blocked);
    assert.equal(local.getRaw('key'), undefined);
    assert.equal(local.has('key'), undefined);
    assert.deepEqual(local.get('key', isString), { status: 'unavailable' });
    read.mockRestore();

    vi.spyOn(storage, 'removeItem').mockImplementationOnce(blocked);
    assert.equal(local.remove('key'), false);
    assert.deepEqual(local.get('key', isString), { status: 'ok', value: 'original' });
    assert.equal(local.remove('key'), true);
    assert.deepEqual(local.get('key', isString), { status: 'missing' });
});

test('serialization and quota failures preserve the previous value', () => {
    const storage = cache();
    installBrowserGlobals({ sessionStorage: storage });
    const { session } = new DrnStorageManager();
    session.setRaw('key', 'original');
    const circular: Record<string, unknown> = {};
    circular.self = circular;
    const write = vi.spyOn(storage, 'setItem');
    for (const invalid of [undefined, circular, 1n]) assert.equal(session.set('key', invalid), false);
    assert.equal(write.mock.calls.length, 0);
    write.mockImplementation(() => {
        throw new DOMException('Full', 'QuotaExceededError');
    });
    assert.equal(session.set('key', { enabled: true }), false);
    assert.equal(session.setRaw('key', 'replacement'), false);
    assert.equal(session.getRaw('key'), 'original');
});
