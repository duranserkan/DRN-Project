import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { existsSync, mkdtempDisposableSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { setImmediate as nextTurn } from 'node:timers/promises';
import { beforeEach, test, vi } from 'vitest';

const stages: string[] = [];
const included: string[] = [];
let failure: string;
const unitReport = 'SF:buildwww/app/ts/home.ts\nDA:1,0\nLH:0\nLF:1\nend_of_record\n';
const combinedReport = unitReport.replace('DA:1,0', 'DA:1,1').replace('LH:0', 'LH:1');

vi.mock('vitest/node', () => ({
    async startVitest(_filters: string[], options: { include: string[]; coverage: { reportsDirectory?: string } }) {
        stages.push('units');
        included.push(...options.include);
        if (failure === 'setup') throw new Error('Vitest setup failed');
        const directory = options.coverage.reportsDirectory;
        if (directory) writeFileSync(join(directory, 'lcov.info'), unitReport);
        // Exercise both completion orders without relying on elapsed time.
        if (failure === 'units') {
            await nextTurn();
            process.exitCode = 1;
        }
        stages.push('units finished');
    },
}));

vi.mock('node:child_process', () => ({
    spawn(command: string, args: string[], options: { env: NodeJS.ProcessEnv }) {
        assert.equal(command, process.execPath);
        assert.equal(args[0], '--run');
        const script = args[1]!;
        const child = new EventEmitter();
        const report = options.env.HOSTED_LCOV;
        if (script === 'test:browser:managed' && report) {
            assert.equal(report, options.env.DRN_HOSTED_LCOV);
            assert.equal(readFileSync(report, 'utf8'), unitReport);
            writeFileSync(report, combinedReport);
        }
        stages.push(script);
        const close = () => {
            stages.push(`${script} closed`);
            child.emit('close', script === failure ? 2 : 0);
        };
        if (failure === 'browser error') queueMicrotask(() => child.emit('error', new Error('Browser failed')));
        if (failure === 'units') queueMicrotask(close);
        else setImmediate(close);
        return child;
    },
}));

const fast = ['test:browser', 'units', 'units finished', 'test:browser closed'];
const all = [...fast, 'test:browser:managed', 'test:browser:managed closed'];

beforeEach(() => {
    const argv = process.argv;
    const previous = process.exitCode;
    vi.resetModules();
    vi.stubEnv('CI', undefined);
    vi.stubEnv('GITHUB_STEP_SUMMARY', undefined);
    stages.length = 0;
    included.length = 0;
    failure = '';
    process.argv = [process.execPath, 'run-tests.ts'];
    process.exitCode = 0;
    return () => {
        process.argv = argv;
        process.exitCode = previous;
        vi.unstubAllEnvs();
        vi.restoreAllMocks();
    };
});

test('overlapping selectors cannot broaden the default filter or repeat a test file', async () => {
    const file = 'buildwww/tests/reporters/summary.test.ts';
    process.argv.push('--default-pattern', file, file, 'buildwww/tests/**/*.test.ts');
    await import('./run-tests.ts');
    assert.deepEqual(included, [file]);
});

test('an excluded selector fails before launching any suite', async () => {
    process.argv.push('--browser', '--hosted', '--default-pattern', 'buildwww/tests/unit/**/*.test.ts');
    process.argv.push('buildwww/tests/reporters/summary.test.ts');
    await assert.rejects(import('./run-tests.ts'), /No matching frontend unit tests found for buildwww/);
    assert.deepEqual(stages, []);
});

test('a Vitest setup error waits for browser shutdown and prevents the hosted run', async () => {
    failure = 'setup';
    process.argv.push('--browser', '--hosted');
    await assert.rejects(import('./run-tests.ts'), /Vitest setup failed/);
    assert.deepEqual(stages, ['test:browser', 'units', 'test:browser closed']);
});

test('a browser error fails the run after close even if the exit code is zero', async () => {
    const log = vi.spyOn(console, 'error').mockImplementation(() => {});
    failure = 'browser error';
    process.argv.push('--browser', '--hosted');
    await import('./run-tests.ts');
    assert.deepEqual(stages, fast);
    assert.equal(process.exitCode, 1);
    assert.equal(log.mock.calls.length, 1);
});

test.each([
    { flags: ['--browser'], fail: '', expected: fast, status: 0 },
    { flags: ['--browser', '--hosted'], fail: '', expected: all, status: 0 },
    {
        flags: ['--browser', '--hosted'],
        fail: 'units',
        expected: ['test:browser', 'units', 'test:browser closed', 'units finished'],
        status: 1,
    },
    { flags: ['--browser', '--hosted'], fail: 'test:browser', expected: fast, status: 2 },
    { flags: ['--browser', '--hosted'], fail: 'test:browser:managed', expected: all, status: 2 },
    {
        flags: ['--hosted'],
        fail: '',
        expected: ['units', 'units finished', 'test:browser:full', 'test:browser:full closed'],
        status: 0,
    },
])('runner waits for $flags with failure "$fail"', async ({ flags, fail, expected, status }) => {
    failure = fail;
    process.argv.push(...flags);
    await import('./run-tests.ts');
    assert.deepEqual(stages, expected);
    assert.equal(process.exitCode, status);
});

test.each([
    { ci: false, fail: '' },
    { ci: true, fail: '' },
    { ci: true, fail: 'test:browser:managed' },
])('only successful hosted runs publish merged LCOV (CI=$ci, failure=$fail)', async ({ ci, fail }) => {
    using directory = mkdtempDisposableSync(join(process.cwd(), '.coverage-test-'));
    const report = join(directory.path, 'combined.info');
    vi.stubEnv('HOSTED_LCOV', join(directory.path, 'different.info'));
    if (ci) vi.stubEnv('CI', 'true');
    vi.spyOn(console, 'log').mockImplementation(() => {});
    failure = fail;
    process.argv.push('--browser', '--hosted', '--report', report, '--include', 'buildwww/app/**/*.ts');
    if (!ci) process.argv.push('--coverage');
    await import('./run-tests.ts');
    assert.deepEqual(stages, all);
    assert.equal(process.exitCode, fail ? 2 : 0);
    if (fail) assert.ok(!existsSync(report));
    else assert.equal(readFileSync(report, 'utf8'), combinedReport);
});
