import type { Frame, Request, Response } from '@playwright/test';
import { requiredRenders, type Scenario } from './pages.ts';

export type Outcome = { scenario: string; completed: boolean };

type RenderResponse = Pick<Response, 'frame' | 'url' | 'headers' | 'status'> & {
    request(): Pick<Request, 'isNavigationRequest' | 'headers' | 'serviceWorker' | 'method'>;
};

// A redirect or denial cannot prove a successful render. Never retain queries or response bodies.
export function renderedPage(response: RenderResponse, mainFrame: Frame, origin: string) {
    if (response.status() !== 200) return;
    const request = response.request();
    if (!request.isNavigationRequest() && request.headers()['hx-boosted'] !== 'true') return;
    if (request.serviceWorker() || response.frame() !== mainFrame) return;
    const url = new URL(response.url());
    if (url.origin !== origin || !/^text\/html\s*(?:;|$)/i.test(response.headers()['content-type'] ?? '')) return;
    return request.method() + ' ' + url.pathname;
}

export function requireRenders(scenario: Scenario, observed: ReadonlySet<string> | undefined) {
    const expected = requiredRenders[scenario];
    if (!observed || !expected.length || expected.some((key) => !observed.has(key)))
        throw new Error('Required Razor response missing');
}

// Compare with the whole contract, independently of the selected Playwright suite.
export function compareOutcomes(required: readonly string[], results: readonly Outcome[]): string[] {
    const errors: string[] = [];
    const pending = new Set(required);
    if (!pending.size || pending.size !== required.length) errors.push('Empty or duplicate scenario contract');
    for (const result of results) {
        if (!pending.delete(result.scenario)) errors.push('Unexpected or duplicate scenario ' + result.scenario);
        if (!result.completed) errors.push('Unsuccessful scenario ' + result.scenario);
    }
    for (const scenario of pending) errors.push('Missing browser proof ' + scenario);
    return errors;
}
