import { challenge, enroll, enterCredential, readAuthenticatorKey, signIn, signOut, verifySignIn } from './accounts.ts';
import { account, proof } from './control.ts';
import { complete, expect, test } from './hosted.ts';
import { submit, visit } from './pageChecks.ts';

test.use({ suite: 'admin' });

test('setup closes on MFA login and only an admin can approve recovery', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const { origin } = application;
    const main = page.getByRole('main');
    const target = await account('admin', 'target');
    const recovery = './System/RecoverAuthenticator';
    await signIn(page, application.href, target);
    const approval = page.getByRole('banner').getByText('Approve authenticator replacement', { exact: true });
    expect(await approval.count()).toBe(0);
    const denied = await page.evaluate(
        async (url) => (await fetch(url, { redirect: 'manual' })).status,
        new URL(recovery, application).href,
    );
    expect(denied).toBe(403);
    await signOut(page);

    const administrator = await account('admin', 'admin');
    const setup = './System/Setup';
    await visit(page, setup, 'Administrator setup');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), administrator.email, origin);
    await submit(page, 'Send setup instructions');
    await page.waitForURL('./User/Login');
    await main.getByText(/If setup instructions are available for this address/).waitFor();
    await enroll(page, application, administrator, 'admin');
    const [closed] = await Promise.all([page.waitForResponse(setup), page.goto(setup)]);
    expect(closed.status()).toBe(303);
    await page.waitForURL('./Home');
    await expect(approval).toHaveAttribute('href', new URL(recovery, application).pathname);
    complete('setup');

    const form = await visit(page, recovery, 'Approve authenticator replacement');
    expect(form.headers()['cache-control']).toContain('no-store');
    await enterCredential(main.getByLabel('User’s confirmed email address'), target.email, origin);
    const approver = await proof('totp', 'admin', 'admin');
    await enterCredential(main.getByLabel('Your fresh authenticator code'), approver, origin);
    await submit(page, 'Approve and send code', 200);
    await main.getByRole('status').filter({ hasText: 'We sent a single-use code' }).waitFor();
    await signOut(page);

    await challenge(page, origin, target);
    await main.getByText('Replace your authenticator', { exact: true }).click();
    const code = await proof('replacement', 'admin', 'target');
    await enterCredential(main.getByLabel('Email replacement code'), code, origin);
    await submit(page, 'Show replacement key', 200);
    const qr = main.getByRole('img', { name: 'QR code for the replacement authenticator' });
    await qr.evaluate((image: HTMLImageElement) => image.decode());
    const key = await readAuthenticatorKey(main);
    const replacement = await proof('totp', 'admin', 'target', key);
    await enterCredential(main.getByLabel('New authenticator code'), replacement, origin);
    await submit(page, 'Replace authenticator');
    await page.waitForURL('./User/Login');
    await main.getByText(/Authenticator replaced\. Wait for the next code/).waitFor();
    await challenge(page, origin, target);
    await verifySignIn(page, origin, await proof('totp', 'admin', 'target', key));
    complete('admin-recovery');
});
