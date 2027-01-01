import { expect, test } from './hosted.ts';
import { expectNoHorizontalOverflow, phoneViewport, skipToContent } from './pageChecks.ts';

test.use({ viewport: phoneViewport });

const layouts = [
    { path: './Faq', skip: 'Skip to main content', target: 'heading' },
    { path: './User/Login', skip: 'Skip to main content', target: 'heading' },
    { path: './User/ResetPassword?ticket=invalid', skip: 'Skip to message', target: 'heading' },
    { path: './BadRequest', skip: 'Skip to message', target: 'main' },
    { path: './AccessDenied', skip: 'Skip to message', target: 'main' },
    { path: './NotFound', skip: 'Skip to message', target: 'main' },
    { path: './TooManyRequests', skip: 'Skip to message', target: 'main' },
    { path: './SomethingWentWrong', skip: 'Skip to message', target: 'main' },
];

for (const { path, skip, target } of layouts) {
    test(`${path.split('?')[0]} has a visible keyboard shortcut to the main content on a phone`, async ({ page }) => {
        await page.goto(path);
        const main = page.getByRole('main');
        const heading = main.getByRole('heading', { level: 1 });
        await expect(heading).toHaveCount(1);
        await skipToContent(page, skip, target === 'main' ? main : heading);
        await expect(heading).toBeInViewport();
        await expectNoHorizontalOverflow(main);
    });
}

test('article links move focus through support pages to the password reset form', async ({ page }) => {
    await page.goto('./Terms');
    const main = page.getByRole('main');
    for (const { link, heading } of [
        { link: 'account information, cookie choices and notification history', heading: 'Privacy' },
        { link: 'contact the site administrator', heading: 'Contact' },
        { link: 'report it privately to the project maintainer', heading: 'Security' },
        { link: 'request a reset link', heading: 'Forgot password?' },
    ]) {
        await main.getByRole('link', { name: link, exact: true }).press('Enter');
        await expect(main.getByRole('heading', { level: 1, name: heading, exact: true })).toBeFocused();
    }
});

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

test('the mobile menu opens from the keyboard and leads to the login form', async ({ page }) => {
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
    await using oldMenu = await navigation.elementHandle();
    expect(await oldMenu.evaluate((node) => !!bootstrap.Collapse.getInstance(node))).toBe(true);
    await page.keyboard.press('Tab');
    await expect(login).toBeFocused();
    const [response] = await Promise.all([page.waitForResponse('./User/Login'), page.keyboard.press('Enter')]);
    expect(response.request().headers()['hx-boosted']).toBe('true');
    await expect(page).toHaveURL('./User/Login');
    await expect(page.getByRole('heading', { level: 1, name: 'Log in' })).toBeFocused();
    await expect.poll(() => oldMenu.evaluate((node) => bootstrap.Collapse.getInstance(node) === null)).toBe(true);
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await page.keyboard.press('Tab');
    await expect(page.getByRole('textbox', { name: 'Email address' })).toBeFocused();
});
