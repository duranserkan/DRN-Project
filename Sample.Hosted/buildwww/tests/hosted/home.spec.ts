import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';

test('footer links work on a phone before choosing cookie preferences', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 480 });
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
});

test('rejecting optional cookies persists the choice across a Razor page reload', async ({ page }) => {
    await page.goto('./');
    const footer = page.locator('[data-js-drn-footer]');
    const banner = footer.getByRole('alert');
    await banner.getByRole('button', { name: 'Reject' }).click();
    await expect(banner).toBeHidden();
    await expect(footer.getByRole('link', { name: /^Documentation/ })).toHaveAttribute(
        'href',
        'https://github.com/duranserkan/DRN-Project',
    );
    await expect(footer.getByRole('link', { name: /^License/ })).toHaveAttribute('href', /\/LICENSE$/);
    await page.reload();
    await expect(footer).toHaveAttribute('data-show-cookie-banner', 'false');
    await expect(banner).toBeHidden();
    await footer.getByRole('button', { name: 'Preferences', exact: true }).click();
    for (const name of ['Analytics cookies', 'Marketing cookies']) {
        const choice = footer.getByRole('checkbox', { name });
        await expect(choice).toBeVisible();
        await expect(choice).not.toBeChecked();
    }
});

test('the home page has one set of account links and a keyboard shortcut to the heading', async ({ page }) => {
    await page.goto('./');
    await expect(page.getByRole('link', { name: 'Log in', exact: true })).toHaveCount(1);
    await expect(page.getByRole('link', { name: /^(Register|Create an account)$/ })).toHaveCount(1);
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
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
