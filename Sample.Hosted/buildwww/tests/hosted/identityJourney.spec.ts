import type { Page } from '@playwright/test';
import { challenge, enroll, enterCredential, openEmailLink, savePassword, verifySignIn } from './accounts.ts';
import { account, proof } from './control.ts';
import { complete, test } from './hosted.ts';
import { submit, visit } from './pageChecks.ts';

test.use({ suite: 'identity' });

test('signup needs email confirmation and a fresh MFA login', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const main = page.getByRole('main');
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
}

test('resend opens the pending confirmation form', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const user = await account('identity', 'unconfirmed');
    await requestMail(page, application.origin, user.email, 'resend');
    const link = await proof('confirm', 'identity', 'unconfirmed');
    await openEmailLink(page, application, './User/ConfirmEmail', link);
    await page.getByRole('button', { name: 'Confirm email address' }).waitFor();
    complete('resend');
});

test('a corrected password leads to a fresh MFA login', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const { origin } = application;
    const user = await account('identity', 'recovery');
    await requestMail(page, origin, user.email, 'reset');

    const link = await proof('reset', 'identity', 'recovery');
    await openEmailLink(page, application, './User/ResetPassword', link);
    const password = user.password + '!';
    await savePassword(page, origin, password, password + '!');
    await savePassword(page, origin, password);
    await challenge(page, origin, { ...user, password });
    await verifySignIn(page, origin, await proof('totp', 'identity', 'recovery'));
    complete('password-recovery');
});
