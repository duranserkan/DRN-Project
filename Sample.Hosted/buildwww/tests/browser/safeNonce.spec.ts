import { expect, type Page } from '@playwright/test';
import { documentFor, test } from './classicScripts.ts';

const nonceCases = [
    { scenario: 'matching nonce', accepted: true },
    { scenario: 'missing nonce', scriptNonce: '', accepted: false },
    { scenario: 'mismatched nonce', scriptNonce: 'wrong-nonce', accepted: false },
    { scenario: 'matching nonce from another origin', crossOrigin: true, accepted: false },
    { scenario: 'neither header nor policy', sendHeader: false, accepted: false },
    { scenario: 'CSP nonce fallback', sendHeader: false, policy: "script-src 'nonce-response-nonce'", accepted: true },
    { scenario: 'self policy without script nonce', policy: "script-src 'self'", accepted: false },
    { scenario: 'inline policy without script nonce', policy: "script-src 'self' 'unsafe-inline'", accepted: false },
    {
        scenario: 'script policy overrides default',
        sendHeader: false,
        policy: "default-src 'nonce-response-nonce'; script-src 'none'",
        accepted: false,
    },
    {
        scenario: 'header matches both policies',
        policy: "script-src 'nonce-response-nonce', script-src-elem 'nonce-response-nonce'",
        accepted: true,
    },
    {
        scenario: 'header conflicts with second policy',
        policy: "script-src 'nonce-response-nonce', script-src-elem 'none'",
        accepted: false,
    },
];

for (const probe of nonceCases) {
    test(`safe-nonce filters swapped scripts: ${probe.scenario}`, async ({ page }) => {
        const { accepted, scriptNonce = 'response-nonce', crossOrigin = false, policy, sendHeader = true } = probe;
        // Omit page CSP so it cannot mask a failure of the extension's script filter.
        await page.route('**/nonce-probe-page', (route) =>
            route.fulfill({ contentType: 'text/html', body: documentFor('away', 'page-nonce', false) }),
        );
        await page.goto('/nonce-probe-page');
        const origin = new URL(page.url()).origin;
        const endpoint = new URL('/nonce-probe-response', crossOrigin ? 'http://127.0.0.1:4176' : origin).href;
        const nonceAttribute = scriptNonce ? ` nonce="${scriptNonce}"` : '';
        await page.route(endpoint, (route) => {
            const headers = {
                'Access-Control-Allow-Origin': origin,
                'Access-Control-Allow-Headers': '*',
                'Access-Control-Expose-Headers': 'HX-Nonce',
                ...(policy && { 'Content-Security-Policy': policy }),
                ...(sendHeader && { 'HX-Nonce': 'response-nonce' }),
            };
            if (route.request().method() === 'OPTIONS') return route.fulfill({ status: 204, headers });
            const content = `<p id="swapped">Swapped</p><script id="nonce-probe"${nonceAttribute}>document.body.dataset.probeRan = "yes";</script>`;
            return route.fulfill({
                headers,
                contentType: 'text/html',
                body: content,
            });
        });

        const response = await page.evaluate(
            async ({ endpoint, crossOrigin }) => {
                // Allow this fixture to reach the extension's response-origin check.
                if (crossOrigin) window.htmx.config.selfRequestsOnly = false;
                let response: { url: string; nonce: string | null } | undefined;
                document.addEventListener(
                    'htmx:beforeSwap',
                    (event) => {
                        const { xhr } = event.detail;
                        response = { url: xhr.responseURL, nonce: xhr.getResponseHeader('HX-Nonce') };
                    },
                    { once: true },
                );
                await window.htmx.ajax('get', endpoint, { source: document.body, target: 'main', swap: 'innerHTML' });
                return response;
            },
            { endpoint, crossOrigin },
        );
        expect(response).toEqual({ url: endpoint, nonce: sendHeader ? 'response-nonce' : null });
        await expect(page.locator('main #swapped')).toHaveText('Swapped');
        await expect(page.locator('main script#nonce-probe')).toHaveCount(accepted ? 1 : 0);
        const body = page.locator('body');
        if (accepted) await expect(body).toHaveAttribute('data-probe-ran', 'yes');
        else await expect(body).not.toHaveAttribute('data-probe-ran');
    });
}

const nonceProbes = `<script>document.body.dataset.unauthorized = 'ran'</script>
    <script nonce="response-nonce">document.body.dataset.authorized = 'ran'</script>`;

async function expectOnlyAuthorizedScript(page: Page) {
    await expect(page.locator('main script')).toHaveCount(1);
    await expect(page.locator('body')).toHaveAttribute('data-authorized', 'ran');
    await expect(page.locator('body')).not.toHaveAttribute('data-unauthorized');
}

test('named form controls cannot bypass nonce filtering', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    await page.route('**/nonce-form', (route) =>
        route.fulfill({
            contentType: 'text/html',
            headers: { 'HX-Nonce': 'response-nonce' },
            body: `<p>Swapped</p><template><form hx-ext="ignore:safe-nonce">
                <input name="getAttribute"><input name="setAttribute">
                </form></template>${nonceProbes}`,
        }),
    );
    await page.evaluate(() => window.htmx.ajax('get', '/nonce-form', { source: document.body, target: 'main' }));
    await expect(page.locator('main p')).toHaveText('Swapped');
    await expectOnlyAuthorizedScript(page);
});

test('safe-nonce still filters a second swap requested by swapped markup', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    await page.route('**/nonce-controls', (route) =>
        route.fulfill({
            contentType: 'text/html',
            body: `<body><template hx type="partial" hx-target="main">
                <div hx-ext="ignore:other,ignore: safe-nonce" hx-target="#nonce-output">
                    <button data-hx-ext="ignore&#58;safe-nonce" hx-get="/nonce-result">Continue</button>
                    <p>ignore:safe-nonce</p>
                </div><section id="nonce-output"></section>
            </template></body>`,
        }),
    );
    await page.route('**/nonce-result', (route) =>
        route.fulfill({
            contentType: 'text/html',
            headers: { 'HX-Nonce': 'response-nonce' },
            body: `<p>Second swap</p>${nonceProbes}`,
        }),
    );
    await page.evaluate(() => window.htmx.ajax('get', '/nonce-controls', { source: document.body, target: 'main' }));
    const controls = page.locator('main div[hx-ext]');
    await controls.getByRole('button', { name: 'Continue' }).click();
    await expect(page.locator('#nonce-output p')).toHaveText('Second swap');
    await expectOnlyAuthorizedScript(page);
    await expect(controls).toHaveAttribute('hx-ext', 'ignore:other');
    await expect(controls.locator('p')).toHaveText('ignore:safe-nonce');
});

test('safe-nonce filters scripts before HTMX activates nested partial templates', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    await page.route('**/nonce-partials', (route) =>
        route.fulfill({
            contentType: 'text/html',
            headers: { 'Content-Security-Policy': "script-src 'nonce-response-nonce'" },
            // A leading template parses into the document head. HTMX swaps the response body.
            body: `<body>
                <template hx type="partial" hx-target="main">
                    <template hx type="partial" hx-target="main">
                        <p>Partial content</p>
                        ${nonceProbes}
                    </template>
                </template>
            </body>`,
        }),
    );
    await page.evaluate(() => window.htmx.ajax('get', '/nonce-partials', { source: document.body, target: 'main' }));
    await expect(page.locator('main p')).toHaveText('Partial content');
    await expectOnlyAuthorizedScript(page);
});
