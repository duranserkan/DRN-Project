import type { FullConfig, FullResult, Reporter, Suite, TestCase, TestResult } from '@playwright/test/reporter';
import { printCoverageReport } from '../reporters/summary.ts';
import { managed } from './control.ts';
import {
    hostedFailure,
    hostedLabel,
    hostedSuccess,
    printHostedSummary,
    validReport,
    type HostedReport,
} from './hostedOutput.ts';
import type { Outcome } from './pageCoverage';
import { requiredScenarios } from './pages.ts';

function progress(line: string) {
    if (managed) process.send?.({ hostedProgress: line });
    else console.log(line);
}

function sendReport(report: HostedReport) {
    // Wait for the final IPC write before Playwright exits, including for a full suite of failures.
    return new Promise<boolean>((resolve) => {
        if (process.send) process.send({ hostedResult: report }, (error) => resolve(!error));
        else resolve(false);
    });
}

// Capture public names at discovery, before any account fixtures or test steps run.
export default class HostedReporter implements Reporter {
    private readonly labels = new Map<string, string>();
    private readonly listing: boolean;
    private selected = 0;
    private passed = 0;
    private readonly failures: HostedReport['failures'] = [];
    private skipped = 0;
    private runnerFailed = false;
    private readonly proofs: Outcome[] = [];
    private readonly probes = new Set<string>();
    private readonly probe = managed && process.env.DRN_PRIVACY_PROBE === '1';

    constructor(options: { _mode?: string } = {}) {
        this.listing = options._mode === 'list';
    }

    printsToStdio() {
        return !this.listing;
    }

    onBegin(config: FullConfig, suite: Suite) {
        const tests = suite.allTests();
        this.selected = tests.length;
        if (this.listing || this.probe) return;
        for (const test of tests) this.labels.set(test.id, hostedLabel(test));
        progress(`Running ${this.selected} tests using ${config.workers} worker${config.workers === 1 ? '' : 's'}`);
    }

    onError() {
        this.runnerFailed = true;
    }

    onTestEnd(test: TestCase, result: TestResult) {
        // A manual retry must neither erase the first failure nor count as another selected test.
        if (result.retry > 0) return;
        const completed = test.expectedStatus === 'passed' && result.status === 'passed';
        if (completed) {
            this.passed++;
            const label = this.labels.get(test.id);
            if (label) progress(`✓ ${this.passed} ${label} (${result.duration}ms)`);
        } else if (result.status === 'skipped') this.skipped++;
        else this.failures.push(hostedFailure(this.labels.get(test.id) ?? 'hosted', result));
        this.recordAnnotations(result, completed);
    }

    private recordAnnotations(result: TestResult, completed: boolean) {
        for (const annotation of result.annotations) {
            if (annotation.type === 'probe' && annotation.description && result.status === 'failed')
                this.probes.add(annotation.description);
            if (annotation.type === 'rendered') {
                const id = annotation.description ?? '';
                this.proofs.push({ scenario: requiredScenarios.includes(id) ? id : 'unknown', completed });
            }
        }
    }

    async onEnd(result: FullResult) {
        if (this.listing) return;
        const failed = { status: 'failed' as const };
        if (this.probe) {
            const armed = ['navigation', 'matcher', 'teardown'].every((stage) => this.probes.has(stage));
            const expected = this.selected === 3 && this.failures.length === 3 && result.status === 'failed';
            if (armed && !this.runnerFailed && expected) console.log('Hosted privacy failures observed');
            return failed;
        }
        const testFailure = result.status === 'failed' && this.failures.length > 0;
        const report: HostedReport = {
            selected: this.selected,
            passed: this.passed,
            skipped: this.skipped,
            duration: Math.round(result.duration),
            runnerFailed: this.runnerFailed || (result.status !== 'passed' && !testFailure),
            failures: this.failures,
            proofs: this.proofs,
        };
        if (!validReport(report)) return failed;
        if (managed) {
            if (!(await sendReport(report)) || !hostedSuccess(report, true)) return failed;
            console.log('Hosted Razor coverage complete');
            return;
        }
        const success = printHostedSummary(report, false);
        const coverageOk = printCoverageReport(
            process.env.PLAYWRIGHT_LCOV_REPORT,
            [],
            'Unable to read frontend line coverage.',
        );
        return success && coverageOk ? undefined : failed;
    }
}
