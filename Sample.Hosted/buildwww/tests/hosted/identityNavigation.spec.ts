import type { Page, Request } from '@playwright/test';
import { challenge, enterCredential, verifySignIn } from './accounts.ts';
import { account, type Account } from './control.ts';
import { complete, expect, test } from './hosted.ts';

// Network traces include the ticket even when assertions only inspect cookie names.
test.use({ trace: 'off', screenshot: 'off', video: 'off' });

const external = 'https://outside.invalid/';

async function externalPage(page: Page, profile: string) {
    const login = new URL('../Login', profile);
    login.searchParams.set('ReturnUrl', new URL(profile).pathname);
    const logout = new URL('../Logout', profile).href;
    await page.route(external, (route) =>
        route.fulfill({
            contentType: 'text/html',
            body: `<a href="${profile}">Profile</a>
                <a href="${login.href}">Log in</a>
                <form method="post" action="${logout}"><button>Log out</button></form>`,
        }),
    );
    await page.goto(external);
    await page.unroute(external);
    return login.href;
}

async function cookieNames(request: Request) {
    const header = await request.headerValue('cookie');
    return new Set(header?.split(/;\s*/).map((pair) => pair.slice(0, pair.indexOf('='))));
}

async function followExternalLink(page: Page, name: string, destination: string) {
    const [entry] = await Promise.all([
        page.waitForResponse((item) => item.url() === destination && item.request().isNavigationRequest()),
        page.getByRole('link', { name, exact: true }).click(),
    ]);
    expect(entry.request().method()).toBe('GET');
    expect(await entry.request().headerValue('sec-fetch-site')).toBe('cross-site');
    return entry;
}

async function continueSignIn(page: Page) {
    const main = page.getByRole('main');
    const link = main.getByRole('link', { name: 'Continue', exact: true });
    await link.waitFor();
    await expect(main.locator('input[type="password"]')).toHaveCount(0);
    const [request] = await Promise.all([
        page.waitForRequest((item) => item.isNavigationRequest() && item.frame() === page.mainFrame()),
        link.click(),
    ]);
    expect(request.method()).toBe('GET');
    expect(await request.headerValue('sec-fetch-site')).toBe('same-origin');
}

async function expectAuthenticatedProfile(page: Page, profile: string) {
    // Page matchers can attach their own accessibility snapshot to a failed assertion.
    await page.waitForURL(profile);
    await page.getByRole('heading', { name: 'Profile details', exact: true, level: 1 }).waitFor();
    await expect(page.locator('[aria-controls="account-menu"]')).toHaveCount(1);
}

test('an anonymous external visitor must sign in to open a profile', async ({ page, baseURL }) => {
    const profile = new URL('./User/Profile/Details', baseURL).href;
    await externalPage(page, profile);
    expect((await followExternalLink(page, 'Profile', profile)).status()).toBe(303);
    await continueSignIn(page);
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Log in', exact: true })).toBeVisible();
    await expect(main.getByRole('textbox', { name: 'Email address' })).toBeEditable();
    await expect(main.getByLabel('Password', { exact: true })).toBeEditable();
    await expect(main.locator('[name="Input.ReturnUrl"]')).toHaveValue(new URL(profile).pathname);
});

test('external profile entry with Strict authentication', async ({ page, baseURL }) => {
    const profile = new URL('./User/Profile/Details', baseURL).href;
    await verifyNavigation(page, profile, await account('shell', 'navigation'));
    await verifyRejectedLogout(page, profile);
    await verifyRecoveryCodeReplacement(page, profile);
    complete('strict-navigation');
});

test.describe('Lax application cookie', () => {
    test.use({ suite: 'lax' });

    test('external profile entry with Lax authentication', async ({ page, baseURL }) => {
        const profile = new URL('./User/Profile/Details', baseURL);
        const user = await account('lax', 'navigation');
        await challenge(page, profile.origin, user);
        await expectStrictChallenge(page, profile.href);
        await page.getByRole('checkbox', { name: 'Use a recovery code' }).check();
        await verifySignIn(page, profile.origin, user.recoveryCode);

        const cookies = (await page.context().cookies(profile.href)).filter((cookie) => cookie.httpOnly);
        const tickets = cookies.filter((cookie) => cookie.sameSite === 'Lax');
        const restricted = cookies.filter((cookie) => cookie.sameSite === 'Strict');
        expect(tickets.length).toBeGreaterThan(0);
        expect(restricted.length).toBeGreaterThan(0);
        expect(tickets.length + restricted.length).toBe(cookies.length);

        await externalPage(page, profile.href);
        let navigations = 0;
        const countNavigation = (request: Request) => {
            if (request.isNavigationRequest() || request.url().includes('/User/Login')) navigations++;
        };
        page.on('request', countNavigation);
        const entry = await followExternalLink(page, 'Profile', profile.href);
        expect(entry.status()).toBe(200);
        expect((await entry.text()).includes('aria-controls="account-menu"')).toBe(true);
        const sent = await cookieNames(entry.request());
        expect(tickets.every((cookie) => sent.has(cookie.name))).toBe(true);
        expect(restricted.some((cookie) => sent.has(cookie.name))).toBe(false);
        await expectAuthenticatedProfile(page, profile.href);
        page.off('request', countNavigation);
        expect(navigations).toBe(1);
        await verifyRejectedLogout(page, profile.href);
        complete('lax-navigation');
    });
});

async function expectStrictChallenge(page: Page, profile: string) {
    const pending = (await page.context().cookies(profile)).filter((cookie) => cookie.httpOnly);
    expect(pending.length).toBeGreaterThan(1);
    expect(pending.every((cookie) => cookie.sameSite === 'Strict')).toBe(true);
}

async function verifyNavigation(page: Page, profile: string, { email, password, recoveryCode }: Account) {
    const origin = new URL(profile).origin;
    const login = await externalPage(page, profile);
    expect((await followExternalLink(page, 'Log in', login)).status()).toBe(200);
    await continueSignIn(page);
    const main = page.getByRole('main');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), email, origin);
    await enterCredential(main.getByLabel('Password', { exact: true }), password, origin);
    const remember = main.getByRole('checkbox', { name: 'Remember me', exact: true });
    await remember.check();
    await main.getByRole('button', { name: 'Log in', exact: true }).click();
    await main.getByText('Replace your authenticator', { exact: true }).click();
    await expect(remember).toBeChecked();
    await enterCredential(main.getByLabel('Email replacement code'), 'invalid', origin);
    await main.getByRole('button', { name: 'Show replacement key' }).click();
    await expect(main.getByRole('alert')).toContainText('Unable to verify the replacement');
    await expect(remember).toBeChecked({ checked: false });
    const useRecovery = main.getByRole('checkbox', { name: 'Use a recovery code' });
    await expect(useRecovery).toHaveAccessibleDescription(/Each code works once/);
    await useRecovery.check();
    await expectStrictChallenge(page, profile);
    await enterCredential(main.locator('[name="Login2FaModel.TwoFactorCode"]'), recoveryCode, origin);
    await main.getByRole('button', { name: 'Verify and log in' }).click();
    await expectAuthenticatedProfile(page, profile);
    const protectedCookies = (await page.context().cookies(profile)).filter((cookie) => cookie.httpOnly);
    expect(protectedCookies.length).toBeGreaterThan(0);
    expect(protectedCookies.every((cookie) => cookie.sameSite === 'Strict')).toBe(true);

    await externalPage(page, profile);
    const entry = await followExternalLink(page, 'Profile', profile);
    const sent = await cookieNames(entry.request());
    expect(protectedCookies.some((cookie) => sent.has(cookie.name))).toBe(false);
    expect(entry.status()).toBe(303);
    await continueSignIn(page);
    await expectAuthenticatedProfile(page, profile);
}

async function verifyRejectedLogout(page: Page, profile: string) {
    const protectedCookies = (await page.context().cookies(profile)).filter((cookie) => cookie.httpOnly);
    expect(protectedCookies.length).toBeGreaterThan(0);
    await externalPage(page, profile);
    const logout = new URL('../Logout', profile).href;
    const [post] = await Promise.all([
        page.waitForResponse((response) => response.request().method() === 'POST' && response.url() === logout),
        page.getByRole('button', { name: 'Log out' }).click(),
    ]);
    expect(await post.request().headerValue('sec-fetch-site')).toBe('cross-site');
    expect(post.status()).toBe(400);
    const posted = await cookieNames(post.request());
    expect(protectedCookies.some((cookie) => posted.has(cookie.name))).toBe(false);
    expect((await page.goto(profile))?.status()).toBe(200);
    await expectAuthenticatedProfile(page, profile);
}

async function verifyRecoveryCodeReplacement(page: Page, profile: string) {
    await page.goto(new URL('../Management/EnableAuthenticator', profile).href);
    const main = page.getByRole('main');
    await main.getByRole('heading', { name: 'Replace recovery codes', level: 1 }).waitFor();

    const proof = main.getByRole('textbox', { name: 'Verification code' });
    expect(await proof.inputValue()).toHaveLength(0);
    await expect(proof).toHaveAttribute('autocomplete', 'one-time-code');
    await expect(proof).toHaveJSProperty('required', true);

    // Exercise client validation without spending a code or charging a failed account attempt.
    await proof.fill('12345');
    await proof.blur();
    await expect(proof).toHaveAttribute('aria-invalid', 'true');
    await expect(proof).toHaveAccessibleDescription(/at least 6/);
    await proof.fill('123 456');
    await expect(proof).toHaveAttribute('aria-invalid', 'false');
    await expect(proof).toHaveAccessibleDescription('');
}
