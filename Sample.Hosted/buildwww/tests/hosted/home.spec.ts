import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';
import { phoneViewport, skipToContent } from './pageChecks.ts';

test('footer links work on a phone before choosing cookie preferences', async ({ page }) => {
    await page.setViewportSize(phoneViewport);
    await page.goto('./');
    const footer = page.getByRole('contentinfo');
    const resources = footer.getByRole('navigation', { name: 'Project resources' });
    await expect(footer.getByRole('alert')).toBeVisible();
    for (const name of ['Privacy', 'Terms', 'Security', 'Contact', 'FAQ']) {
        const link = resources.getByRole('link', { name, exact: true });
        await expect(link).toBeInViewport({ ratio: 1 });
        await link.click();
        const title = name === 'FAQ' ? 'Frequently asked questions' : name;
        const heading = page.getByRole('heading', { level: 1, name: title, exact: true });
        await expect(heading).toBeVisible();
        await expect(heading).toBeFocused();
        await expect(link).toHaveAttribute('aria-current', 'page');
    }
    await expect(footer.getByRole('alert')).toBeVisible();
    await expect(footer.getByRole('link', { name: /^Documentation/ })).toHaveAttribute(
        'href',
        'https://github.com/duranserkan/DRN-Project',
    );
    await expect(footer.getByRole('link', { name: /^License/ })).toHaveAttribute('href', /\/LICENSE$/);
});

for (const { action, checked, json } of [
    { action: 'Accept', checked: true, json: '{"AnalyticsConsent":true,"MarketingConsent":true}' },
    { action: 'Reject', checked: false, json: '{"AnalyticsConsent":false,"MarketingConsent":false}' },
]) {
    test(`${action} writes the expected consent cookie and restores both choices after reload`, async ({ page }) => {
        await page.goto('./');
        const footer = page.getByRole('contentinfo');
        const banner = footer.getByRole('alert');
        const cookieName = await footer.getAttribute('data-preferences-cookie-name');
        await banner.getByRole('button', { name: action, exact: true }).click();
        await expect(banner).toBeHidden();
        const consent = (await page.context().cookies()).find((cookie) => cookie.name === cookieName);
        expect(consent?.value).toBe(Buffer.from(json).toString('base64url'));

        await page.reload();
        await expect(footer).toHaveAttribute('data-show-cookie-banner', 'false');
        await expect(banner).toBeHidden();
        await footer.getByRole('button', { name: 'Preferences', exact: true }).click();
        for (const name of ['Analytics cookies', 'Marketing cookies']) {
            const choice = footer.getByRole('checkbox', { name });
            await expect(choice).toBeVisible();
            await expect(choice).toHaveJSProperty('defaultChecked', checked);
            await expect(choice).toBeChecked({ checked });
        }
    });
}

test('invalid consent starts unchecked and a partial choice survives boosted navigation', async ({ page }) => {
    await page.goto('./');
    const footer = page.getByRole('contentinfo');
    const name = await footer.getAttribute('data-preferences-cookie-name');
    if (!name) throw new Error('Missing consent cookie name');
    const invalid = '{"AnalyticsConsent":"false","MarketingConsent":"false"}';
    await page
        .context()
        .addCookies([{ name, value: Buffer.from(invalid).toString('base64url'), url: new URL('/', page.url()).href }]);
    await page.reload();
    await expect(footer.getByRole('alert')).toBeVisible();
    const preferences = footer.getByRole('button', { name: 'Preferences', exact: true });
    const analytics = footer.getByRole('checkbox', { name: 'Analytics cookies' });
    const marketing = footer.getByRole('checkbox', { name: 'Marketing cookies' });
    await preferences.click();
    await expect(analytics).not.toBeChecked();
    await expect(marketing).not.toBeChecked();
    await analytics.check();
    await footer.getByRole('button', { name: 'Save preferences' }).click();
    await expect(footer.getByRole('alert')).toBeHidden();

    const response = page.waitForResponse('./Privacy');
    await footer.getByRole('link', { name: 'Privacy', exact: true }).click();
    expect((await response).request().headers()['hx-boosted']).toBe('true');
    await expect(page.getByRole('heading', { level: 1, name: 'Privacy' })).toBeVisible();
    await expect(footer).toHaveAttribute('data-show-cookie-banner', 'false');
    await preferences.click();
    await expect(analytics).toHaveJSProperty('defaultChecked', true);
    await expect(analytics).toBeChecked();
    await expect(marketing).not.toBeChecked();
});

test('the home page has one set of account links and a keyboard shortcut to the heading', async ({ page }) => {
    await page.goto('./');
    await expect(page.getByRole('link', { name: 'Log in', exact: true })).toHaveCount(1);
    await expect(page.getByRole('link', { name: /^(Register|Create an account)$/ })).toHaveCount(1);
    await skipToContent(page, 'Skip to main content', page.getByRole('heading', { level: 1 }));
});

test('anonymous Razor home page has no detected accessibility violations after React mounts', async ({ page }) => {
    const response = await page.goto('./');
    expect(response?.ok()).toBe(true);
    await expect(page.getByRole('heading', { name: 'Welcome to DRN Framework', level: 1 })).toBeVisible();
    const island = page.locator('[data-js-hello-react-island]');
    await expect(island.getByRole('heading', { name: 'Build Better, Ship Faster' })).toBeVisible();

    const scan = await new AxeBuilder({ page }).analyze();
    expect(scan.violations).toEqual([]);
});
