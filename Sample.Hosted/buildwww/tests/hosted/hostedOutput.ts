import { basename } from 'node:path';
import type { TestCase } from '@playwright/test/reporter';
import { publishSummary, testSummary } from '../reporters/summary.ts';
import { requiredScenarios } from './pages.ts';

// Titles are public declarations. Omit links, query strings, email addresses and control characters.
export function hostedLabel({ location, title }: Pick<TestCase, 'location' | 'title'>) {
    const file = basename(location.file);
    if (!/^[\w-]+\.spec\.ts$/.test(file)) return 'hosted';
    const source = `${file}:${location.line}:${location.column}`;
    if (!/^[a-zA-Z0-9 ,’.:/-]{1,160}$/.test(title) || title.includes('//')) return source;
    return `${source} › ${title}`;
}

export function printHostedSummary(
    success: boolean,
    duration: number,
    passed: number,
    failed: number,
    skipped: number,
    didNotRun: number,
) {
    const counts = { passed, failed, skipped, didNotRun, flaky: 0 };
    console.log(testSummary('Frontend hosted tests (Playwright)', success, duration, counts, []));
}

export function printScenarioCoverage(covered: number) {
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
            ].join('\n'),
        ),
    );
}
