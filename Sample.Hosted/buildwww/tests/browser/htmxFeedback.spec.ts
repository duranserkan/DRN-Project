import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { loadFixture, notificationButton, openNotifications } from './fixturePage.ts';

test.beforeEach(({ page }) => loadFixture(page));

async function changeAccount(page: Page) {
    await page.route('**/operations/account', (route) =>
        route.fulfill({
            contentType: 'text/html',
            body: '<div data-notification-context data-notification-app="/" data-notification-owner="account-b"></div>',
        }),
    );
    await page.getByRole('button', { name: 'Change account' }).click();
    await expect(page.locator('[data-notification-context]')).toHaveAttribute('data-notification-owner', 'account-b');
    await expect(page.locator('html')).toHaveAttribute('data-completed-requests', '1');
    await expect(notificationButton(page)).toBeVisible();
    await expect(page.locator('[data-notification-count]')).toBeHidden();
}

// HTMX processes these headers before the beforeSwap event.
for (const [header, value] of [
    ['HX-Redirect', '/unexpected-navigation'],
    ['HX-Refresh', 'true'],
    ['HX-Location', '/unexpected-navigation'],
    ['HX-Trigger', JSON.stringify({ showToast: { type: 'success', message: 'Old account feedback' } })],
] as const) {
    test(`an old account response cannot act through ${header}`, async ({ page }) => {
        await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Account A feedback' }));
        await expect(notificationButton(page, 1)).toBeVisible();
        const pending = Promise.withResolvers<void>();
        await page.route('**/operations/pending', async (route) => {
            await pending.promise;
            await route.fulfill({
                status: 200,
                contentType: 'text/html',
                headers: { [header]: value },
                body: '<p>Old account result</p>',
            });
        });
        const unexpectedRequests: string[] = [];
        page.on('request', (request) => {
            if (request.isNavigationRequest() || new URL(request.url()).pathname === '/unexpected-navigation')
                unexpectedRequests.push(request.url());
        });
        await page.route('**/unexpected-navigation', (route) =>
            route.fulfill({
                contentType: 'text/html',
                body: '<p>Unexpected navigation</p>',
            }),
        );

        try {
            const started = page.waitForRequest('**/operations/pending');
            await page.getByRole('button', { name: 'Start delayed operation' }).click();
            await started;
            await changeAccount(page);
            pending.resolve();
            await expect(page.locator('html')).toHaveAttribute('data-completed-requests', '2');

            await expect(page.locator('html')).toHaveAttribute('data-pending-response-rejected', 'true');
            await expect(page).toHaveURL('/');
            await expect(page.getByLabel('Unsubmitted draft')).toHaveValue('Draft to preserve');
            await expect(page.locator('#operation-result')).toHaveText('Original result');
            await expect(notificationButton(page)).toBeVisible();
            await expect(page.locator('[data-notification-count]')).toBeHidden();
            expect(await page.evaluate(() => DRN.Notifications.list())).toEqual([]);
            await expect(page.locator('.toast')).toHaveCount(0);
            expect(unexpectedRequests).toEqual([]);
        } finally {
            pending.resolve();
        }
    });
}

test('switching accounts discards the previous account’s pending Undo', async ({ page }) => {
    await page.evaluate(() => DRN.Notifications.publish({ message: 'Account A feedback' }));
    const panel = await openNotifications(page, 1);
    await expect(panel).toContainText('Account A feedback');
    await panel.getByRole('button', { name: 'Clear all' }).click();
    const undo = panel.getByRole('button', { name: 'Undo' });
    await expect(undo).toBeVisible();
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();
    const undoRegion = page.locator('[data-notification-undo-region]');
    await expect(undoRegion).toHaveJSProperty('hidden', false);
    await changeAccount(page);
    await expect(undoRegion).toHaveJSProperty('hidden', true);
    await openNotifications(page, 0);
    await expect(undo).toBeHidden();
    await expect(panel).toContainText('No notifications.');
    await expect(panel.getByRole('list', { name: 'Notification history' })).toBeEmpty();
});

test('current account response feedback remains visible and is retained once', async ({ page }) => {
    await page.route('**/operations/pending', (route) =>
        route.fulfill({
            contentType: 'text/html',
            body: '<p>Operation completed</p>',
            headers: { 'HX-Trigger': JSON.stringify({ showToast: { type: 'success', message: 'Profile updated' } }) },
        }),
    );
    await page.getByRole('button', { name: 'Start delayed operation' }).click();

    await expect(page.locator('#operation-result')).toHaveText('Operation completed');
    await expect(page.locator('.toast-body')).toHaveText('Profile updated');
    const panel = await openNotifications(page, 1);
    await expect(panel.getByRole('list', { name: 'Notification history' })).toContainText('Profile updated');
    const messages = await page.evaluate(() => DRN.Notifications.list().map((entry) => entry.message));
    expect(messages).toEqual(['Profile updated']);
});

function profileForm(page: Page) {
    const profile = page.getByRole('form', { name: 'Profile', exact: true });
    return {
        profile,
        name: profile.getByRole('textbox', { name: 'Display name', exact: true }),
        summary: profile.getByRole('region', { name: 'Request error' }),
        save: profile.getByRole('button', { name: 'Save profile', exact: true }),
    };
}

test('prefixed field errors preserve input, render public text safely and clear only their own validation', async ({
    page,
}) => {
    const message = '<img src=x> is not a valid name.';
    await page.route('**/operations/profile', (route) =>
        route.fulfill({
            status: 422,
            contentType: 'application/problem+json',
            body: JSON.stringify({
                title: 'Profile could not be saved',
                errors: { 'Input.Name': [message] },
                requestId: 'profile-1',
            }),
        }),
    );
    await page.route('**/operations/preferences', (route) =>
        route.fulfill({
            status: 409,
            contentType: 'application/problem+json',
            body: JSON.stringify({
                title: 'Review your preferences',
                errors: { '': ['Preferences changed elsewhere'] },
            }),
        }),
    );
    const { profile, name, summary, save } = profileForm(page);
    await name.fill('My unsaved name');
    await save.click();

    await expect(summary).toBeFocused();
    await expect(name).toHaveValue('My unsaved name');
    await expect(name).toHaveAttribute('aria-invalid', 'true');
    await expect(name).toHaveAccessibleDescription(`Choose a public display name. Existing validation hint ${message}`);
    const scan = await new AxeBuilder({ page }).include('#profile').analyze();
    expect(scan.violations).toEqual([]);
    await expect(profile.locator('img')).toHaveCount(0);
    const errorLink = summary.getByRole('button', { name: `Input.Name: ${message}`, exact: true });
    await errorLink.focus();
    await errorLink.press('Enter');
    await expect(name).toBeFocused();
    await expect(notificationButton(page, 1)).toBeVisible();

    await page.getByRole('button', { name: 'Save preferences', exact: true }).click();
    const otherSummary = page
        .getByRole('form', { name: 'Preferences', exact: true })
        .getByRole('region', { name: 'Request error' });
    await expect(otherSummary).toContainText('Preferences changed elsewhere');

    await page.unroute('**/operations/profile');
    await page.route('**/operations/profile', (route) =>
        route.fulfill({
            contentType: 'text/html',
            body: '<p>Profile saved</p>',
        }),
    );
    await save.click();
    await expect(page.locator('#profile-result')).toHaveText('Profile saved');
    await expect(summary).toHaveCount(0);
    await expect(otherSummary).toContainText('Preferences changed elsewhere');
    await expect(name).toHaveValue('My unsaved name');
    await expect(name).toHaveAttribute('aria-invalid', 'false');
    await expect(name).toHaveAttribute('aria-describedby', 'name-help native-validation');
    await expect(page.locator('#native-validation')).toHaveText('Existing validation hint');
    await expect(notificationButton(page, 2)).toBeVisible();
});

test('clearing a stale operation preserves newer errors on the same form', async ({ page }) => {
    const { profile, name, summary } = profileForm(page);

    for (const operation of ['first', 'second']) {
        await profile.evaluate((element, operation) => {
            const problem = DRN.Problem.parse(
                JSON.stringify({ errors: { 'Input.Name': [`Invalid name for ${operation} request`] } }),
                'application/problem+json',
                422,
            );
            DRN.Problem.show(problem, { element, operation });
        }, operation);
        await expect(summary).toContainText(`Invalid name for ${operation} request`);
    }

    await profile.evaluate((element) => DRN.Problem.clear({ element, operation: 'first' }));
    await expect(summary).toContainText('Invalid name for second request');
    await expect(name).toHaveAttribute('aria-invalid', 'true');
    await expect(name).toHaveAccessibleDescription(
        'Choose a public display name. Existing validation hint Invalid name for second request',
    );

    await profile.evaluate((element) => DRN.Problem.clear({ element, operation: 'second' }));
    await expect(summary).toHaveCount(0);
    await expect(name).toHaveAttribute('aria-invalid', 'false');
    await expect(name).toHaveAttribute('aria-describedby', 'name-help native-validation');
});

for (const { scenario, status, contentType, header, permitted } of [
    { scenario: 'explicit permission', status: 422, contentType: 'text/html', header: 'true', permitted: true },
    { scenario: 'no permission', status: 422, contentType: 'text/html', header: '', permitted: false },
    { scenario: 'explicit denial', status: 422, contentType: 'text/html', header: 'false', permitted: false },
    { scenario: 'wrong status', status: 400, contentType: 'text/html', header: 'true', permitted: false },
    { scenario: 'plain text', status: 422, contentType: 'text/plain', header: 'true', permitted: false },
]) {
    test(`HTML validation ${permitted ? 'swaps' : 'blocks'} the response with ${scenario}`, async ({ page }) => {
        const message = 'Correct the profile name.';
        await page.route('**/operations/profile', (route) =>
            route.fulfill({
                status,
                contentType,
                headers: header ? { 'X-DRN-Validation': header } : {},
                body: `<p class="text-danger">${message}</p>`,
            }),
        );
        const { name, summary, save } = profileForm(page);
        await name.fill('My unsaved name');
        await save.click();
        await expect(page.locator('html')).toHaveAttribute('data-completed-requests', '1');

        await expect(name).toHaveValue('My unsaved name');
        await expect(name).toHaveAttribute('aria-invalid', 'false');
        await expect(name).toHaveAttribute('aria-describedby', 'name-help native-validation');
        await expect(page.locator('#native-validation')).toHaveText('Existing validation hint');
        await expect(summary).toHaveCount(0);
        if (permitted) {
            await expect(page.locator('.toast')).toHaveCount(0);
            await expect(page.locator('#profile-result')).toHaveText(message);
            await expect(notificationButton(page)).toBeVisible();
            await expect(page.locator('[data-notification-count]')).toBeHidden();
        } else {
            await expect(page.locator('#profile-result')).toBeEmpty();
            await expect(page.locator('.toast-body')).toHaveText('The request could not be completed.');
            await expect(notificationButton(page, 1)).toBeVisible();
        }
    });
}
