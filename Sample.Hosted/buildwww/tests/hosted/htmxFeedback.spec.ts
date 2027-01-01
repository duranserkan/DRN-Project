import { complete, expect, test } from './hosted.ts';
import { changeNotificationOwner, openHome, openHtmx, notificationButton, openNotifications } from './fixturePage.ts';

test.use({ session: 'user' });

test('switching accounts clears the previous account’s unread count and pending Undo', async ({ page }) => {
    await openHome(page);
    await page.evaluate(() => DRN.Notifications.publish({ message: 'Account A feedback' }));
    const panel = await openNotifications(page, 1);
    await expect(panel).toContainText('Account A feedback');
    await panel.getByRole('button', { name: 'Clear all' }).click();
    const undo = panel.getByRole('button', { name: 'Undo' });
    await expect(undo).toBeVisible();
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();
    await page.evaluate(() => DRN.Notifications.publish({ message: 'New account A feedback' }));
    const count = page.locator('[data-notification-count]');
    await expect(notificationButton(page, 1)).toBeVisible();
    await expect(count).toBeVisible();
    await expect(count).toHaveText('1');
    const undoRegion = page.locator('[data-notification-undo-region]');
    await expect(undoRegion).toHaveJSProperty('hidden', false);
    await changeNotificationOwner(page);
    await expect(undoRegion).toHaveJSProperty('hidden', true);
    await expect(notificationButton(page)).toBeVisible();
    await expect(count).toBeHidden();
    await openNotifications(page, 0);
    await expect(undo).toBeHidden();
    await expect(panel).toContainText('No notifications.');
    await expect(panel.getByRole('list', { name: 'Notification history' })).toBeEmpty();
    complete('feedback-account-switch');
});

test('current account response feedback remains visible and is retained once', async ({ page }) => {
    await openHtmx(page);
    // Add a toast header to a real partial response without changing its markup.
    await page.route('./Test/Htmx?handler=Auto', async (route) => {
        const response = await route.fetch({ maxRedirects: 0 });
        const toast = { showToast: { type: 'success', message: 'Operation completed' } };
        await route.fulfill({ response, headers: { ...response.headers(), 'HX-Trigger': JSON.stringify(toast) } });
    });
    await page.getByRole('button', { name: 'Test POST with auto CSRF token', exact: true }).click();
    await expect(page.locator('#auto-post-result')).toContainText('Request successful');
    await expect(page.locator('.toast-body')).toHaveText('Operation completed');
    await expect(notificationButton(page, 1)).toBeVisible();
    const panel = await openNotifications(page, 1);
    await expect(panel.getByRole('list', { name: 'Notification history' })).toContainText('Operation completed');
    expect(await page.evaluate(() => DRN.Notifications.list().map((entry) => entry.message))).toEqual([
        'Operation completed',
    ]);
    complete('feedback-retention');
});
