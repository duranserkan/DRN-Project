import { expect, type Locator, type Page } from '@playwright/test';
import { type Account, proof } from './control.ts';
import { submit, visit } from './pageChecks.ts';

export async function enterCredential(field: Locator, value: string, origin: string) {
    await field.waitFor({ state: 'visible' });
    if (new URL(field.page().url()).origin !== origin) throw new Error('Unexpected sign-in origin');

    // fill() and keyboard actions include their arguments in Playwright's call log or step titles.
    await field.evaluate(
        (input, secret) => {
            if (
                !(input instanceof HTMLInputElement) ||
                input.disabled ||
                input.readOnly ||
                !window.isSecureContext ||
                location.origin !== secret.origin ||
                input.form?.method !== 'post' ||
                new URL(input.form.action).origin !== secret.origin
            )
                throw new Error('Expected an editable credential field in a secure, same-origin POST form');
            input.value = secret.value;
            input.dispatchEvent(new Event('input', { bubbles: true }));
            input.dispatchEvent(new Event('change', { bubbles: true }));
        },
        { value, origin },
    );
}

export async function submitPassword(page: Page, origin: string, user: Account, status = 303) {
    const main = page.getByRole('main');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), user.email, origin);
    await enterCredential(main.getByLabel('Password', { exact: true }), user.password, origin);
    await submit(page, 'Log in', status);
}

export async function challenge(page: Page, origin: string, user: Account) {
    await visit(page, './User/Login', 'Log in');
    await submitPassword(page, origin, user);
    await page.getByRole('heading', { name: 'Two-factor verification', level: 1 }).waitFor();
    expect(await page.locator('[aria-controls="account-menu"]').count()).toBe(0);
}

export async function verifySignIn(page: Page, origin: string, code: string) {
    await enterCredential(page.getByLabel('Verification code', { exact: true }), code, origin);
    await submit(page, 'Verify and log in');
    await page.waitForURL('./Home');
    await page.getByRole('heading', { name: 'Examples', level: 2, exact: true }).waitFor();
    expect(await page.locator('[aria-controls="account-menu"]').count()).toBe(1);
}

export async function signIn(page: Page, baseURL: string, user: Account) {
    const { origin } = new URL(baseURL);
    await challenge(page, origin, user);
    await page.getByRole('checkbox', { name: 'Use a recovery code' }).check();
    await verifySignIn(page, origin, user.recoveryCode);
}

export async function signOut(page: Page) {
    await visit(page, './User/Logout', 'Log out');
    await submit(page, 'Log out');
    await page.waitForURL('./');
    await page.getByRole('heading', { name: 'Welcome to DRN Framework' }).waitFor();
    expect(await page.locator('[aria-controls="account-menu"]').count()).toBe(0);
}

export async function openEmailLink(page: Page, application: URL, path: string, link: string) {
    const destination = new URL(path, application);
    const url = URL.parse(link);
    if (
        !url ||
        url.origin !== application.origin ||
        url.pathname !== destination.pathname ||
        url.username ||
        url.password ||
        url.hash ||
        !url.search
    )
        throw new Error('Unexpected email destination');

    // Keep private query parameters out of Playwright navigation titles.
    const [response] = await Promise.all([
        page.waitForResponse((item) => item.request().isNavigationRequest() && item.url() === url.href),
        page.evaluate(
            ({ origin, href }) => {
                if (!window.isSecureContext || location.origin !== origin) throw new Error('Unexpected email origin');
                location.replace(href);
            },
            { origin: application.origin, href: url.href },
        ),
    ]);
    expect(response.status()).toBe(200);
    expect(response.headers()['cache-control']).toContain('no-store');
    await page.waitForURL((current) => current.href === url.href);
    expect(await page.locator('script').count()).toBe(0);
    await page.locator('meta[name="referrer"][content="no-referrer"]').waitFor({ state: 'attached' });
}

export async function savePassword(page: Page, origin: string, password: string, confirm = password) {
    const main = page.getByRole('main');
    await main.getByRole('heading', { name: 'Set a new password' }).waitFor();
    await enterCredential(main.getByLabel('New password', { exact: true }), password, origin);
    const confirmation = main.getByLabel('Confirm new password', { exact: true });
    await enterCredential(confirmation, confirm, origin);
    const mismatch = password !== confirm;
    await submit(page, 'Save password', mismatch ? 200 : 303);
    if (mismatch) {
        await expect(confirmation).toHaveAttribute('aria-invalid', 'true');
        await expect(confirmation).toHaveAccessibleDescription('The passwords do not match.');
        expect((await confirmation.inputValue()).length).toBe(0);
        return;
    }
    await page.waitForURL('./User/Login');
    await main.getByText('Password saved. Log in with your new password.', { exact: true }).waitFor();
}

export async function readAuthenticatorKey(main: Locator) {
    await main.getByText('Enter the setup key manually', { exact: true }).click();
    const key = (await main.locator('details[open] code').innerText()).trim();
    if (!key) throw new Error('Missing authenticator setup key');
    return key;
}

export async function enroll(page: Page, application: URL, user: Account, suite: 'identity' | 'admin') {
    const slot = suite === 'identity' ? 'signup' : 'admin';
    const { origin } = application;
    const main = page.getByRole('main');
    await openEmailLink(page, application, './User/ConfirmEmail', await proof('confirm', suite, slot));
    await main.getByRole('heading', { name: 'Confirm your email address' }).waitFor();
    await submit(page, 'Confirm email address', 200);
    await page.waitForURL('./User/ConfirmEmail');
    await main.getByRole('heading', { name: 'Email confirmed' }).waitFor();
    await main.getByRole('link', { name: 'Request another password link' }).waitFor();
    expect(await main.locator('form').count()).toBe(0);

    await openEmailLink(page, application, './User/ResetPassword', await proof('reset', suite, slot));
    await savePassword(page, origin, user.password);
    await submitPassword(page, origin, user);
    await page.waitForURL('./User/Management/EnableAuthenticator');
    await main.getByRole('heading', { name: 'Set up authenticator' }).waitFor();
    expect(await main.locator('code, img').count()).toBe(0);
    const start = await submit(page, 'Show setup code', 200);
    expect(start.headers()['cache-control']).toContain('no-store');
    const qr = main.getByRole('img', { name: 'QR code for authenticator setup' });
    await qr.evaluate((image: HTMLImageElement) => image.decode());
    const key = await readAuthenticatorKey(main);
    const code = await proof('totp', suite, slot, key);
    await enterCredential(main.getByLabel('Verification code', { exact: true }), code, origin);
    await submit(page, 'Verify code', 200);
    await main.getByRole('heading', { name: 'Recovery codes' }).waitFor();
    expect((await main.locator('li code').count()) > 0).toBe(true);

    // Enrollment ends the restricted session. Only the next login grants full access.
    await challenge(page, origin, user);
    await verifySignIn(page, origin, await proof('totp', suite, slot, key));
}
