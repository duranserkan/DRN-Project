import { challenge, enroll, enterCredential, readAuthenticatorKey, signOut, verifySignIn } from './accounts.ts';
import { account, proof } from './control.ts';
import { complete, expect, test } from './hosted.ts';
import { submit, visit } from './pageChecks.ts';

test.use({ suite: 'admin' });

test('a new administrator approves recovery and the user signs in with the replacement', async ({ page, baseURL }) => {
    const application = new URL('./', baseURL);
    const { origin } = application;
    const main = page.getByRole('main');
    const target = await account('admin', 'target');
    const recovery = './System/RecoverAuthenticator';

    const administrator = await account('admin', 'admin');
    const setup = './System/Setup';
    await visit(page, setup, 'Administrator setup');
    await enterCredential(main.getByRole('textbox', { name: 'Email address' }), administrator.email, origin);
    await submit(page, 'Send setup instructions');
    await page.waitForURL('./User/Login');
    await main.getByText(/If setup instructions are available for this address/).waitFor();
    await enroll(page, application, administrator, 'admin');
    const banner = page.getByRole('banner');
    await banner.locator('#navbarDropdown').press('Enter');
    const approval = banner.getByRole('link', { name: 'Approve authenticator replacement', exact: true });
    await expect(approval).toHaveAttribute('href', new URL(recovery, application).pathname);
    complete('setup');

    await approval.click();
    await page.waitForURL(recovery);
    await main.getByRole('heading', { name: 'Approve authenticator replacement', level: 1 }).waitFor();
    await enterCredential(main.getByLabel('User’s confirmed email address'), target.email, origin);
    const approver = await proof('totp', 'admin', 'admin');
    await enterCredential(main.getByLabel('Your fresh authenticator code'), approver, origin);
    await submit(page, 'Approve and send code');
    await main.getByRole('status').filter({ hasText: 'We sent a single-use code' }).waitFor();
    await signOut(page);

    await challenge(page, origin, target);
    await main.getByText('Replace your authenticator', { exact: true }).click();
    const code = await proof('replacement', 'admin', 'target');
    await enterCredential(main.getByLabel('Email replacement code'), code, origin);
    await submit(page, 'Show replacement key');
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
