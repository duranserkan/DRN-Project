import type { Page } from '@playwright/test';
import { test, expect, complete } from './hosted.ts';
import { openHome, openHtmx, openNotifications, notificationButton } from './fixturePage.ts';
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
    await expect(notificationButton(page)).toBeVisible();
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

test('an unknown browser path returns the application 404 page after MFA', async ({ page }) => {
    const response = await page.goto('./missing-browser-page');
    expect(response?.status()).toBe(404);
    expect(response?.request().redirectedFrom()).toBeNull();
    await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
});

test('an ordinary MFA user can reach HTMX but cannot open developer diagnostics', async ({ page }) => {
    await openHome(page);
    await page.getByRole('button', { name: 'Test pages' }).click();
    await expect(page.getByRole('link', { name: 'HTMX', exact: true })).toBeVisible();
    await expect(page.getByRole('link', { name: /Developer view/, includeHidden: true })).toHaveCount(0);
    const response = await page.goto('./Test/DeveloperView');
    expect(response?.status()).toBe(403);
    expect(await page.locator('#stackpage, #startuppage').count()).toBe(0);
});

async function post(page: Page, button: string, handler: string) {
    const [response] = await Promise.all([
        page.waitForResponse(`./Test/Htmx?handler=${handler}`),
        page.getByRole('button', { name: button, exact: true }).click(),
    ]);
    expect(response.request().method()).toBe('POST');
    expect(await response.request().headerValue('hx-request')).toBe('true');
    return response.status();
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
    expect(await post(page, 'Test POST with auto CSRF token', 'Auto')).toBe(200);
    await expect(result).toContainText('Success (Automatic Razor Pages Validation)');
    await expect(result).toContainText('Test message for Post method with Auto CSRF token');
    await expect(sibling).toBeEmpty();
    expect(await post(page, 'Test POST with disabled CSRF token', 'Auto')).toBe(400);
    await expect(sibling).toBeEmpty();
    await expect(result).toContainText('Request successful');
    await expect(notificationButton(page, 1)).toBeVisible();
    await result.getByRole('button', { name: 'Dismiss result' }).click();
    await expect(result).toHaveCount(0);
    await expect(authorized).toHaveText(/^#btnJqueryTest works: Handler 1 /);
    complete('htmx');
});

test('server failures and browser errors have distinct notification references', async ({ page }) => {
    await openHtmx(page);
    let reports = 0;
    page.on('request', (request) => {
        if (new URL(request.url()).pathname.endsWith('/Api/Diagnostics/ClientError/Report')) reports++;
    });
    expect(await post(page, 'Trigger server exception', 'UnhandledException')).toBe(500);
    await expect(page.locator('.toast')).toHaveCount(1);
    await expect(notificationButton(page, 1)).toBeVisible();
    expect(reports).toBe(0);
    await page.getByRole('button', { name: 'Trigger browser exception' }).click();
    await expect.poll(() => reports).toBe(1);
    const panel = await openNotifications(page, 2);
    await expect(panel.getByRole('list', { name: 'Notification history' }).getByRole('listitem')).toHaveCount(2);
    for (const summary of await panel.locator('summary').all()) await summary.press('Enter');
    await expect(panel.getByText(/^Request reference: .+/)).toHaveCount(1);
    await expect(panel.getByText(/^Client error reference: .+/)).toHaveCount(1);
    expect(reports).toBe(1);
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
        await followBoostedLink(page, site.getByRole('link', { name: 'HTMX', exact: true }));
        await expect(page.getByRole('heading', { name: 'HTMX Test Cases', level: 1 })).toBeFocused();
        await expect.poll(() => page.evaluate(() => window.behaviorRegistrations)).toBe(visitNumber);
        const snapshot = await page.evaluate(() => DRN.Onmount.listRegistrationKeys().splice(0));
        expect(snapshot).toContain('[data-js-unhandled-browser-exception]_');
        expect(await page.evaluate(() => DRN.Onmount.listRegistrationKeys())).toEqual(snapshot);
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
