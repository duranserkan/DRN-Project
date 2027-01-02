import { readFile } from 'node:fs/promises';
import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { confirmSignOut, signIn, signOut } from './accounts.ts';
import { openTab } from './browserCoverage.ts';
import { account } from './control.ts';
import { notificationButton, openHome, openNotifications, reloadWithHistory } from './fixturePage.ts';
import { complete, expect, test } from './hosted.ts';
import { followBoostedLink, submit, visit } from './pageChecks.ts';

test.use({ suite: 'profile' });

const details = './User/Profile/Details';
const picture = './User/Profile/Picture';

async function profileLink(page: Page) {
    const banner = page.getByRole('banner');
    await banner.locator('#navbarDropdown').press('Enter');
    return banner.getByRole('link', { name: 'My profile' });
}

test('profile edits survive a reload and keyboard navigation reaches logout', async ({ page, baseURL }) => {
    const user = await account('profile', 'edit');
    await signIn(page, new URL('./', baseURL).href, user);
    await followBoostedLink(page, await profileLink(page), details);
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Profile details', level: 1 })).toBeFocused();
    const navigation = page.getByRole('navigation', { name: 'Main navigation' });
    const home = navigation.getByRole('link', { name: 'Home', exact: true });
    const dashboard = navigation.getByRole('button', { name: 'Dashboard', exact: true });
    const homeLabel = home.getByText('Home', { exact: true }).filter({ visible: true });
    const dashboardLabel = dashboard.getByText('Dashboard', { exact: true }).filter({ visible: true });
    await expect(homeLabel).toHaveCSS('clip', 'auto');
    await expect(dashboardLabel).toHaveCSS('clip', 'auto');
    const expandedWidth = await navigation.evaluate((nav) => nav.clientWidth);
    const sections = page.getByRole('navigation', { name: 'Section pages' });
    await expect(sections.getByRole('link', { name: 'Details' })).toHaveAttribute('aria-current', 'page');
    await main.getByText('Disabled', { exact: true }).waitFor();

    const edit = sections.getByRole('link', { name: 'Edit' });
    await followBoostedLink(page, edit, './User/Profile/Edit');
    await expect(main.getByRole('heading', { name: 'Edit profile', level: 1 })).toBeFocused();
    await expect(edit).toHaveAttribute('aria-current', 'page');
    const phone = main.getByRole('textbox', { name: 'Phone number (optional)' });
    await expect(phone).toHaveAccessibleDescription(/Changing or removing it signs you out/);
    await phone.fill('invalid');
    await main.getByRole('button', { name: 'Save changes' }).click();
    await expect(phone).toHaveAttribute('aria-invalid', 'true');
    await expect(main.locator('#phone-error')).not.toBeEmpty();
    await phone.clear();
    const slim = main.getByRole('checkbox', { name: 'Slim UI' });
    await slim.check();
    await submit(page, 'Save changes');
    await page.waitForURL(details);
    const message = 'Your profile has been updated';
    const alert = main.getByRole('alert').filter({ hasText: message });
    await expect(alert.getByText(message, { exact: true })).toBeVisible();
    await main.getByText('Enabled', { exact: true }).waitFor();
    await expect(notificationButton(page, 1)).toBeVisible();
    await expect(page.locator('.toast')).toHaveCount(0);
    await alert.getByRole('button', { name: 'Close' }).click();
    await expect(alert).toHaveCount(0);
    await expect(page.locator('.toast')).toHaveCount(0);
    await reloadWithHistory(page);
    await main.getByText('Enabled', { exact: true }).waitFor();
    await expect(alert).toHaveCount(0);
    await expect(page.locator('.toast')).toHaveCount(0);
    const panel = await openNotifications(page, 1);
    await expect(panel.getByRole('button', { name: 'All (1)', exact: true })).toBeVisible();
    await expect(panel.getByRole('list', { name: 'Notification history' })).toContainText(message);
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();

    expect(await navigation.evaluate((nav) => nav.clientWidth)).toBeLessThan(expandedWidth);
    await expect(homeLabel).toHaveCSS('clip', /^rect/);
    await expect(dashboardLabel).toHaveCSS('clip', /^rect/);
    await expect(dashboard).toBeDisabled();
    const tooltip = navigation.getByRole('tooltip');
    await home.focus();
    await expect(tooltip).toHaveText('Home');
    await page.keyboard.press('Tab');
    await expect(tooltip).toHaveText('Dashboard');
    await page.keyboard.press('Escape');
    await expect(tooltip).toBeHidden();
    await expect(navigation.getByRole('listitem').filter({ hasText: 'Dashboard' })).toBeFocused();
    await visit(page, './User/Profile/Edit', 'Edit profile');
    await expect(slim).toBeChecked();
    await main.getByRole('link', { name: 'Cancel' }).click();
    await main.getByRole('heading', { name: 'Profile details' }).waitFor();
    const settings = page.getByRole('navigation', { name: 'Sidebar settings' });
    const toggle = settings.getByRole('button', { name: 'Settings' });
    await toggle.press('Enter');
    const logout = settings.getByRole('link', { name: 'Log out' });
    await logout.press('Escape');
    await expect(logout).toBeHidden();
    await expect(toggle).toBeFocused();
    complete('profile-edit');

    await toggle.press('Enter');
    await logout.click();
    await main.getByRole('heading', { name: 'Log out' }).waitFor();
    await main.getByRole('link', { name: 'Cancel' }).click();
    await page.getByRole('heading', { name: 'Examples', level: 2 }).waitFor();
    await signOut(page);
    complete('logout');
});

const hint =
    'Choose a JPEG (.jpg or .jpeg) or a still PNG (.png) up to 100 KiB and 2048 pixels per side. ' +
    'Only you can see your picture.';

async function selectPicture(page: Page, name: string, mimeType: string, buffer: Buffer) {
    const input = page.getByLabel('New profile picture');
    await input.setInputFiles({ name, mimeType, buffer });
    await expect(page.locator('#picture-error')).toBeEmpty();
    await expect(input).toHaveAttribute('aria-invalid', 'false');
    await expect(input).toHaveAccessibleDescription(hint);
}

async function expectRejection(page: Page, message: string) {
    await submit(page, 'Upload picture');
    const input = page.getByLabel('New profile picture');
    await expect(page.locator('#picture-error')).toHaveText(message);
    await expect(input).toHaveAttribute('aria-invalid', 'true');
    await expect(input).toHaveAccessibleDescription(`${hint} ${message}`);
}

async function storedPicture(page: Page, width: number, height: number) {
    const image = page.getByRole('main').getByRole('img', { name: 'Current profile picture' });
    const saved = await image.evaluate(async (img: HTMLImageElement) => {
        await img.decode();
        const url = new URL(img.currentSrc);
        if (url.origin !== location.origin) throw new Error('Expected a local profile picture');
        return { url: url.href, width: img.naturalWidth, height: img.naturalHeight };
    });
    const { url, ...properties } = saved;
    expect(properties).toEqual({ width, height });
    return url;
}

async function uploadPicture(page: Page, unseen: number) {
    await submit(page, 'Upload picture');
    await page.waitForURL(picture);
    await page.getByRole('main').getByText('Your profile picture has been updated', { exact: true }).waitFor();
    await expect(notificationButton(page, unseen)).toBeVisible();
    await reloadWithHistory(page);
    await expect(notificationButton(page, unseen)).toBeVisible();
}

async function switchAccounts(page: Page, app: string) {
    const other = await account('profile', 'other');
    const secondTab = await openTab(page.context());
    const panel = await test.step('feedback history', async () => {
        await page.clock.install();
        await openHome(page);
        await visit(secondTab, './User/Logout', 'Log out');
        const history = await openNotifications(page, 2);
        await expect(history).toContainText('Your profile picture has been updated');
        await expect(history.getByRole('button', { name: 'All (2)', exact: true })).toBeVisible();
        return history;
    });
    const undo = panel.getByRole('button', { name: 'Undo' });
    const count = page.locator('[data-notification-count]');
    await test.step('pending undo', async () => {
        await panel.getByRole('button', { name: 'Clear all' }).click();
        await expect(undo).toBeVisible();
        await panel.getByRole('button', { name: 'Close notifications' }).click();
        await expect(panel).toBeHidden();
        // The clock controls both tabs. Freeze only after the form and panel are ready.
        await page.clock.pauseAt(Date.now() + 1000);
        try {
            await page.evaluate(() => DRN.Notifications.publish({ message: 'New account A feedback' }));
            await expect(notificationButton(page, 1)).toBeVisible();
            await expect(count).toBeVisible();
            await expect(count).toHaveText('1');
            const undoRegion = page.locator('[data-notification-undo-region]');
            await expect(undoRegion).toHaveJSProperty('hidden', false);
            await confirmSignOut(secondTab);
            await expect(undoRegion).toHaveJSProperty('hidden', true);
        } finally {
            await page.clock.resume();
        }
    });

    await signIn(secondTab, app, other);
    const warning = page.getByRole('main').getByRole('alert');
    await expect(warning).toContainText('Your account changed in another tab');
    await page.evaluate(() => DRN.Toast.error('Stale feedback'));
    await expect(page.locator('.toast')).toHaveCount(0);
    await expect(notificationButton(page)).toBeVisible();
    await expect(count).toBeHidden();
    expect(await page.evaluate(() => DRN.Notifications.list().length)).toBe(0);

    const destination = new URL(details, app).href;
    let profileRequests = 0;
    page.on('request', (request) => {
        if (request.url() === destination) profileRequests++;
    });
    const link = await profileLink(page);
    await link.click();
    await expect(page).toHaveURL('./Home');
    const [reload] = await Promise.all([
        page.waitForResponse('./Home'),
        warning.getByRole('button', { name: 'Reload page' }).click(),
    ]);
    expect(reload.status()).toBe(200);
    expect(profileRequests).toBe(0);
    await expect(warning).toHaveCount(0);
    const current = page.locator('#navbarDropdown');
    expect(await current.evaluate((button, email) => button.textContent?.trim() === email, other.email)).toBe(true);
    await openNotifications(page, 0);
    await expect(undo).toBeHidden();
    await expect(panel).toContainText('No notifications.');
    await expect(panel.getByRole('list', { name: 'Notification history' })).toBeEmpty();
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();
    await followBoostedLink(page, await profileLink(page), details);
    await expect(page.getByRole('heading', { name: 'Profile details', level: 1 })).toBeFocused();
    expect(profileRequests).toBe(1);
    complete('feedback-account-switch');
}

test('picture validation and account isolation across tabs protect images and feedback', async ({ page, baseURL }) => {
    const app = new URL('./', baseURL).href;
    await test.step('picture validation', async () => {
        await signIn(page, app, await account('profile', 'picture'));
        await visit(page, picture, 'Profile picture');
        const main = page.getByRole('main');
        const input = main.getByLabel('New profile picture');
        await expect(input).toHaveJSProperty('required', true);
        await expect(input).toHaveAccessibleDescription(hint);
        await expect(main.locator('#picture-error')).toHaveAttribute('aria-live', 'polite');
        await selectPicture(page, 'portrait.png', 'image/png', Buffer.from([1]));
        await expectRejection(page, 'Choose a valid JPEG or PNG image.');
        const scan = await new AxeBuilder({ page }).include('main form').analyze();
        expect(scan.violations.map((violation) => violation.id)).toEqual([]);
    });
    const original = await test.step('jpeg decoding', async () => {
        const jpeg = await readFile(new URL('../../../wwwroot/images/100.jpeg', import.meta.url));
        await selectPicture(page, 'portrait.jpeg', 'image/jpeg', jpeg);
        await uploadPicture(page, 1);
        return storedPicture(page, 640, 640);
    });
    const saved = await test.step('png decoding', async () => {
        const png = await page.evaluate(() => {
            const canvas = document.createElement('canvas');
            canvas.width = 24;
            canvas.height = 16;
            canvas.getContext('2d')!.fillRect(0, 0, 24, 16);
            return canvas.toDataURL('image/png').slice('data:image/png;base64,'.length);
        });
        await selectPicture(page, 'portrait.png', 'image/png', Buffer.from(png, 'base64'));
        await uploadPicture(page, 2);
        const url = await storedPicture(page, 24, 16);
        expect(url !== original).toBe(true);
        return url;
    });

    await test.step('warm cache', async () => {
        // Decoding an image does not establish a reusable HTTP response for fetch.
        const cached = await page.evaluate(async (url) => {
            const options = { mode: 'same-origin', redirect: 'error' } as const;
            const response = await fetch(url, options);
            if (response.status !== 200 || response.headers.get('content-type') !== 'image/png') return false;
            const bytes = new Uint8Array(await response.arrayBuffer());
            const hit = await fetch(url, { ...options, cache: 'only-if-cached' });
            if (hit.status !== 200 || hit.headers.get('content-type') !== 'image/png') return false;
            const copy = new Uint8Array(await hit.arrayBuffer());
            return bytes.length > 0 && bytes.length === copy.length && bytes.every((value, i) => value === copy[i]);
        }, saved);
        expect(cached).toBe(true);
    });
    await test.step('account switch', () => switchAccounts(page, app));
    await test.step('image denial', async () => {
        const denied = await page.evaluate(
            async (url) => (await fetch(url, { mode: 'same-origin', redirect: 'error' })).status,
            saved,
        );
        expect(denied).toBe(404);
        complete('picture');
    });
});
