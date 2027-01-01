import { expect, test } from './hosted.ts';

// Deliberate failures in a separate run with no accounts. The launcher checks the
// transport, failures and retained output before allowing any credential entry.
const marker = process.env.DRN_BROWSER_CANARY ?? '';
if (!marker || process.env.DRN_PRIVACY_PROBE !== '1') throw new Error('Expected a privacy probe');

function armed(name: string) {
    test.info().annotations.push({ type: 'probe', description: name });
}

test('failed navigation', async ({ page, baseURL }) => {
    const response = await page.goto('./');
    expect(response?.status()).toBe(200);
    expect(response?.request().redirectedFrom()).toBeNull();
    expect(page.url() === baseURL).toBe(true);
    await expect(page.getByRole('heading', { name: 'Welcome to DRN Framework' })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Build Better, Ship Faster' })).toBeVisible();
    await page.route('**/probe?*', (route) => route.abort());
    armed('navigation');
    await page.goto('./probe?ticket=' + encodeURIComponent(marker));
});

test('failed matcher', async ({ page }) => {
    await page.goto('./');
    const heading = page.getByRole('heading', { level: 1 });
    await heading.evaluate((element, text) => (element.textContent = text), marker);
    armed('matcher');
    await expect(heading).toHaveText('deliberately absent', { timeout: 500 });
});

test.describe('failed cleanup', () => {
    test.afterEach(() => {
        armed('teardown');
        throw new Error(marker);
    });
    test('closing a page with sensitive content', async ({ page }) => {
        await page.goto('./');
        await page.getByRole('heading', { level: 1 }).evaluate((element, text) => (element.textContent = text), marker);
    });
});
