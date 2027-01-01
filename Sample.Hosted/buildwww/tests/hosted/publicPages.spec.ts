import { complete, expect, test } from './hosted.ts';
import { expectNoHorizontalOverflow, phoneViewport, skipToContent } from './pageChecks.ts';
import { publicPages } from './pages.ts';

for (const { page: identity, pattern, status, heading, scenario } of publicPages) {
    test(`${identity} renders its own page with HTTP ${status}`, async ({ page, baseURL }) => {
        const path = './' + pattern;
        if (status >= 400) await page.setViewportSize(phoneViewport);
        const response = await page.goto(path);
        expect(response?.status()).toBe(status);
        expect(response?.request().redirectedFrom()).toBeNull();
        expect(page.url() === new URL(path, baseURL).href).toBe(true);
        const main = page.getByRole('main');
        await expect(main.getByRole('heading', { level: 1, name: heading, exact: true })).toBeVisible();

        if (status >= 400) {
            expect(await response?.headerValue('cache-control')).toContain('no-store');
            await expect(main.getByLabel('Request reference')).not.toBeEmpty();
            await expect(main.getByRole('link', { name: 'Return home' })).toHaveAttribute(
                'href',
                new URL('./', baseURL).pathname,
            );
            await skipToContent(page, 'Skip to message', main);
            await expectNoHorizontalOverflow(main);
            if (status === 429) await expect(main.getByText('Wait one minute')).toBeVisible();
            if (status === 500) await expect(page.getByText('Stack Frames', { exact: true })).toHaveCount(0);
        }
        if (identity === '/User/Lockout') {
            await expect(page.locator('script')).toHaveCount(0);
            await expect(main.getByText(/the account stays locked for/)).toBeVisible();
            await expect(main.getByRole('link', { name: 'Back to login' })).toBeVisible();
        }
        complete(scenario);
    });
}

test('the FAQ keyboard disclosure leads to the reset form', async ({ page }) => {
    await page.goto('./Faq');
    const disclosure = page.getByText('How do I reset my password?', { exact: true });
    await disclosure.focus();
    await page.keyboard.press('Enter');
    const link = page.getByRole('link', { name: 'Request a reset link', exact: true });
    await expect(link).toBeVisible();
    await page.keyboard.press('Tab');
    await expect(link).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { level: 1, name: 'Forgot password?' })).toBeFocused();
});

test('article links lead to the correct support and private reporting actions', async ({ page }) => {
    await page.goto('./Terms');
    for (const [link, heading] of [
        ['account information, cookie choices and notification history', 'Privacy'],
        ['contact the site administrator', 'Contact'],
        ['report it privately to the project maintainer', 'Security'],
        ['request a reset link', 'Forgot password?'],
    ] as const) {
        const main = page.getByRole('main');
        await main.getByRole('link', { name: link, exact: true }).click();
        await expect(main.getByRole('heading', { level: 1, name: heading, exact: true })).toBeFocused();
    }
});
