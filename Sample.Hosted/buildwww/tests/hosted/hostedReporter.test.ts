import type { FullConfig, FullResult, Suite, TestCase, TestResult, TestStep } from '@playwright/test/reporter';
import assert from 'node:assert/strict';
import { mkdtempDisposableSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test, vi } from 'vitest';
import { ManagedHostedOutput } from './hostedOutput.ts';
import HostedReporter from './hostedReporter.ts';
import { requiredScenarios } from './pages.ts';

const marker = 'private@example.test';
const annotations = requiredScenarios.map((description) => ({ type: 'rendered', description }));
const passed: TestResult = {
    status: 'passed',
    retry: 0,
    duration: 10,
    startTime: new Date(),
    parallelIndex: 0,
    workerIndex: 0,
    annotations: [],
    attachments: [],
    errors: [],
    stderr: [],
    stdout: [],
    steps: [],
};

function journey(file = 'profile', line = 1, title = 'Public title') {
    return {
        id: file + line,
        title,
        location: { file: file + '.spec.ts', line, column: 1 },
        expectedStatus: 'passed',
    } as TestCase;
}

function capture(tests: TestCase[], run: (reporter: HostedReporter) => void, status: FullResult['status'] = 'passed') {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
    const output = new ManagedHostedOutput();
    const reporter = new HostedReporter();
    // Only intercept synchronous reporter events. Vitest may use the same IPC channel.
    const original = Object.getOwnPropertyDescriptor(process, 'send');
    const progress = vi.fn((message: unknown, callback?: (error: null) => void) => {
        output.receive(message);
        callback?.(null);
        return true;
    });
    try {
        Object.defineProperty(process, 'send', { configurable: true, value: progress });
        reporter.onBegin({ workers: 1 } as FullConfig, { allTests: () => tests } as Suite);
        run(reporter);
        const result = reporter.onEnd({ status, startTime: new Date(), duration: 121_680 });
        return { result, log, errors, progress, output };
    } finally {
        if (original) Object.defineProperty(process, 'send', original);
        else delete process.send;
    }
}

test.each(['complete', 'missing', 'skipped', 'unknown', 'runner'])('managed reporter checks %s', async (scenario) => {
    using directory = mkdtempDisposableSync(join(tmpdir(), 'hosted-summary-'));
    const summary = join(directory.path, 'summary.md');
    vi.stubEnv('GITHUB_STEP_SUMMARY', summary);
    vi.stubEnv('DRN_PRIVACY_PROBE', undefined);
    const first = journey();
    const other = journey('home');
    const proofs = annotations.filter(({ description }) => scenario !== 'missing' || description !== 'lax-navigation');
    if (scenario === 'unknown') proofs.push({ type: 'rendered', description: marker });
    const { result, log, errors, progress, output } = capture([first, other], (reporter) => {
        first.title = 'Changed after discovery';
        reporter.onTestEnd(first, { ...passed, annotations: proofs });
        reporter.onTestEnd(other, { ...passed, status: scenario === 'skipped' ? 'skipped' : 'passed' });
        if (scenario === 'runner') reporter.onError();
    });
    assert.deepEqual(progress.mock.calls[1], [{ hostedProgress: '✓ 1 profile.spec.ts:1:1 › Public title (10ms)' }]);
    const complete = scenario === 'complete';
    assert.deepEqual(await result, complete ? undefined : { status: 'failed' });
    const completed = log.mock.calls.flat().includes('Hosted Razor coverage complete');
    assert.equal(completed, complete);
    assert.equal(output.finish(complete ? 0 : 1, completed), complete);
    const markdown = readFileSync(summary, 'utf8');
    assert.doesNotMatch(markdown, /Failures \(|<details>|Public title/);
    assert.equal(markdown.includes('Hosted Playwright runner failed'), scenario === 'runner');
    assert.equal(markdown.includes('Missing browser proof'), scenario === 'missing');
    if (scenario === 'missing') assert.match(markdown, /Missing browser proof lax-navigation/);
    if (complete) assert.match(markdown, /Browser scenarios \| 22 \| 22 \| 100.0%/);
    if (scenario === 'unknown') assert.match(markdown, /Unexpected or duplicate scenario unknown/);
    assert.ok(!JSON.stringify([markdown, log.mock.calls, errors.mock.calls, progress.mock.calls]).includes(marker));
});

function failedStep(title: string, steps: TestStep[] = []) {
    const step: Partial<TestStep> = { title, steps, category: 'test.step', error: { message: marker } };
    return step as TestStep;
}

test('the two hosted failures show their discovery labels once and list missing proofs separately', async () => {
    using directory = mkdtempDisposableSync(join(tmpdir(), 'hosted-summary-'));
    const summary = join(directory.path, 'summary.md');
    vi.stubEnv('GITHUB_STEP_SUMMARY', summary);
    vi.stubEnv('DRN_PRIVACY_PROBE', undefined);
    const profileTitle = 'picture validation and account isolation across tabs protect images and feedback';
    const toolsTitle = 'server failures and browser errors have distinct notification references';
    const profile = journey('profile', 211, profileTitle);
    const tools = journey('tools', 148, toolsTitle);
    const others = Array.from({ length: 75 }, (_, index) => journey('home', index + 1));
    const missing = ['picture', 'feedback-account-switch'];
    const proofs = annotations.filter(({ description }) => !missing.includes(description));
    const { result, log, errors, output, progress } = capture(
        [...others, profile, tools],
        (reporter) => {
            for (const other of others) {
                reporter.onTestEnd(other, { ...passed, annotations: other === others[0] ? proofs : [] });
            }
            profile.title = marker;
            profile.location.file = 'changed.spec.ts';
            const failure = { ...passed, status: 'failed' as const, errors: [{ message: marker, stack: marker }] };
            const accountSwitch = failedStep('account switch', [failedStep('pending undo')]);
            reporter.onTestEnd(profile, { ...failure, duration: 123, steps: [accountSwitch] });
            reporter.onTestEnd(profile, { ...passed, retry: 1 });
            reporter.onTestEnd(tools, { ...failure, duration: 456, steps: [failedStep('browser report')] });
        },
        'failed',
    );
    assert.deepEqual(await result, { status: 'failed' });
    assert.equal(output.finish(1, false), false);
    const markdown = readFileSync(summary, 'utf8');
    const terminal = [...log.mock.calls, ...errors.mock.calls].flat().join('\n');
    assert.ok(markdown.includes('| 77 | 75 | 2 | 0 | 0 | 121.68s |'));
    assert.match(markdown, /Failures \(2\)[\s\S]*Hosted browser coverage/);
    assert.match(terminal, /75\/77 passed, 2 failed in 121.68s/);
    for (const text of [markdown, terminal]) {
        assert.equal(text.split('profile.spec.ts:211:1 › ' + profileTitle).length, 2);
        assert.equal(text.split('tools.spec.ts:148:1 › ' + toolsTitle).length, 2);
        assert.ok(text.includes('failed during pending undo') && text.includes('123ms'));
        assert.doesNotMatch(text, /failed during account switch/);
        assert.ok(text.includes('failed during browser report') && text.includes('456ms'));
        assert.match(text, /Browser scenarios \| 20 \| 22 \| 90.9%/);
        assert.match(text, /Missing browser proof picture/);
        assert.match(text, /Missing browser proof feedback-account-switch/);
        assert.doesNotMatch(text, /changed\.spec|runner failed/);
    }
    assert.ok(!JSON.stringify([markdown, terminal, progress.mock.calls]).includes(marker));
});

test('a timeout keeps only location, status, duration and unsuccessful proof for unsafe labels', async () => {
    vi.stubEnv('GITHUB_STEP_SUMMARY', undefined);
    vi.stubEnv('DRN_PRIVACY_PROBE', undefined);
    const first = journey('tools', 3, marker);
    const { result, log, errors, output, progress } = capture([first], (reporter) => {
        reporter.onTestEnd(first, {
            ...passed,
            status: 'timedOut',
            annotations: [{ type: 'rendered', description: 'picture' }],
            steps: [failedStep(marker)],
        });
    });
    assert.deepEqual(await result, { status: 'failed' });
    assert.equal(output.finish(1, false), false);
    assert.equal(errors.mock.calls.flat().join(), 'tools.spec.ts:3:1 | timedOut (10ms)');
    assert.match(log.mock.calls.flat().join(), /Unsuccessful scenario picture/);
    assert.ok(!JSON.stringify([log.mock.calls, errors.mock.calls, progress.mock.calls]).includes(marker));
});

test('all bounded hosted failures reach the job summary beyond the default renderer limit', async () => {
    using directory = mkdtempDisposableSync(join(tmpdir(), 'hosted-summary-'));
    const summary = join(directory.path, 'summary.md');
    vi.stubEnv('GITHUB_STEP_SUMMARY', summary);
    vi.stubEnv('DRN_PRIVACY_PROBE', undefined);
    const cases = Array.from({ length: 26 }, (_, index) => journey('home', index + 1));
    const { result, errors, output } = capture(cases, (reporter) => {
        for (const item of cases) reporter.onTestEnd(item, { ...passed, status: 'failed' });
    });
    assert.deepEqual(await result, { status: 'failed' });
    assert.equal(output.finish(1, false), false);
    const markdown = readFileSync(summary, 'utf8');
    assert.equal(markdown.split('<details>').length, 27);
    assert.equal(errors.mock.calls.length, 26);
    assert.doesNotMatch(markdown, /additional failures/);
});

test('privacy probe failures send no test data and cannot publish a summary', async () => {
    vi.stubEnv('DRN_PRIVACY_PROBE', '1');
    const stages = ['navigation', 'matcher', 'teardown'];
    const probes = stages.map((stage) => journey(stage, 1, marker));
    const { result, log, errors, progress } = capture(
        probes,
        (reporter) => {
            for (const [index, probe] of probes.entries()) {
                reporter.onTestEnd(probe, {
                    ...passed,
                    status: 'failed',
                    annotations: [{ type: 'probe', description: stages[index]! }],
                    errors: [{ message: marker }],
                });
            }
        },
        'failed',
    );
    assert.deepEqual(await result, { status: 'failed' });
    assert.deepEqual(log.mock.calls, [['Hosted privacy failures observed']]);
    assert.equal(errors.mock.calls.length, 0);
    assert.equal(progress.mock.calls.length, 0);
});
