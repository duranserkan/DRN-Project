import type { Page } from '@playwright/test';
import {
    challenge,
    enroll,
    enterCredential,
    openEmailLink,
    savePassword,
    submitPassword,
    verifySignIn,
} from './accounts.ts';
import { account, proof } from './control.ts';
import { complete, expect, test } from './hosted.ts';
import { submit, visit } from './pageChecks.ts';

test.use({ suite: 'identity' });

test('signup cannot be credited without a tracked page', () => {
    expect(() => complete('signup')).toThrow('Required Razor response missing');
});

test('signup needs email confirmation and a fresh MFA login', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const main = page.getByRole('main');
    expect((await page.goto('./User/ConfirmationResult'))?.status()).toBe(404);
    expect((await page.goto('./User/ConfirmEmail'))?.status()).toBe(400);
    const preview = './User/ConfirmEmail?userId=00000000-0000-0000-0000-000000000000&code=invalid';
    await visit(page, preview, 'Confirm your email address');
    await submit(page, 'Confirm email address', 401);
    await main.getByRole('heading', { name: 'This link couldn’t confirm your email' }).waitFor();
    await main.getByRole('link', { name: 'Resend confirmation email' }).waitFor();
    expect(await main.locator('form').count()).toBe(0);

    await visit(page, preview + '&changedEmail=probe%40example.invalid', 'Confirm your new email address');
    await submit(page, 'Confirm email address', 401);
    await main.getByText(/Return to your account and request the email change again/).waitFor();
    const setupLinks = main.getByRole('link', { name: /Resend confirmation email|Request another password link/ });
    await expect(setupLinks).toHaveCount(0);
    expect(await main.locator('form').count()).toBe(0);

    const user = await account('identity', 'signup');
    await visit(page, './User/Register', 'Create an account');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), user.email, application.origin);
    await submit(page, 'Send confirmation email');
    await page.waitForURL('./User/Login');
    await main.getByText(/Check your inbox for account instructions/).waitFor();
    await enroll(page, application, user, 'identity');
    complete('signup');
});

async function requestMail(page: Page, origin: string, email: string, action: 'reset' | 'resend') {
    const reset = action === 'reset';
    const path = reset ? './User/ForgotPassword' : './User/ResendConfirmationEmail';
    await visit(page, path, reset ? 'Forgot password?' : 'Resend setup email');
    const main = page.getByRole('main');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), email, origin);
    await submit(page, reset ? 'Send reset link' : 'Resend setup email');
    await page.waitForURL(path);
    await main.getByRole('heading', { name: 'Check your inbox' }).waitFor();
    await main.getByRole('link', { name: reset ? 'Request another link' : 'trying again' }).waitFor();
    return main.locator('output').innerText();
}

test('resend delivers a pending confirmation without disclosing accounts', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const user = await account('identity', 'unconfirmed');
    const unknown = await account('identity', 'unknown');
    const receipt = await requestMail(page, application.origin, unknown.email, 'resend');
    expect(receipt.startsWith('If this address belongs to an account')).toBe(true);
    expect((await requestMail(page, application.origin, user.email, 'resend')) === receipt).toBe(true);
    const link = await proof('confirm', 'identity', 'unconfirmed');
    await openEmailLink(page, application, './User/ConfirmEmail', link);
    await page.getByRole('button', { name: 'Confirm email address' }).waitFor();
    complete('resend');
});

test('a reset link accepts a corrected password once and preserves MFA', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const { origin } = application;
    const user = await account('identity', 'recovery');
    const unknown = await account('identity', 'unknown');
    const receipt = await requestMail(page, origin, unknown.email, 'reset');
    expect(receipt.startsWith('If your account has a confirmed email address')).toBe(true);
    expect((await requestMail(page, origin, user.email, 'reset')) === receipt).toBe(true);

    const link = await proof('reset', 'identity', 'recovery');
    await openEmailLink(page, application, './User/ResetPassword', link);
    const password = user.password + '!';
    await savePassword(page, origin, password, password + '!');
    await savePassword(page, origin, password);
    await openEmailLink(page, application, './User/ResetPassword', link);
    await page.getByRole('heading', { name: 'Request a new link' }).waitFor();
    expect(await page.getByRole('main').locator('form').count()).toBe(0);

    await visit(page, './User/Login', 'Log in');
    await submitPassword(page, origin, user, 200);
    await page.getByRole('main').getByText('Invalid login attempt.', { exact: true }).waitFor();
    await challenge(page, origin, { ...user, password });
    await verifySignIn(page, origin, await proof('totp', 'identity', 'recovery'));
    complete('password-recovery');
});
