import type { Page, Request } from '@playwright/test';
import { test, expect, complete } from './hosted.ts';
import { clientReport, openHome, openHtmx, openNotifications, notificationButton } from './fixturePage.ts';
import { expectNoHorizontalOverflow, followBoostedLink, phoneViewport, skipToContent } from './pageChecks.ts';

test.use({ session: 'user' });

declare global {
    interface Window {
        behaviorRegistrations: number;
    }
}

test('the signed-in home page exposes the account navigation and tools', async ({ page }) => {
    await openHome(page);
    await expect(page.getByRole('heading', { name: 'Examples', level: 2, exact: true })).toBeVisible();
    const mainMenu = page.getByRole('navigation', { name: 'Main navigation' });
    await expect(mainMenu.getByRole('link', { name: 'Home', exact: true })).toHaveAttribute('aria-current', 'page');
    await expect(mainMenu.getByRole('button', { name: 'Dashboard' })).toBeDisabled();
    await expect(page.getByRole('complementary', { name: 'Tools' })).toBeVisible();
    const bell = notificationButton(page);
    await expect(bell).toBeVisible();
    await expect(bell).toHaveCSS('display', 'flex');
    await expect(bell).not.toHaveAttribute('class', /@/);
    await expect(bell).toHaveAttribute('aria-controls', 'offCanvasSidebarActionCanvasNotifications');
    await expect(page.locator('[data-notification-context]')).toHaveCount(1);
    const assets = await page.evaluate(() => {
        const scripts = Array.from(document.head.querySelectorAll<HTMLScriptElement>('script[src]'));
        const styles = Array.from(document.head.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]'));
        return {
            scripts: scripts.length > 0 && scripts.every((script) => script.defer && script.nonce),
            styles: styles.length > 0 && styles.every((style) => style.sheet !== null),
            integrity: [...scripts, ...styles].every((asset) => asset.integrity.startsWith('sha256-')),
        };
    });
    expect(assets).toEqual({ scripts: true, styles: true, integrity: true });

    await page.setViewportSize(phoneViewport);
    const main = page.getByRole('main');
    await skipToContent(page, 'Skip to main content', main.getByRole('heading', { level: 1 }));
    await expectNoHorizontalOverflow(main);
    const toggle = page.getByRole('button', { name: 'Toggle main menu' });
    await expect(mainMenu).toBeHidden();
    await toggle.press('Enter');
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await expect(page.getByRole('complementary', { name: 'Main menu' })).toHaveClass(/\bshow\b/);
    await expect(mainMenu.getByRole('link', { name: 'Home', exact: true })).toBeInViewport();
    await toggle.press('Space');
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await expect(mainMenu).toBeHidden();
    complete('home');
});

async function htmx(
    page: Page,
    button: string,
    method: string,
    handler: string | null,
    status: number,
    target?: string,
    csrf = true,
) {
    const endpoint = page.url();
    const [response] = await Promise.all([
        page.waitForResponse((item) => item.url().split('?')[0] === endpoint),
        page.getByRole('button', { name: button, exact: true }).click(),
    ]);
    const request = response.request();
    expect(request.method()).toBe(method);
    const query = new URL(request.url()).searchParams;
    expect(query.get('handler')).toBe(handler);
    expect(query.has('__RequestVerificationToken')).toBe(false);
    expect(await request.headerValue('hx-request')).toBe('true');
    if (target) expect(await request.headerValue('hx-target')).toBe(target);
    expect(Boolean(await request.headerValue('RequestVerificationToken'))).toBe(csrf);
    expect(response.status()).toBe(status);
    return response;
}

test('HTMX runs the authorized handler and swaps only a verified partial', async ({ page }) => {
    await openHtmx(page);
    const authorized = page.locator('#divJsTestOutput1');
    const blocked = page.locator('#divJsTestOutput2');
    await expect(authorized).toHaveText('ready to test');
    await expect(blocked).toHaveText('ready to test');
    await page.getByRole('button', { name: 'Run handlers' }).click();
    await expect(authorized).toHaveText(/^#btnJqueryTest works: Handler 1 /);
    await expect(blocked).toHaveText('ready to test');

    const result = page.locator('#auto-post-result').getByRole('alert');
    const sibling = page.locator('#disabled-post-result');
    await htmx(page, 'Test POST with auto CSRF token', 'POST', 'Auto', 200, 'auto-post-result');
    await expect(result).toContainText('Success (Automatic Razor Pages Validation)');
    await expect(result).toContainText('Test message for Post method with Auto CSRF token');
    await expect(sibling).toBeEmpty();
    await htmx(page, 'Test POST with disabled CSRF token', 'POST', 'Auto', 400, 'disabled-post-result', false);
    await expect(notificationButton(page, 1)).toBeVisible();
    await expect(sibling).toBeEmpty();
    await expect(result).toContainText('Request successful');
    await result.getByRole('button', { name: 'Dismiss result' }).click();
    await expect(result).toHaveCount(0);
    await expect(authorized).toHaveText(/^#btnJqueryTest works: Handler 1 /);
    complete('htmx');
});

test('HTMX validates the explicit GET but sends an ordinary GET without a token', async ({ page }) => {
    await openHtmx(page);
    await htmx(page, 'Test GET with explicit CSRF token', 'GET', 'ExplicitValidation', 200, 'explicit-get-result');
    const result = page.locator('#explicit-get-result').getByRole('alert');
    await expect(result).toContainText('Success (Explicit Validation)');
    await expect(result).toContainText('Test message for Get method with explicit CSRF token');
    await htmx(page, 'Test GET without CSRF token', 'GET', 'NoCsrfGet', 200, 'no-csrf-get-result', false);
    await expect(page.locator('#no-csrf-get-result').getByRole('alert')).toContainText('Not Required (GET Request)');
});

test('HTMX submits edited values but only swaps the verified form result', async ({ page }) => {
    await openHtmx(page);
    await page.getByLabel('Message with token').fill('Edited message');
    await htmx(page, 'Submit POST Form', 'POST', 'Auto', 200, 'post-form-result');
    const result = page.locator('#post-form-result').getByRole('alert');
    await expect(result).toContainText('Success (Automatic Razor Pages Validation)');
    await expect(result).toContainText('Edited message');

    const blocked = page.locator('#disabled-form-result');
    await expect(blocked).toBeEmpty();
    await page.getByLabel('Message without token').fill('Rejected message');
    const rejected = await htmx(page, 'Submit Form (No CSRF)', 'POST', 'Auto', 400, 'disabled-form-result', false);
    const submitted = new URLSearchParams(rejected.request().postData() ?? '');
    expect(submitted.get('message')).toBe('Rejected message');
    expect(submitted.has('__RequestVerificationToken')).toBe(false);
    await expect(notificationButton(page, 1)).toBeVisible();
    await expect(blocked).toBeEmpty();
    await expect(result).toContainText('Edited message');
});

for (const verb of ['Put', 'Patch', 'Delete']) {
    const method = verb.toUpperCase();
    test(`HTMX submits and swaps the verified ${method} result`, async ({ page }) => {
        await openHtmx(page);
        const target = `${verb.toLowerCase()}-result`;
        await htmx(page, `Send ${method} Request`, method, null, 200, target);
        const result = page.locator(`#${target}`).getByRole('alert');
        await expect(result).toContainText(`Success (${method} with Automatic Validation)`);
        await expect(result).toContainText(`Test message for ${verb} method with Auto CSRF token`);
    });
}

test('server failures and browser errors have distinct notification references', async ({ page }) => {
    await openHtmx(page);
    const reportUrl = new URL('../Api/Diagnostics/ClientError/Report', page.url()).href;
    const reports: Request[] = [];
    // Capture the beacon's Blob at the same boundary as the notification fixtures. Let the server accept it.
    await page.route(reportUrl, (route) => {
        reports.push(route.request());
        return route.continue();
    });
    const requestId = await test.step('server problem', async () => {
        const server = await htmx(page, 'Trigger server exception', 'POST', 'UnhandledException', 500);
        expect(await server.headerValue('content-type')).toMatch(/^application\/problem\+json(?:\s*;|$)/i);
        const problem: unknown = await server.json();
        if (
            !problem ||
            typeof problem !== 'object' ||
            !('requestId' in problem) ||
            typeof problem.requestId !== 'string'
        )
            throw new Error('Missing server request reference');
        expect(problem.requestId.trim()).not.toBe('');
        await expect(page.locator('.toast')).toHaveCount(1);
        await expect(notificationButton(page, 1)).toBeVisible();
        expect(reports.length).toBe(0);
        return problem.requestId;
    });
    const clientErrorId = await test.step('browser report', async () => {
        const [response] = await Promise.all([
            page.waitForResponse(reportUrl),
            page.getByRole('button', { name: 'Trigger browser exception' }).click(),
        ]);
        expect(reports.length).toBe(1);
        expect(response.request() === reports[0]).toBe(true);
        expect(response.request().method()).toBe('POST');
        expect(response.status()).toBe(200);
        const report = clientReport(reports[0]);
        expect(report.clientErrorId).not.toBe(requestId);
        return report.clientErrorId;
    });
    await test.step('notification references', async () => {
        const panel = await openNotifications(page, 2);
        const history = panel.getByRole('list', { name: 'Notification history' });
        // Expanding a group inserts nested list items for its occurrences.
        const groups = history.getByRole('listitem').filter({ has: page.locator('summary') });
        await expect(groups).toHaveCount(2);
        const server = groups.filter({ has: page.getByText('Server exception test', { exact: true }) });
        const browser = groups.filter({ has: page.getByText('Page error', { exact: true }) });
        await server.locator('summary').press('Enter');
        await expect(server.getByText(`Request reference: ${requestId}`, { exact: true })).toBeVisible();
        await browser.locator('summary').press('Enter');
        await expect(browser.getByText(`Client error reference: ${clientErrorId}`, { exact: true })).toBeVisible();
        await expect(panel.getByText(/^Request reference: .+/)).toHaveCount(1);
        await expect(panel.getByText(/^Client error reference: .+/)).toHaveCount(1);
        expect(reports.length).toBe(1);
    });
});

test('repeated test-page visits execute the bundle but attach only one disposable click handler', async ({ page }) => {
    const expectedMessage = 'Intentional unhandled browser exception from the HTMX test page.';
    let errors = 0;
    let unexpected = 0;
    page.on('pageerror', (error) => {
        if (error.message === expectedMessage) errors++;
        else unexpected++;
    });
    await openHome(page);
    await page.evaluate(() => {
        window.behaviorRegistrations = 0;
        const register = DRN.Onmount.register.bind(DRN.Onmount);
        DRN.Onmount.register = (...args) => {
            if (args[0] === '[data-js-unhandled-browser-exception]') window.behaviorRegistrations++;
            register(...args);
        };
    });

    const site = page.getByRole('navigation', { name: 'Site', exact: true });
    for (let visitNumber = 1; visitNumber <= 4; visitNumber++) {
        await site.getByRole('button', { name: 'Test pages' }).click();
        await expect(site.getByRole('link', { name: /Developer view/, includeHidden: true })).toHaveCount(0);
        await followBoostedLink(page, site.getByRole('link', { name: 'HTMX', exact: true }));
        await expect(page.getByRole('heading', { name: 'HTMX Test Cases', level: 1 })).toBeFocused();
        await expect.poll(() => page.evaluate(() => window.behaviorRegistrations)).toBe(visitNumber);
        expect(await page.evaluate(() => DRN.Onmount.listRegistrationKeys())).toContain(
            '[data-js-unhandled-browser-exception]_',
        );
        await expect(page.locator('[data-notification-open]')).toHaveCount(1);
        await expect(page.locator('#offCanvasSidebarActionCanvasNotifications')).toHaveCount(1);
        const accepted = page.locator('#divJsTestOutput1');
        const blocked = page.locator('#divJsTestOutput2');
        await expect(accepted).toHaveText('ready to test');
        const run = page.getByRole('button', { name: 'Run handlers' });
        const clear = page.getByRole('button', { name: 'Clear output' });
        await run.click();
        await expect(accepted).toHaveText(/^#btnJqueryTest works: Handler 1 /);
        await expect(blocked).toHaveText('ready to test');
        await clear.click();
        await expect(accepted).toBeEmpty();
        await expect(blocked).toBeEmpty();
        const button = page.getByRole('button', { name: 'Trigger browser exception' });
        await using previousError = await button.elementHandle();
        await using previousRun = await run.elementHandle();
        await using previousClear = await clear.elementHandle();
        await button.click();
        await expect.poll(() => errors).toBe(visitNumber);

        await followBoostedLink(page, site.getByRole('link', { name: 'Home', exact: true }));
        await page.getByRole('heading', { name: 'Examples', exact: true }).waitFor();
        // A retained detached node must no longer invoke its former handler.
        for (const previous of [previousError, previousRun, previousClear]) {
            await previous.evaluate((element) => (element as HTMLElement).click());
        }
        expect(errors).toBe(visitNumber);
        expect(unexpected).toBe(0);
    }
});
