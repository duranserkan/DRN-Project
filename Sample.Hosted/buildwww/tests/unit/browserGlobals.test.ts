import assert from 'node:assert/strict';
import { onTestFinished, test, vi } from 'vitest';
import { installBrowserGlobals } from './browserGlobals.ts';

test('a failed setup restores the original storage descriptor after repeated overrides', () => {
    const original = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
    const blocked = vi.fn(() => {
        throw new DOMException('Blocked', 'SecurityError');
    });
    // Vitest runs finish hooks in reverse order, so this checks the actual teardown.
    onTestFinished(() => {
        assert.deepEqual(Object.getOwnPropertyDescriptor(globalThis, 'localStorage'), original);
        assert.equal(blocked.mock.calls.length, 0);
    });
    assert.throws(() => {
        installBrowserGlobals({ localStorage: undefined });
        Object.defineProperty(globalThis, 'localStorage', { configurable: true, get: blocked });
        installBrowserGlobals({ localStorage: {} });
        throw new Error('Setup stopped');
    }, /Setup stopped/);
});
