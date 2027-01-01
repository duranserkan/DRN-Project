import assert from 'node:assert/strict';
import type { ChildProcess } from 'node:child_process';
import { EventEmitter } from 'node:events';
import { setImmediate as nextTurn } from 'node:timers/promises';
import { test } from 'vitest';
import { waitForClose } from './childProcess.ts';

test('a child error fails the run only after the child closes', async () => {
    const child = new EventEmitter() as ChildProcess;
    let closed = false;
    const stopped = waitForClose(child).then((code) => {
        closed = true;
        return code;
    });
    child.emit('error', new DOMException('Aborted', 'AbortError'));
    await nextTurn();
    assert.equal(closed, false);
    child.emit('close', 0, null);
    assert.equal(await stopped, null);
    assert.equal(child.listenerCount('error'), 0);
});

test.each([0, 1])('a child closing normally preserves exit code %i', async (code) => {
    const child = new EventEmitter() as ChildProcess;
    const onError = () => {};
    child.on('error', onError);
    const stopped = waitForClose(child);
    child.emit('close', code, null);
    assert.equal(await stopped, code);
    assert.deepEqual(child.listeners('error'), [onError]);
});
