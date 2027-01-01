import AxeBuilder from '@axe-core/playwright';
import { expect, test } from './hosted.ts';
import { expectNoHorizontalOverflow, followBoostedLink, phoneViewport } from './pageChecks.ts';

test('boosted registration validates email and keeps recovery links reachable', async ({ page }) => {
    await page.goto('./User/Login');
    const main = page.getByRole('main');
    const email = main.getByRole('textbox', { name: 'Email address' });
    const label = main.locator('.form-floating > input[type="email"] + label');
    await expect(label).toHaveCSS('transform', 'none');
    await email.fill('reader@example.com');
    await email.blur();
    await expect(label).not.toHaveCSS('transform', 'none');
    const resend = main.getByRole('link', { name: 'Resend confirmation email' });
    await expect(resend).toHaveCSS('text-decoration-line', 'none');
    await expect(resend.locator('span')).toHaveCSS('text-decoration-line', 'underline');

    await followBoostedLink(page, main.getByRole('link', { name: 'Create an account' }), './User/Register');
    await expect(main.getByRole('heading', { name: 'Create an account', level: 1 })).toBeFocused();
    await email.fill('invalid');
    await email.blur();
    await expect(email).toHaveAccessibleDescription('Enter a valid email address.');
    await expect(email).toHaveAttribute('aria-invalid', 'true');
    await email.fill('reader@example.com');
    await expect(email).toHaveAccessibleDescription('');
    await expect(email).toHaveAttribute('aria-invalid', 'false');

    await main.getByRole('link', { name: 'Resend setup email' }).click();
    await expect(page).toHaveURL('./User/ResendConfirmationEmail');
    await expect(main.getByRole('button', { name: 'Resend setup email' })).toBeVisible();
    await main.getByRole('link', { name: 'Request a reset link' }).click();
    await expect(page).toHaveURL('./User/ForgotPassword');
    await main.getByRole('link', { name: 'Back to login' }).click();
    await expect(page).toHaveURL('./User/Login');

    await main.getByRole('link', { name: 'Forgot password?' }).click();
    await expect(page).toHaveURL('./User/ForgotPassword');
    await expect(email).toBeVisible();
    await expect(main.getByRole('button', { name: 'Send reset link' })).toBeVisible();
    await resend.click();
    await expect(page).toHaveURL('./User/ResendConfirmationEmail');
});

test('requesting a fresh password link sends no referrer', async ({ page }) => {
    await page.setViewportSize(phoneViewport);
    await page.goto('./User/ResetPassword?ticket=invalid');
    const main = page.getByRole('main');
    const [request] = await Promise.all([
        page.waitForRequest('./User/ForgotPassword'),
        main.getByRole('link', { name: 'Request a new password link' }).click(),
    ]);
    expect(await request.allHeaders()).not.toHaveProperty('referer');
    await expect(page).toHaveURL('./User/ForgotPassword');
});

for (const { route, action } of [
    { route: 'Login', action: 'Log in' },
    { route: 'Register', action: 'Send confirmation email' },
    { route: 'ForgotPassword', action: 'Send reset link' },
    { route: 'ResendConfirmationEmail', action: 'Resend setup email' },
]) {
    test(`${route} stays accessible on a short phone screen`, async ({ page }) => {
        await page.setViewportSize(phoneViewport);
        const path = `./User/${route}`;
        await page.goto(path);
        await expect(page).toHaveURL(path);
        const main = page.getByRole('main');
        const heading = main.getByRole('heading', { level: 1 });
        await expect(heading).toBeInViewport({ ratio: 1 });
        await expect(main.getByRole('textbox', { name: 'Email address' })).toBeVisible();

        await expectNoHorizontalOverflow(main);
        const submit = main.getByRole('button', { name: action, exact: true });
        const lastLink = main.getByRole('link').last();
        for (const target of [submit, lastLink, heading]) {
            await target.evaluate((element) => element.scrollIntoView({ block: 'center', behavior: 'instant' }));
            await expect(target).toBeInViewport({ ratio: 1 });
        }

        const scan = await new AxeBuilder({ page }).include('main').analyze();
        expect(scan.violations).toEqual([]);
    });
}
