import assert from 'node:assert/strict';
import { mkdirSync, mkdtempDisposableSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test, vi } from 'vitest';
import { browserHost, closeHost } from './runHosted.ts';

vi.mock('./control.ts', () => ({ stopHost: async () => true }));

test('local builds and launches share the inventory host while CI uses the trusted project', () => {
    using root = mkdtempDisposableSync(join(tmpdir(), 'host-inventory-'));
    const settings = join(root.path, '.github/actions/ci-settings');
    mkdirSync(settings, { recursive: true });
    const inventory = join(settings, 'repository.json');
    const env = { DRN_BROWSER_HOST_PROJECT: 'Trusted.Host/Trusted.Host.csproj' };
    const projects = { apps: ['Example.App'], backendTests: ['Example.Unit', 'Example.Integration'] };
    writeFileSync(inventory, JSON.stringify({ ...projects, browserHost: 'Example.Host' }));
    assert.deepEqual(browserHost(root.path, env), { name: 'Example.Host', path: 'Example.Host/Example.Host.csproj' });
    writeFileSync(inventory, JSON.stringify({ ...projects, browserHost: '../Other' }));
    assert.throws(() => browserHost(root.path, env), /Unexpected browser host/);
    for (const name of ['example.app', 'Example.Integration', 'EXAMPLE.UNIT']) {
        writeFileSync(inventory, JSON.stringify({ ...projects, browserHost: name }));
        assert.throws(() => browserHost(root.path, env), /separate from apps and backend tests/);
    }
    for (const invalid of [{}, { ...projects, apps: [null] }, { ...projects, backendTests: [] }]) {
        writeFileSync(inventory, JSON.stringify({ ...invalid, browserHost: 'Example.Host' }));
        assert.throws(() => browserHost(root.path, env), /Invalid browser host inventory/);
    }
    assert.deepEqual(browserHost(root.path, { ...env, CI: 'true' }), {
        name: 'Trusted.Host',
        path: env.DRN_BROWSER_HOST_PROJECT,
    });
});

test('retired deployment settings fail before reading the local inventory', () => {
    using root = mkdtempDisposableSync(join(tmpdir(), 'host-settings-'));
    const settings = ['SAMPLE_EXPECT_STRICT'];
    for (const prefix of ['SAMPLE_', 'SAMPLE_LAX_']) {
        for (const field of ['HOSTED_URL', 'TEST_EMAIL', 'TEST_PASSWORD', 'TEST_RECOVERY_CODE'])
            settings.push(prefix + field);
    }
    for (const key of settings) {
        assert.throws(
            () => browserHost(root.path, { [key]: 'private-marker' }),
            (error: unknown) => {
                assert.ok(error instanceof Error);
                assert.match(error.message, /disposable hosts only/);
                assert.doesNotMatch(error.message, /private-marker/);
                return true;
            },
        );
    }
});

test('CI accepts a renamed host only at its matching project path', () => {
    for (const project of [
        undefined,
        '/Host/Host.csproj',
        '../Host.csproj',
        'Host/Other.csproj',
        'Host/Host.csproj/extra',
        'Host-/Host-.csproj',
        'A..B/A..B.csproj',
    ])
        assert.throws(
            () => browserHost('.', { CI: 'true', DRN_BROWSER_HOST_PROJECT: project }),
            /Unexpected browser host/,
        );
});

test('an acknowledged clean exit clears the shutdown deadline', async () => {
    const host = { exitCode: null, signalCode: null, killed: false, kill: vi.fn(() => true), unref: vi.fn() };
    vi.useFakeTimers();
    try {
        await closeHost(host, Promise.resolve(0), true);
        await vi.advanceTimersByTimeAsync(30_000);
        assert.equal(host.kill.mock.calls.length, 0);
    } finally {
        vi.useRealTimers();
    }
});

test.each([true, false])('force termination when shutdown stalls, listening=%s', async (listening) => {
    const stopped = Promise.withResolvers<number | null>();
    const kill = vi.fn((signal?: NodeJS.Signals | number) => {
        if (signal === 'SIGKILL') stopped.resolve(null);
        return true;
    });
    const host = { exitCode: null, signalCode: null, killed: !listening, kill, unref: vi.fn() };
    vi.useFakeTimers();
    try {
        const failed = assert.rejects(closeHost(host, stopped.promise, listening), /Host did not complete/);
        await vi.advanceTimersByTimeAsync(29_999);
        assert.equal(kill.mock.calls.length, 0);
        await vi.advanceTimersByTimeAsync(1);
        await failed;
        assert.deepEqual(kill.mock.calls, [['SIGKILL']]);
    } finally {
        vi.useRealTimers();
    }
});

test('a failed kill cannot hold the runner open forever', async () => {
    const host = { exitCode: null, signalCode: null, killed: false, kill: vi.fn(() => false), unref: vi.fn() };
    vi.useFakeTimers();
    try {
        const stopped = Promise.withResolvers<number | null>();
        const failed = assert.rejects(closeHost(host, stopped.promise, false), /Host shutdown timed out/);
        await vi.advanceTimersByTimeAsync(35_000);
        await failed;
        assert.deepEqual(host.kill.mock.calls, [[], ['SIGKILL']]);
        assert.equal(host.unref.mock.calls.length, 1);
    } finally {
        vi.useRealTimers();
    }
});
