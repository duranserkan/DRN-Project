import { test, expect, complete } from './hosted.ts';
import { compilation } from './control.ts';
import { visit } from './pageChecks.ts';
import { owners } from './pages.ts';

test('exception templates reject direct requests before authorization', async ({ page }) => {
    const response = await page.goto('./');
    expect(response?.status()).toBe(200);
    const templates = owners.filter((item) => item.host === 'Sample' && item.exclusion);
    expect(new Set(templates.map((owner) => owner.page)).size).toBe(2);
    for (const owner of templates) {
        const blocked = await page.evaluate(
            async (path) => {
                try {
                    await fetch(path, { redirect: 'manual' });
                    return false;
                } catch (error) {
                    return error instanceof TypeError;
                }
            },
            './' + owner.area + owner.page,
        );
        expect(blocked).toBe(true);
    }
    expect((await page.reload())?.status()).toBe(200);
    complete('diagnostic-denial');
});

test('Enter and Space toggle one frame once and preserve the other frame', async ({ page }) => {
    // Source frames need initialized diagnostics. Serve the transient Razor result only inside this page.
    const path = './compilation-fixture';
    const body = await compilation();
    await page.route(path, (route) => route.fulfill({ contentType: 'text/html', body }));
    await visit(page, path, 'Compilation Exception');
    await page.waitForURL(path);
    const frames = page.locator('#stackpage .frame');
    await expect(frames).toHaveCount(2);
    const toggle = frames.nth(1).getByRole('button', { name: 'Toggle source code context' });
    const first = frames.first().locator('.collapsible').first();
    const second = frames.nth(1).locator('.collapsible').first();
    await expect(second).toBeAttached();
    await expect(second).toBeHidden();
    await toggle.press('Enter');
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await expect(toggle).toHaveText('-');
    await expect(toggle).toBeFocused();
    await expect(second).toBeVisible();
    await expect(first).toBeAttached();
    await expect(first).toBeHidden();
    await page.keyboard.press('Space');
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await expect(toggle).toHaveText('+');
    await expect(toggle).toBeFocused();
    await expect(second).toBeHidden();
    await expect(first).toBeHidden();
    complete('compilation');
});

test.describe('authorized development preview', () => {
    test.use({ session: 'developer' });

    test('keyboard activation switches panels and toggles raw exception details', async ({ page }) => {
        const path = './Test/DeveloperView';
        const showDetails = page.getByText('Show exception details', { exact: true });
        const details = page.locator('#stackpage details pre');
        async function checkNativeDisclosure() {
            await showDetails.waitFor();
            await details.waitFor({ state: 'attached' });
            expect(await details.isVisible()).toBe(false);
            await showDetails.press('Enter');
            expect(await details.isVisible()).toBe(true);
            await expect(showDetails).toBeFocused();
            await page.keyboard.press('Space');
            expect(await details.isVisible()).toBe(false);
            await expect(showDetails).toBeFocused();
        }

        let withheld = false;
        await page.route(
            '**/_content/DRN.Framework.Hosting/js/error-page.js',
            (route) => {
                withheld = true;
                return route.abort();
            },
            { times: 1 },
        );
        await visit(page, path, 'Unhandled Exception');
        await page.waitForURL(path);
        expect(withheld).toBe(true);
        await checkNativeDisclosure();

        const response = await visit(page, path, 'Unhandled Exception');
        await page.waitForURL(path);
        expect(await response.headerValue('cache-control')).toContain('no-store');
        const stack = page.getByRole('button', { name: 'Stack Frames' });
        const logs = page.getByRole('button', { name: 'Logs', exact: true });
        const logPanel = page.locator('#logpage');
        expect(await showDetails.isVisible()).toBe(true);
        expect(await details.isVisible()).toBe(false);
        expect(await logPanel.isVisible()).toBe(false);

        await logs.press('Enter');
        await expect(logs).toHaveAttribute('aria-pressed', 'true');
        await expect(stack).toHaveAttribute('aria-pressed', 'false');
        expect(await logPanel.isVisible()).toBe(true);
        expect(await page.locator('#stackpage').isVisible()).toBe(false);

        await stack.press('Space');
        await expect(stack).toHaveAttribute('aria-pressed', 'true');
        await expect(logs).toHaveAttribute('aria-pressed', 'false');
        expect(await logPanel.isVisible()).toBe(false);
        await checkNativeDisclosure();
        const startup = page.getByRole('button', { name: 'Startup', exact: true });
        await startup.press('Enter');
        await expect(startup).toHaveAttribute('aria-pressed', 'true');
        const report = page.getByRole('region', { name: 'Startup', exact: true });
        await report.getByRole('heading', { name: /\(Development\)$/ }).waitFor();
        await report.getByText(/^Route selectors \(/).waitFor();
        complete('developer');
    });
});
