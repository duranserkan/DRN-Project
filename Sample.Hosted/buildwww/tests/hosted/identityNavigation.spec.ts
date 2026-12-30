import { expect, test, type Locator, type Page, type Request } from '@playwright/test';

// Network traces include the ticket even when assertions only inspect cookie names.
test.use({ trace: 'off', screenshot: 'off', video: 'off' });

// Playwright also takes an accessibility snapshot at context teardown, independently of tracing.
test.afterEach(async ({ page }) => {
    await page.close();
});

async function enterCredential(field: Locator, value: string, origin: string) {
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
    return login.href;
}

async function cookieNames(request: Request) {
    const header = await request.headerValue('cookie');
    return new Set(header?.split(/;\s*/).map((pair) => pair.slice(0, pair.indexOf('='))));
}

async function followExternalLink(page: Page, name: string, destination: string) {
    const response = page.waitForResponse((item) => item.url() === destination && item.request().isNavigationRequest());
    await page.getByRole('link', { name, exact: true }).click();
    const entry = await response;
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

const policy = process.env.SAMPLE_EXPECT_STRICT;
const both = policy === 'both';
if (policy !== undefined && !both && policy !== 'true' && policy !== 'false')
    throw new Error('SAMPLE_EXPECT_STRICT must be true, false or both');

// Check both configurations before consuming either account's single-use recovery code.
if (both) {
    for (const prefix of ['SAMPLE_', 'SAMPLE_LAX_']) {
        const url = process.env[`${prefix}HOSTED_URL`];
        if (!url || !URL.canParse(url)) throw new Error(`Invalid or missing ${prefix}HOSTED_URL`);
        for (const field of ['EMAIL', 'PASSWORD', 'RECOVERY_CODE']) {
            if (!process.env[`${prefix}TEST_${field}`]) throw new Error(`Missing ${prefix}TEST_${field}`);
        }
    }
}

for (const strict of both ? [true, false] : [policy !== 'false']) {
    test(`external profile entry with ${strict ? 'Strict' : 'Lax'} authentication`, async ({ page, baseURL }) => {
        const secondary = both && !strict;
        const host = secondary ? process.env.SAMPLE_LAX_HOSTED_URL : baseURL;
        const prefix = secondary ? 'SAMPLE_LAX_TEST_' : 'SAMPLE_TEST_';
        const email = process.env[`${prefix}EMAIL`];
        const password = process.env[`${prefix}PASSWORD`];
        const recovery = process.env[`${prefix}RECOVERY_CODE`];
        // This sign-in consumes a single-use recovery code. Skip only runs with no MFA configuration.
        test.skip(policy === undefined && !email && !password && !recovery, 'Requires a disposable MFA account');
        if (!email || !password || !recovery) throw new Error('Incomplete Sample test credentials');
        const profile = new URL('./User/Profile/Details', host).href;
        await verifyNavigation(page, profile, strict, email, password, recovery);
        await verifyRecoveryCodeReplacement(page, profile);
    });
}

async function verifyNavigation(
    page: Page,
    profile: string,
    strict: boolean,
    email: string,
    password: string,
    recovery: string,
) {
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
    const pending = (await page.context().cookies(profile)).filter((cookie) => cookie.httpOnly);
    expect(pending.length).toBeGreaterThan(1);
    expect(pending.every((cookie) => cookie.sameSite === 'Strict')).toBe(true);
    await enterCredential(main.locator('[name="Login2FaModel.TwoFactorCode"]'), recovery, origin);
    await main.getByRole('button', { name: 'Verify and log in' }).click();
    await expectAuthenticatedProfile(page, profile);
    const protectedCookies = (await page.context().cookies(profile)).filter((cookie) => cookie.httpOnly);
    const restricted = protectedCookies.filter((cookie) => cookie.sameSite === 'Strict');
    expect(restricted.length).toBeGreaterThan(0);
    const tickets = protectedCookies.filter((cookie) => cookie.sameSite === 'Lax');
    expect(restricted.length + tickets.length).toBe(protectedCookies.length);
    expect(tickets.length > 0).toBe(!strict);

    await page.goto(external);
    const navigations: string[] = [];
    page.on('request', (request) => {
        if (request.isNavigationRequest() || request.url().includes('/User/Login')) navigations.push(request.url());
    });
    const entry = await followExternalLink(page, 'Profile', profile);
    const sent = await cookieNames(entry.request());
    expect(restricted.some((cookie) => sent.has(cookie.name))).toBe(false);
    expect(entry.status()).toBe(strict ? 303 : 200);
    if (strict) {
        await continueSignIn(page);
    } else {
        expect(tickets.every((cookie) => sent.has(cookie.name))).toBe(true);
        expect((await entry.text()).includes('aria-controls="account-menu"')).toBe(true);
    }
    await expectAuthenticatedProfile(page, profile);
    if (!strict) expect(navigations).toEqual([profile]);

    await page.goto(external);
    const logout = new URL('../Logout', profile).href;
    const rejected = page.waitForResponse(
        (response) => response.request().method() === 'POST' && response.url() === logout,
    );
    await page.getByRole('button', { name: 'Log out' }).click();
    const post = await rejected;
    expect(await post.request().headerValue('sec-fetch-site')).toBe('cross-site');
    expect(post.status()).toBe(400);
    const posted = await cookieNames(post.request());
    expect(protectedCookies.some((cookie) => posted.has(cookie.name))).toBe(false);
    expect((await page.goto(profile))?.status()).toBe(200);
    await expectAuthenticatedProfile(page, profile);
}

async function verifyRecoveryCodeReplacement(page: Page, profile: string) {
    const response = await page.goto(new URL('../Management/EnableAuthenticator', profile).href);
    expect(response?.status()).toBe(200);
    expect(response?.headers()['cache-control']).toContain('no-store');
    const main = page.getByRole('main');
    await main.getByRole('heading', { name: 'Replace recovery codes', level: 1 }).waitFor();
    await main.getByText('Enter an unused code from your authenticator app.').waitFor();
    await main.getByText(/invalidates the old set and logs you out/).waitFor();
    expect(await main.locator('code, img[alt="QR code for authenticator setup"]').count()).toBe(0);

    const proof = main.getByRole('textbox', { name: 'Verification code' });
    expect((await proof.inputValue()).length).toBe(0);
    await expect(proof).toHaveAttribute('autocomplete', 'one-time-code');
    await expect(proof).toHaveJSProperty('required', true);
    await expect(main.locator('form')).toHaveJSProperty('method', 'post');
    await expect(main.locator('form')).toHaveAttribute('hx-boost', 'false');

    // Exercise client validation without spending a code or charging a failed account attempt.
    await proof.fill('12345');
    await proof.blur();
    await expect(proof).toHaveAttribute('aria-invalid', 'true');
    await expect(proof).toHaveAccessibleDescription(/at least 6/);
    await proof.fill('123 456');
    await expect(proof).toHaveAttribute('aria-invalid', 'false');
    await expect(proof).toHaveAccessibleDescription('');
}
