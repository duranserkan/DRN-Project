import type { ChildProcess } from 'node:child_process';

export function waitForClose(child: ChildProcess): Promise<number | null> {
    return new Promise((resolve) => {
        // An abort emits error while the child and its output streams can still be active.
        let failed = false;
        function recordFailure() {
            failed = true;
        }
        child.on('error', recordFailure);
        child.once('close', (code) => {
            child.off('error', recordFailure);
            resolve(failed ? null : code);
        });
    });
}
