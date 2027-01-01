import { complete, expect, test } from './hosted.ts';
import { openHtmx, notificationButton, openNotifications } from './fixturePage.ts';

test.use({ session: 'user' });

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
