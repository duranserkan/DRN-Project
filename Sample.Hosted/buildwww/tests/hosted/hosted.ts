import { test as base, type Browser, type BrowserContext, type TestInfo } from '@playwright/test';
import { challenge, verifySignIn } from './accounts.ts';
import { closeTabs, openTab, startCoverage } from './browserCoverage.ts';
import { account, managed, origin, proof, type Suite } from './control.ts';
import { missingRenders, renderedPage } from './pageCoverage.ts';
import { owners } from './pages.ts';

export { expect } from '@playwright/test';

type Session = 'anonymous' | 'user' | 'developer';
type State = Awaited<ReturnType<BrowserContext['storageState']>>;
type Options = { suite: Suite; session: Session; protectOutput: void };

// Only read-only shell journeys reuse a sign-in. Every test still receives a new browser context.
const sessions = new Map<Session, State>();
const renders = new WeakMap<TestInfo, ReadonlySet<string>>();

async function shellState(browser: Browser, baseURL: string, slot: 'reader' | 'developer'): Promise<State> {
    await using context = await browser.newContext({ baseURL });
    try {
        const page = await openTab(context);
        const application = new URL(baseURL);
        await challenge(page, application.origin, await account('shell', slot));
        await verifySignIn(page, application.origin, await proof('totp', 'shell', slot));
        return { cookies: await context.cookies(), origins: [] };
    } finally {
        await closeTabs(context);
    }
}

export const test = base.extend<Options>({
    suite: ['shell', { option: true }],
    session: ['anonymous', { option: true }],
    baseURL: async ({ suite }, provide) => {
        await provide(origin(suite));
    },
    storageState: async ({ browser, session, suite, baseURL }, provide) => {
        if (session === 'anonymous') return provide(undefined);
        if (suite !== 'shell' || !baseURL) throw new Error('Only read-only shell sessions may be shared');
        let state = sessions.get(session);
        if (!state) {
            state = await shellState(browser, baseURL, session === 'user' ? 'reader' : 'developer');
            sessions.set(session, state);
        }
        await provide(state);
    },
    page: async ({ page, context, baseURL }, provide, info) => {
        if (managed && baseURL) {
            const application = new URL(baseURL);
            const observed = new Set<string>();
            renders.set(info, observed);
            page.on('response', (response) => {
                const key = renderedPage(response, page.mainFrame(), application.origin);
                if (key) observed.add(key);
            });
        }
        try {
            await startCoverage(page);
            await provide(page);
        } finally {
            renders.delete(info);
            await closeTabs(context);
        }
    },
    protectOutput: [
        async ({ browserName }, runTest, info) => {
            if (process.env.CI && !managed) throw new Error('CI must use the disposable Playwright host');
            if (browserName !== 'chromium') throw new Error('Expected Chromium');
            const { trace, video, screenshot } = info.project.use;
            if (trace !== 'off' || video !== 'off' || screenshot !== 'off')
                throw new Error('Hosted browser recording must be off');
            try {
                await runTest();
            } finally {
                // Playwright writes error-context.md independently of the reporter and tracing.
                // Retain the failure status without any raw error, call log or matcher snapshot.
                if (info.errors.length) info.errors.splice(0, info.errors.length, {});
            }
        },
        { auto: true },
    ],
});

export function complete(scenario: string) {
    if (!managed) return;
    const info = test.info();
    const observed = renders.get(info);
    if (!observed || missingRenders(scenario, owners, observed).length)
        throw new Error('Required Razor response missing');
    info.annotations.push({ type: 'rendered', description: scenario });
}
