import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { expect, test } from './hosted.ts';
import { expectNoHorizontalOverflow, followBoostedLink, phoneViewport } from './pageChecks.ts';

async function followRegistrationLink(page: Page) {
    const main = page.getByRole('main');
    await followBoostedLink(page, main.getByRole('link', { name: 'Create an account' }), './User/Register');
    await expect(page).toHaveURL('./User/Register');
    const heading = main.getByRole('heading', { name: 'Create an account', level: 1 });
    await expect(heading).toBeVisible();
    await expect(heading).toBeFocused();
    const email = main.getByRole('textbox', { name: 'Email address' });
    await expect(email).toHaveAttribute('autocomplete', 'email');
    return email;
}

async function openEmailLink(page: Page, path: string) {
    await page.setViewportSize(phoneViewport);
    const response = await page.goto(path);
    expect(response?.status()).toBe(200);
    await expect(page.locator('script')).toHaveCount(0);
    await expect(page.locator('meta[name="referrer"]')).toHaveAttribute('content', 'no-referrer');
    return page.getByRole('main');
}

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

    await followRegistrationLink(page);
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
    const email = await followRegistrationLink(page);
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
    const main = await openEmailLink(page, './User/ResetPassword?ticket=invalid');
    await expect(main.getByRole('heading', { name: 'Request a new link' })).toBeVisible();
    await expect(main.locator('input')).toHaveCount(0);
    const [request] = await Promise.all([
        page.waitForRequest('./User/ForgotPassword'),
        main.getByRole('link', { name: 'Request a new password link' }).click(),
    ]);
    expect(await request.allHeaders()).not.toHaveProperty('referer');
    await expect(page).toHaveURL('./User/ForgotPassword');
});

for (const { title, changedEmail } of [
    { title: 'Confirm your email address', changedEmail: '' },
    { title: 'Confirm your new email address', changedEmail: 'reader@example.com' },
]) {
    test(`${title} keeps credentials in hidden POST fields`, async ({ page, baseURL }) => {
        const fields = new URLSearchParams({ userId: 'preview-user', code: 'preview-code' });
        if (changedEmail) fields.set('changedEmail', changedEmail);
        const main = await openEmailLink(page, `./User/ConfirmEmail?${fields}`);
        await expect(main.getByRole('heading', { name: title, level: 1, exact: true })).toBeVisible();
        const form = main.locator('form');
        await expect(form.getByRole('button', { name: 'Confirm email address' })).toBeVisible();
        await expect(form).toHaveJSProperty('method', 'post');
        await expect(form).toHaveJSProperty('action', new URL('./User/ConfirmEmail', baseURL).href);
        for (const [name, value] of fields) {
            const field = form.locator(`input[name="${name}"]`);
            await expect(field).toHaveAttribute('type', 'hidden');
            await expect(field).toHaveValue(value);
            await expect(main).not.toContainText(value);
        }
        if (!changedEmail) await expect(form.locator('input[name="changedEmail"]')).toHaveCount(0);
    });
}

for (const { route, emailName, action } of [
    { route: 'Login', emailName: 'Input.Email', action: 'Log in' },
    { route: 'Register', emailName: 'Input.Email', action: 'Send confirmation email' },
    { route: 'ForgotPassword', emailName: 'Email', action: 'Send reset link' },
    { route: 'ResendConfirmationEmail', emailName: 'Email', action: 'Resend setup email' },
]) {
    test(`${route} stays accessible on a short phone screen`, async ({ page }) => {
        await page.setViewportSize(phoneViewport);
        const path = `./User/${route}`;
        await page.goto(path);
        await expect(page).toHaveURL(path);
        const main = page.getByRole('main');
        const heading = main.getByRole('heading', { level: 1 });
        await expect(heading).toBeInViewport({ ratio: 1 });
        const email = main.getByRole('textbox', { name: 'Email address' });
        await expect(email).toBeVisible();
        await expect(email).toHaveAttribute('name', emailName);
        await expect(email).toHaveAttribute('aria-describedby', 'email-error');
        await expect(email).toHaveAttribute('aria-invalid', 'false');
        await expect(main.locator('#email-error')).toHaveAttribute('data-valmsg-for', emailName);

        await expectNoHorizontalOverflow(main);
        const submit = main.getByRole('button', { name: action, exact: true });
        await expect(submit).toHaveAttribute('type', 'submit');
        const lastLink = main.getByRole('link').last();
        for (const target of [submit, lastLink, heading]) {
            await target.evaluate((element) => element.scrollIntoView({ block: 'center', behavior: 'instant' }));
            await expect(target).toBeInViewport({ ratio: 1 });
        }

        const scan = await new AxeBuilder({ page }).include('main').analyze();
        expect(scan.violations).toEqual([]);
    });
}
