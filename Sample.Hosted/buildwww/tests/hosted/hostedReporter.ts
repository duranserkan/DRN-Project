import { basename } from 'node:path';
import type { FullConfig, FullResult, Reporter, Suite, TestCase, TestResult } from '@playwright/test/reporter';
import { printCoverageReport } from '../reporters/summary.ts';
import { managed } from './control.ts';
import { hostedLabel, printHostedSummary } from './hostedOutput.ts';
import { compareOutcomes, type Outcome } from './pageCoverage.ts';
import { requiredScenarios } from './pages.ts';

function progress(line: string) {
    if (managed) process.send?.({ hostedProgress: line });
    else console.log(line);
}

// Capture public names at discovery, before any account fixtures or test steps run.
export default class HostedReporter implements Reporter {
    private readonly labels = new Map<string, string>();
    private readonly listing: boolean;
    private selected = 0;
    private passed = 0;
    private failures = 0;
    private skipped = 0;
    private runnerFailed = false;
    private readonly proofs: Outcome[] = [];
    private readonly probes = new Set<string>();

    constructor(options: { _mode?: string } = {}) {
        this.listing = options._mode === 'list';
    }

    printsToStdio() {
        return !this.listing;
    }

    onBegin(config: FullConfig, suite: Suite) {
        const tests = suite.allTests();
        this.selected = tests.length;
        if (this.listing || process.env.DRN_PRIVACY_PROBE === '1') return;
        for (const test of tests) this.labels.set(test.id, hostedLabel(test));
        progress(`Running ${this.selected} tests using ${config.workers} worker${config.workers === 1 ? '' : 's'}`);
    }

    onError() {
        this.runnerFailed = true;
        console.error('Hosted Playwright runner failed');
    }

    onTestEnd(test: TestCase, result: TestResult) {
        const completed = test.expectedStatus === 'passed' && result.status === 'passed' && result.retry === 0;
        if (completed) {
            this.passed++;
            const label = this.labels.get(test.id);
            if (label) progress(`✓ ${this.passed} ${label} (${result.duration}ms)`);
        } else {
            const file = basename(test.location.file);
            if (result.status === 'skipped') this.skipped++;
            else this.failures++;
            const name = /^[a-zA-Z]+\.(spec|probe)\.ts$/.test(file) ? file : 'hosted';
            console.error(`Hosted ${result.status} at ${name}:${test.location.line}`);
        }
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

    onEnd(result: FullResult) {
        if (this.listing) return;
        if (managed && process.env.DRN_PRIVACY_PROBE === '1') {
            const armed = ['navigation', 'matcher', 'teardown'].every((stage) => this.probes.has(stage));
            if (armed && !this.runnerFailed && this.selected === 3 && this.failures === 3 && result.status === 'failed')
                console.log('Hosted privacy failures observed');
            return Promise.resolve({ status: 'failed' as const });
        }
        const errors = managed ? compareOutcomes(requiredScenarios, this.proofs) : [];
        for (const error of errors) console.error(error);
        const success =
            result.status === 'passed' &&
            !this.runnerFailed &&
            !this.failures &&
            this.passed > 0 &&
            (!managed || this.passed === this.selected) &&
            !errors.length;
        const didNotRun = Math.max(0, this.selected - this.passed - this.failures - this.skipped);
        if (managed) {
            const verified = new Set(
                this.proofs
                    .filter((proof) => proof.completed && requiredScenarios.includes(proof.scenario))
                    .map((proof) => proof.scenario),
            );
            console.log(
                `Hosted results ${Math.round(result.duration)} ${this.passed} ${this.failures} ${this.skipped} ${didNotRun} ${verified.size}`,
            );
        } else printHostedSummary(success, result.duration, this.passed, this.failures, this.skipped, didNotRun);
        const coverageOk =
            managed ||
            printCoverageReport(process.env.PLAYWRIGHT_LCOV_REPORT, [], 'Unable to read frontend line coverage.');
        if (!success || !coverageOk) return Promise.resolve({ status: 'failed' as const });
        if (managed) console.log('Hosted Razor coverage complete');
        return undefined;
    }
}
