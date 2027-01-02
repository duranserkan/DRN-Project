import assert from 'node:assert/strict';
import { test, vi } from 'vitest';
import { hostedLabel, ManagedHostedOutput, type HostedReport } from './hostedOutput.ts';
import { requiredScenarios } from './pages.ts';

const location = { file: 'tests/new-page.spec.ts', line: 6, column: 5 };
const source = 'new-page.spec.ts:6:5';

test('discovered titles include new parameterized cases without a registry', () => {
    const title = '/NewPage renders its own page with HTTP 200';
    assert.equal(hostedLabel({ location, title }), `${source} › ${title}`);
});

test('unsafe titles fall back to the source location', () => {
    for (const title of [
        '/Reset?ticket=secret',
        'https://example.test',
        'opened file:/example/fixture',
        'drive C:/example/fixture',
        'host example.test',
        'host 192.0.2.15',
        'host localhost:8443',
        'password: placeholder',
        'Bearer placeholder',
        'a'.repeat(32),
        'reader@example.test',
        'title\n::warning::private',
        'a'.repeat(161),
    ])
        assert.equal(hostedLabel({ location, title }), source);
});

test('the discovery label uses only the available valid parts of the spec location', () => {
    const title = 'Visible';
    assert.equal(hostedLabel({ location: { ...location, column: 0 }, title }), 'new-page.spec.ts:6 › Visible');
    assert.equal(hostedLabel({ location: { ...location, line: -1 }, title }), 'new-page.spec.ts › Visible');
    assert.equal(hostedLabel({ location: { ...location, file: 'unsafe?.spec.ts' }, title }), 'hosted');
});

const complete: HostedReport = {
    selected: 1,
    passed: 1,
    skipped: 0,
    duration: 10,
    runnerFailed: false,
    failures: [],
    proofs: requiredScenarios.map((scenario) => ({ scenario, completed: true })),
};

test('malformed or duplicate IPC reports and unsafe progress never reach the summary', () => {
    vi.stubEnv('GITHUB_STEP_SUMMARY', undefined);
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
    const marker = 'private@example.test';
    const failure = { name: source, duration: 1, status: 'failed', step: '' };
    const failed = { ...complete, passed: 0 };
    for (const hostedResult of [
        null,
        { ...complete, selected: 501 },
        { ...complete, duration: NaN },
        { ...complete, error: marker },
        { ...complete, passed: 2 },
        { ...complete, proofs: [{ scenario: marker, completed: false }] },
        { ...complete, failures: [failure] },
        { ...failed, failures: [{ ...failure, duration: -1 }] },
        { ...failed, failures: [{ ...failure, status: marker }] },
        { ...failed, failures: [{ ...failure, step: marker }] },
        { ...failed, failures: [{ ...failure, name: source + ' › ' + marker }] },
    ]) {
        const output = new ManagedHostedOutput();
        output.receive({ hostedProgress: '✓ 1 ' + source + ' › ' + marker + ' (10ms)' });
        output.receive({ hostedResult });
        assert.equal(output.finish(0, true), false);
    }
    const duplicate = new ManagedHostedOutput();
    duplicate.receive({ hostedResult: complete });
    duplicate.receive({ hostedResult: complete });
    assert.equal(duplicate.finish(0, true), false);
    assert.equal(log.mock.calls.length, 0);
    for (const call of errors.mock.calls) assert.deepEqual(call, ['\n### ❌ Hosted Playwright runner failed\n']);
});

test('success needs a report, a successful exit and the independent completion signal', () => {
    vi.stubEnv('GITHUB_STEP_SUMMARY', undefined);
    vi.spyOn(console, 'log').mockImplementation(() => {});
    const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
    assert.equal(new ManagedHostedOutput().finish(0, true), false);
    for (const code of [null, 1, 0]) {
        const output = new ManagedHostedOutput();
        output.receive({ hostedResult: { ...complete } });
        assert.equal(output.finish(code, code !== 0), false);
    }
    assert.equal(errors.mock.calls.length, 4);
});
