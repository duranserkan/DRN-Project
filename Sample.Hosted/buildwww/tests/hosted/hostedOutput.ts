import { basename } from 'node:path';
import type { TestCase, TestResult, TestStep } from '@playwright/test/reporter';
import { publishSummary, testSummary } from '../reporters/summary.ts';
import { compareOutcomes, type Outcome } from './pageCoverage.ts';
import { requiredScenarios } from './pages.ts';

const maxTests = 500;
const maxDuration = 86_400_000;
const publicSteps = new Set([
    'picture validation',
    'jpeg decoding',
    'png decoding',
    'warm cache',
    'feedback history',
    'pending undo',
    'account switch',
    'image denial',
    'server problem',
    'browser report',
    'notification references',
]);

type HostedFailure = { name: string; status: string; duration: number; step: string };
export type HostedReport = {
    selected: number;
    passed: number;
    skipped: number;
    duration: number;
    runnerFailed: boolean;
    failures: HostedFailure[];
    proofs: Outcome[];
};

function bounded(value: unknown, maximum: number): value is number {
    return typeof value === 'number' && Number.isInteger(value) && value >= 0 && value <= maximum;
}

function publicTitle(title: string) {
    const endpoint = /\/\/|::|: *[/\d]|(?:^| )\/\S+\/|\b[a-z0-9-]+\.[a-z]{2,}\b|\b(?:\d{1,3}\.){3}\d{1,3}\b/i;
    const credential = /\bbearer +\S+|\b(?:authorization|password|token|secret|api key) *:|[a-z0-9]{32}/i;
    return /^[a-zA-Z0-9 ,’.:/-]{1,160}$/.test(title) && !endpoint.test(title) && !credential.test(title);
}

// Titles are public declarations. Omit links, query strings, email addresses and control characters.
export function hostedLabel({ location, title }: Pick<TestCase, 'location' | 'title'>) {
    const file = basename(location.file);
    if (!/^[\w-]{1,96}\.spec\.ts$/.test(file)) return 'hosted';
    let source = file;
    if (bounded(location.line, 9_999_999) && location.line) {
        source += ':' + location.line;
        if (bounded(location.column, 9_999_999) && location.column) source += ':' + location.column;
    }
    return publicTitle(title) ? `${source} › ${title}` : source;
}

function failedStep(item: TestStep) {
    return item.category === 'test.step' && !!item.error && publicSteps.has(item.title);
}

export function hostedFailure(name: string, result: TestResult): HostedFailure {
    const failed = result.steps.find(failedStep);
    // Account switching has one nested level for persistence and Undo.
    const step = failed?.steps.find(failedStep)?.title ?? failed?.title ?? '';
    const status = result.status === 'passed' ? 'unexpected pass' : result.status;
    return { name, status, duration: Math.round(result.duration), step };
}

function safeLabel(value: unknown) {
    if (value === 'hosted') return true;
    if (typeof value !== 'string' || value.length > 300) return false;
    const label = /^[\w-]{1,96}\.spec\.ts(?::[1-9]\d{0,6}){0,2}(?: › (.+))?$/.exec(value);
    return !!label && (label[1] === undefined || publicTitle(label[1]));
}

function record(value: unknown): value is Record<string, unknown> {
    return !!value && typeof value === 'object' && !Array.isArray(value);
}

function validFailure(value: unknown) {
    if (!record(value) || Object.keys(value).length !== 4) return false;
    const { name, status, duration, step } = value;
    return (
        safeLabel(name) &&
        (status === 'failed' || status === 'timedOut' || status === 'interrupted' || status === 'unexpected pass') &&
        bounded(duration, maxDuration) &&
        typeof step === 'string' &&
        (!step || publicSteps.has(step))
    );
}

function validProof(value: unknown) {
    return (
        record(value) &&
        Object.keys(value).length === 2 &&
        typeof value.completed === 'boolean' &&
        typeof value.scenario === 'string' &&
        (value.scenario === 'unknown' || requiredScenarios.includes(value.scenario))
    );
}

// Validate the same bounded report before sending it and before publishing anything from the IPC channel.
export function validReport(value: unknown): value is HostedReport {
    if (!record(value) || Object.keys(value).length !== 7) return false;
    const { selected, passed, skipped, duration, runnerFailed, failures, proofs } = value;
    return (
        bounded(selected, maxTests) &&
        bounded(passed, selected) &&
        bounded(skipped, selected) &&
        bounded(duration, maxDuration) &&
        typeof runnerFailed === 'boolean' &&
        Array.isArray(failures) &&
        failures.length + passed + skipped <= selected &&
        failures.every(validFailure) &&
        Array.isArray(proofs) &&
        proofs.length <= 2 * requiredScenarios.length &&
        proofs.every(validProof)
    );
}

export function hostedSuccess(report: HostedReport, managed: boolean) {
    return (
        !report.runnerFailed &&
        report.passed > 0 &&
        !report.failures.length &&
        (!managed || (report.passed === report.selected && !compareOutcomes(requiredScenarios, report.proofs).length))
    );
}

function runnerFailure() {
    console.error(publishSummary('### ❌ Hosted Playwright runner failed'));
    return false;
}

export function printHostedSummary(report: HostedReport, managed: boolean) {
    const { passed, skipped, selected, duration } = report;
    const failed = report.failures.length;
    const counts = { passed, failed, skipped, didNotRun: selected - passed - failed - skipped, flaky: 0 };
    const failures = report.failures.map(({ name, status, duration, step }) => ({
        name,
        duration,
        message: step ? `${status} during ${step}` : status,
    }));
    const success = hostedSuccess(report, managed);
    console.log(testSummary('Frontend hosted tests (Playwright)', success, duration, counts, failures, maxTests));
    for (const failure of failures) console.error(`${failure.name} | ${failure.message} (${failure.duration}ms)`);
    if (managed) printScenarioCoverage(report.proofs);
    if (report.runnerFailed) runnerFailure();
    return success;
}

function printScenarioCoverage(proofs: Outcome[]) {
    const errors = compareOutcomes(requiredScenarios, proofs);
    const verified = new Set(proofs.filter((proof) => proof.completed).map((proof) => proof.scenario));
    const covered = requiredScenarios.filter((scenario) => verified.has(scenario)).length;
    const total = requiredScenarios.length;
    const percent = ((100 * covered) / total).toFixed(1);
    console.log(
        publishSummary(
            [
                '### Hosted browser coverage',
                '',
                '| Scope | Verified | Required | Coverage |',
                '| --- | ---: | ---: | ---: |',
                `| Browser scenarios | ${covered} | ${total} | ${percent}% |`,
                '',
                ...errors.map((error) => '- ' + error),
            ].join('\n'),
        ),
    );
}

// The managed child has no access to the job summary. Never forward its stdout or stderr.
export class ManagedHostedOutput {
    private report?: HostedReport;
    private invalid = false;
    private progress = 0;

    receive(message: unknown) {
        if (!record(message) || this.invalid) return;
        if ('hostedResult' in message) {
            if (this.report || Object.keys(message).length !== 1 || !validReport(message.hostedResult))
                this.invalid = true;
            else this.report = message.hostedResult;
            return;
        }
        const line = message.hostedProgress;
        if (this.report || typeof line !== 'string' || line.length > 340 || this.progress > maxTests) return;
        const pass = /^✓ \d{1,3} (.+) \(\d{1,8}ms\)$/.exec(line);
        if (/^Running \d{1,3} tests using \d{1,3} workers?$/.test(line) || (pass && safeLabel(pass[1]))) {
            this.progress++;
            console.log(line);
        }
    }

    finish(code: number | null, complete: boolean) {
        if (!this.report || this.invalid) return runnerFailure();
        const interrupted = code !== 0 && code !== 1;
        if (interrupted || (hostedSuccess(this.report, true) && (code !== 0 || !complete)))
            this.report.runnerFailed = true;
        return printHostedSummary(this.report, true);
    }
}
