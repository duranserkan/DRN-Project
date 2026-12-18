import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';

test('registration and recovery offer the right email links', async ({ page }) => {
    await page.goto('./User/Login');
    const main = page.getByRole('main');
    const email = main.getByRole('textbox', { name: 'Email address' });
    await expect(main.getByRole('heading', { name: 'Log in', level: 1 })).toBeVisible();
    await expect(email).toHaveAttribute('autocomplete', 'username');
    const label = main.locator('.form-floating > input[type="email"] + label');
    await expect(label).toHaveCSS('transform', 'none');
    await email.fill('reader@example.com');
    await email.blur();
    await expect(label).not.toHaveCSS('transform', 'none');
    await expect(main.getByLabel('Password', { exact: true })).toHaveAttribute('type', 'password');
    await expect(main.getByRole('checkbox', { name: 'Remember me' })).toBeVisible();
    const resend = main.getByRole('link', { name: 'Resend confirmation email' });
    await expect(resend).toHaveCSS('text-decoration-line', 'none');
    await expect(resend.locator('span')).toHaveCSS('text-decoration-line', 'underline');
    await expect(main.locator('a[href*="ResetPassword"]')).toHaveCount(0);

    await main.getByRole('link', { name: 'Create an account' }).click();
    await expect(page).toHaveURL('./User/Register');
    await expect(main.getByRole('heading', { name: 'Create an account', level: 1 })).toBeVisible();
    await expect(email).toHaveAttribute('autocomplete', 'email');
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

test('client validation marks and clears the email error after boosted navigation', async ({ page }) => {
    await page.goto('./User/Login');
    const main = page.getByRole('main');
    await main.getByRole('link', { name: 'Create an account' }).click();
    await expect(page).toHaveURL('./User/Register');
    const email = main.getByRole('textbox', { name: 'Email address' });
    await expect(email).toHaveAttribute('autocomplete', 'email');
    await expect(email).toHaveAttribute('aria-invalid', 'false');
    await email.fill('invalid');
    await email.blur();
    await expect(email).toHaveAccessibleDescription('Enter a valid email address.');
    await expect(email).toHaveAttribute('aria-invalid', 'true');

    await email.fill('reader@example.com');
    await expect(email).toHaveAccessibleDescription('');
    await expect(email).toHaveAttribute('aria-invalid', 'false');
});

test('an invalid password link offers a fresh link without asking for a code', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 480 });
    await page.goto('./User/ResetPassword?ticket=invalid');
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Request a new link' })).toBeVisible();
    await expect(main.locator('input')).toHaveCount(0);
    await expect(page.locator('script')).toHaveCount(0);
    await main.getByRole('link', { name: 'Request a new password link' }).click();
    await expect(page).toHaveURL('./User/ForgotPassword');
});

test('email confirmation keeps credentials out of the form action', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 480 });
    await page.goto('./User/ConfirmEmail?userId=preview&code=preview-code');
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Confirm your email address', level: 1 })).toBeVisible();
    await expect(main.getByRole('button', { name: 'Confirm email address' })).toBeVisible();
    await expect(main.locator('form')).toHaveAttribute('action', /\/User\/ConfirmEmail$/);
    await expect(main.locator('input[name="code"]')).toHaveAttribute('type', 'hidden');
    await expect(main).not.toContainText('preview-code');
    await expect(page.locator('script')).toHaveCount(0);
});

for (const route of ['Login', 'Register', 'ForgotPassword', 'ResendConfirmationEmail']) {
    test(`${route} stays accessible on a short phone screen`, async ({ page }) => {
        await page.setViewportSize({ width: 320, height: 480 });
        await page.goto(`./User/${route}`);
        const main = page.getByRole('main');
        const heading = main.getByRole('heading', { level: 1 });
        await expect(heading).toBeInViewport({ ratio: 1 });
        const email = main.getByRole('textbox', { name: 'Email address' });
        const emailName = ['ForgotPassword', 'ResendConfirmationEmail'].includes(route) ? 'Email' : 'Input.Email';
        await expect(email).toBeVisible();
        await expect(email).toHaveAttribute('name', emailName);
        await expect(email).toHaveAttribute('aria-describedby', 'email-error');
        await expect(email).toHaveAttribute('aria-invalid', 'false');
        await expect(main.locator('#email-error')).toHaveAttribute('data-valmsg-for', emailName);

        // The shell scrolls the container around main, while the document itself stays fixed.
        const horizontalOverflow = await main.evaluate((element) => {
            const viewport = element.parentElement!;
            return viewport.scrollWidth - viewport.clientWidth;
        });
        expect(horizontalOverflow).toBe(0);

        const submit = main.locator('button[type="submit"]');
        await submit.scrollIntoViewIfNeeded();
        await expect(submit).toBeInViewport({ ratio: 1 });
        const lastLink = main.getByRole('link').last();
        await lastLink.scrollIntoViewIfNeeded();
        await expect(lastLink).toBeInViewport({ ratio: 1 });
        await heading.scrollIntoViewIfNeeded();
        await expect(heading).toBeInViewport({ ratio: 1 });

        const scan = await new AxeBuilder({ page }).include('main').analyze();
        expect(scan.violations).toEqual([]);
    });
}
