import { readFile } from 'node:fs/promises';
import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { signIn, signOut } from './accounts.ts';
import { account } from './control.ts';
import { complete, expect, test } from './hosted.ts';
import { followBoostedLink, submit, visit } from './pageChecks.ts';

test.use({ suite: 'profile' });

const details = './User/Profile/Details';
const picture = './User/Profile/Picture';

test('profile edits survive a reload and logout ends access', async ({ page, baseURL }) => {
    const user = await account('profile', 'edit');
    await signIn(page, new URL('./', baseURL).href, user);
    await visit(page, details, 'Profile details');
    const main = page.getByRole('main');
    const sections = page.getByRole('navigation', { name: 'Section pages' });
    await expect(sections.getByRole('link', { name: 'Details' })).toHaveAttribute('aria-current', 'page');
    const matchesAccount = await main
        .locator('dd')
        .evaluateAll((fields, email) => fields.some((field) => field.textContent?.trim() === email), user.email);
    expect(matchesAccount).toBe(true);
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
    await main.getByText('Your profile has been updated', { exact: true }).waitFor();
    await main.getByText('Enabled', { exact: true }).waitFor();
    expect((await page.reload())?.status()).toBe(200);
    await main.getByText('Enabled', { exact: true }).waitFor();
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
    const [denied] = await Promise.all([page.waitForResponse(details), page.goto(details)]);
    expect(denied.status()).toBe(303);
    await main.getByRole('heading', { name: 'Log in' }).waitFor();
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
    await submit(page, 'Upload picture', 200);
    const input = page.getByLabel('New profile picture');
    await expect(page.locator('#picture-error')).toHaveText(message);
    await expect(input).toHaveAttribute('aria-invalid', 'true');
    await expect(input).toHaveAccessibleDescription(`${hint} ${message}`);
}

async function storedPicture(page: Page, version: number, type: string, width: number, height: number) {
    const image = page.getByRole('main').getByRole('img', { name: 'Current profile picture' });
    const saved = await image.evaluate(async (img: HTMLImageElement) => {
        await img.decode();
        const url = new URL(img.currentSrc);
        if (url.origin !== location.origin) throw new Error('Expected a local profile picture');
        const response = await fetch(url, { cache: 'no-store', redirect: 'error' });
        return {
            url: url.href,
            version: url.searchParams.get('v'),
            status: response.status,
            type: response.headers.get('content-type'),
            width: img.naturalWidth,
            height: img.naturalHeight,
        };
    });
    const { url, ...properties } = saved;
    expect(properties).toEqual({ status: 200, version: String(version), type, width, height });
    return url;
}

async function uploadPicture(page: Page) {
    await submit(page, 'Upload picture');
    await page.waitForURL(picture);
    await page.getByRole('main').getByText('Your profile picture has been updated', { exact: true }).waitFor();
    expect((await page.reload())?.status()).toBe(200);
}

test('picture errors clear on selection and saved JPEG and PNG images stay private', async ({ page, baseURL }) => {
    const app = new URL('./', baseURL).href;
    await signIn(page, app, await account('profile', 'picture'));
    await visit(page, picture, 'Profile picture');
    const main = page.getByRole('main');
    const form = main.locator('form');
    await expect(form).toHaveJSProperty('method', 'post');
    await expect(form).toHaveAttribute('enctype', 'multipart/form-data');
    await expect(form).toHaveAttribute('hx-boost', 'false');
    const input = main.getByLabel('New profile picture');
    await expect(input).toHaveAttribute('accept', 'image/jpeg,image/png');
    await expect(input).toHaveJSProperty('required', true);
    await expect(input).toHaveAccessibleDescription(hint);
    await expect(main.locator('#picture-error')).toHaveAttribute('aria-live', 'polite');

    await selectPicture(page, 'portrait.png', 'image/png', Buffer.from([1]));
    await expectRejection(page, 'Choose a valid JPEG or PNG image.');
    const scan = await new AxeBuilder({ page }).include('main form').analyze();
    expect(scan.violations.map((violation) => violation.id)).toEqual([]);
    const jpeg = await readFile(new URL('../../../wwwroot/images/100.jpeg', import.meta.url));
    await selectPicture(page, 'portrait.jpeg', 'image/jpeg', jpeg);
    await uploadPicture(page);
    const original = await storedPicture(page, 1, 'image/jpeg', 640, 640);

    await selectPicture(page, 'portrait.gif', 'image/gif', jpeg);
    await expectRejection(page, 'Choose a file with an allowed extension (.jpg, .jpeg, .png).');
    await selectPicture(page, 'portrait.jpg', 'image/jpeg', Buffer.alloc(100 * 1024 + 1));
    await expectRejection(page, 'Choose a file no larger than 100 KiB.');
    expect((await storedPicture(page, 1, 'image/jpeg', 640, 640)) === original).toBe(true);

    const png = await page.evaluate(() => {
        const canvas = document.createElement('canvas');
        canvas.width = 24;
        canvas.height = 16;
        canvas.getContext('2d')!.fillRect(0, 0, 24, 16);
        return canvas.toDataURL('image/png').slice('data:image/png;base64,'.length);
    });
    await selectPicture(page, 'portrait.png', 'image/png', Buffer.from(png, 'base64'));
    await uploadPicture(page);
    const saved = await storedPicture(page, 2, 'image/png', 24, 16);

    await signOut(page);
    await signIn(page, app, await account('profile', 'other'));
    const denied = await page.evaluate(
        async (url) => (await fetch(url, { cache: 'no-store', redirect: 'manual' })).status,
        saved,
    );
    expect(denied).toBe(404);
    complete('picture');
});
