import { expect, test } from '@playwright/test';

const layouts = [
    { path: './Faq', status: 200, skip: 'Skip to main content', target: 'heading' },
    { path: './User/Login', status: 200, skip: 'Skip to main content', target: 'heading' },
    { path: './User/ResetPassword?ticket=invalid', status: 200, skip: 'Skip to message', target: 'heading' },
    { path: './NotFound', status: 404, skip: 'Skip to message', target: 'main' },
];

for (const { path, status, skip, target } of layouts) {
    test(`${path} has a visible keyboard shortcut to the main content on a phone`, async ({ page }) => {
        await page.setViewportSize({ width: 320, height: 480 });
        const response = await page.goto(path);
        expect(response?.status()).toBe(status);
        const main = page.getByRole('main');
        const heading = main.getByRole('heading', { level: 1 });
        await expect(heading).toHaveCount(1);
        await page.keyboard.press('Tab');
        const link = page.getByRole('link', { name: skip, exact: true });
        await expect(link).toBeFocused();
        await expect(link).toHaveCSS('clip', 'auto');
        await expect(link).toBeInViewport({ ratio: 1 });
        await page.keyboard.press('Enter');
        await expect(target === 'main' ? main : heading).toBeFocused();
        await expect(heading).toBeInViewport();
        const overflow = await main.evaluate((element) => {
            const viewport = element.id === 'drn-main-content' ? element.parentElement! : document.documentElement;
            return viewport.scrollWidth - viewport.clientWidth;
        });
        expect(overflow).toBe(0);
    });
}

test('the mobile menu opens from the keyboard and leads to the login form', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 480 });
    await page.goto('./Faq');
    const brand = page.getByRole('banner').getByRole('link').first();
    await brand.locator('span').evaluate((label) => {
        label.textContent = 'An application name long enough to wrap on a narrow phone';
    });
    const toggle = page.getByRole('button', { name: 'Toggle navigation' });
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(brand).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(toggle).toBeFocused();
    await expect(toggle).toBeInViewport({ ratio: 1 });
    const brandBottom = await brand.evaluate((element) => element.getBoundingClientRect().bottom);
    expect(await toggle.evaluate((element) => element.getBoundingClientRect().top)).toBeLessThan(brandBottom);
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await page.keyboard.press('Enter');
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    const navigation = page.getByRole('navigation', { name: 'Site', exact: true });
    const login = navigation.getByRole('link', { name: 'Log in', exact: true });
    await expect(login).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Tab');
    await expect(login).toBeFocused();
    const response = page.waitForResponse('./User/Login');
    await page.keyboard.press('Enter');
    expect((await response).request().headers()['hx-boosted']).toBe('true');
    await expect(page.getByRole('heading', { level: 1, name: 'Log in' })).toBeFocused();
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await page.keyboard.press('Tab');
    await expect(page.getByRole('textbox', { name: 'Email address' })).toBeFocused();
});
