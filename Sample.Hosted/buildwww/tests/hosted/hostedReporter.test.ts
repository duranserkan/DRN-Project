import type { FullConfig, Suite, TestCase, TestResult } from '@playwright/test/reporter';
import assert from 'node:assert/strict';
import { test, vi } from 'vitest';
import HostedReporter from './hostedReporter.ts';
import { requiredScenarios } from './pages.ts';

vi.mock('./control.ts', () => ({ managed: true }));

test.each(['complete', 'missing', 'skipped', 'unknown'])('managed reporter checks %s evidence', async (scenario) => {
    vi.stubEnv('DRN_PRIVACY_PROBE', undefined);
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
    const reporter = new HostedReporter();
    const journey = {
        id: 'journey',
        title: 'Public title',
        location: { file: 'profile.spec.ts', line: 1, column: 1 },
        expectedStatus: 'passed',
    } as TestCase;
    const other = { ...journey, id: 'other' };
    const marker = 'private@example.test';
    const annotations = requiredScenarios.map((description) => ({ type: 'rendered', description }));
    if (scenario === 'missing') annotations.pop();
    if (scenario === 'unknown') annotations.push({ type: 'rendered', description: marker });
    const passed = { status: 'passed', retry: 0, duration: 10, annotations } as TestResult;
    // Only intercept synchronous reporter events. Vitest may use the same IPC channel.
    const original = Object.getOwnPropertyDescriptor(process, 'send');
    const progress = vi.fn((_message: unknown) => true);
    try {
        process.send = progress;
        reporter.onBegin({ workers: 1 } as FullConfig, { allTests: () => [journey, other] } as Suite);
        journey.title = 'Changed after discovery';
        reporter.onTestEnd(journey, passed);
        const status = scenario === 'skipped' ? 'skipped' : 'passed';
        reporter.onTestEnd(other, { ...passed, status, annotations: [] });
    } finally {
        if (original) Object.defineProperty(process, 'send', original);
        else delete process.send;
    }
    assert.deepEqual(progress.mock.calls[1], [{ hostedProgress: '✓ 1 profile.spec.ts:1:1 › Public title (10ms)' }]);
    const result = await reporter.onEnd({ status: 'passed', startTime: new Date(), duration: 20 });
    const complete = scenario === 'complete';
    assert.deepEqual(result, complete ? undefined : { status: 'failed' });
    assert.equal(log.mock.calls.flat().includes('Hosted Razor coverage complete'), complete);
    if (scenario === 'missing') assert.match(errors.mock.calls.flat().join(), /Missing browser proof/);
    if (scenario === 'unknown')
        assert.match(errors.mock.calls.flat().join(), /Unexpected or duplicate scenario unknown/);
    assert.ok(!JSON.stringify([log.mock.calls, errors.mock.calls, progress.mock.calls]).includes(marker));
});
