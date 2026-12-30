import AxeBuilder from '@axe-core/playwright';
import type { Page, Route } from '@playwright/test';
import { expect, test } from './hosted.ts';
import { followBoostedLink, phoneViewport, skipToContent } from './pageChecks.ts';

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
        expect(consent?.sameSite).toBe('Lax');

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

async function followExternalLink(page: Page, home: string) {
    const external = 'https://outside.invalid/';
    await page.route(external, (route) =>
        route.fulfill({ contentType: 'text/html', body: `<a href="${home}">Return to Sample</a>` }),
    );
    await page.goto(external);
    await page.unroute(external);
    const refreshes: string[] = [];
    page.on('request', (request) => {
        if (new URL(request.url()).searchParams.get('handler') === 'Footer') refreshes.push(request.url());
    });
    const [entry] = await Promise.all([
        page.waitForRequest((request) => request.isNavigationRequest() && request.url() === home),
        page.getByRole('link', { name: 'Return to Sample' }).click(),
    ]);
    expect(await entry.headerValue('sec-fetch-site')).toBe('cross-site');
    return { entry, refreshes };
}

test('a first-time cross-site visitor can choose preferences without a footer request', async ({ page, baseURL }) => {
    const { refreshes } = await followExternalLink(page, new URL('./', baseURL).href);
    const footer = page.getByRole('contentinfo');
    const banner = footer.getByRole('alert');
    await expect(banner).toBeVisible();
    await banner.getByRole('button', { name: 'Reject', exact: true }).click();
    await expect(banner).toBeHidden();
    expect(refreshes).toHaveLength(0);
});

test('a cross-site link sends Lax consent on entry without a footer request', async ({ page }) => {
    await page.goto('./');
    const home = page.url();
    const footer = page.getByRole('contentinfo');
    const name = await footer.getAttribute('data-preferences-cookie-name');
    if (!name) throw new Error('Missing consent cookie name');
    await footer.getByRole('button', { name: 'Accept', exact: true }).click();
    const consent = (await page.context().cookies(home)).find((cookie) => cookie.name === name);
    expect(consent?.sameSite).toBe('Lax');

    const { entry, refreshes } = await followExternalLink(page, home);
    expect(entry.method()).toBe('GET');
    expect((await entry.headerValue('cookie'))?.split('; ')).toContain(`${name}=${consent?.value}`);

    await expect(footer).toHaveAttribute('data-show-cookie-banner', 'false');
    expect(refreshes).toHaveLength(0);
    await expect(footer.getByRole('alert')).toBeHidden();
    await footer.getByRole('button', { name: 'Preferences', exact: true }).click();
    for (const category of ['Analytics cookies', 'Marketing cookies']) {
        await expect(footer.getByRole('checkbox', { name: category })).toBeChecked();
    }
});

test('saving after a delayed Privacy swap preserves consent accepted during navigation', async ({ page }) => {
    await page.goto('./');
    const footer = page.getByRole('contentinfo');
    const name = await footer.getAttribute('data-preferences-cookie-name');
    if (!name) throw new Error('Missing consent cookie name');
    const privacy = Promise.withResolvers<Route>();
    await page.route('./Privacy', (route) => privacy.resolve(route));
    await footer.getByRole('link', { name: 'Privacy', exact: true }).click();
    const route = await privacy.promise;
    expect(route.request().headers()['hx-boosted']).toBe('true');
    const response = await route.fetch();
    await footer.getByRole('button', { name: 'Accept', exact: true }).click();
    await route.fulfill({ response });

    await expect(page.getByRole('heading', { level: 1, name: 'Privacy' })).toBeVisible();
    await expect(footer).toHaveAttribute('data-show-cookie-banner', 'true');
    await footer.getByRole('button', { name: 'Preferences', exact: true }).click();
    for (const category of ['Analytics cookies', 'Marketing cookies']) {
        const input = footer.getByRole('checkbox', { name: category });
        await expect(input).toHaveJSProperty('defaultChecked', false);
        await expect(input).toBeChecked();
    }
    await expect(footer.getByRole('alert')).toBeHidden();
    await footer.getByRole('button', { name: 'Save preferences' }).click();
    const saved = (await page.context().cookies(page.url())).find((cookie) => cookie.name === name);
    expect(saved?.value).toBe(Buffer.from('{"AnalyticsConsent":true,"MarketingConsent":true}').toString('base64url'));
});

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
    await using oldPreferences = await preferences.elementHandle();
    expect(await oldPreferences.evaluate((node) => !!bootstrap.Dropdown.getInstance(node))).toBe(true);
    await analytics.check();
    await footer.getByRole('button', { name: 'Save preferences' }).click();
    await expect(footer.getByRole('alert')).toBeHidden();
    const saved = (await page.context().cookies(page.url())).find((cookie) => cookie.name === name);
    expect(saved?.sameSite).toBe('Lax');

    await followBoostedLink(page, footer.getByRole('link', { name: 'Privacy', exact: true }), './Privacy');
    await expect(page.getByRole('heading', { level: 1, name: 'Privacy' })).toBeVisible();
    expect(await oldPreferences.evaluate((node) => bootstrap.Dropdown.getInstance(node) === null)).toBe(true);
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
