import { expect, type Page } from '@playwright/test';

export async function loadFixture(page: Page, navigation: 'open' | 'reload' = 'open') {
    if (navigation === 'reload') await page.reload();
    else await page.goto('/');
    await expect(page.locator('html')).toHaveAttribute('data-fixture-ready', 'true');
}

export function notificationButton(page: Page, unseen = 0) {
    const name = unseen ? `Notifications, ${unseen} unseen` : 'Notifications';
    return page.getByRole('button', { name, exact: true });
}

export async function openNotifications(page: Page, unseen: number) {
    await notificationButton(page, unseen).click();
    const panel = page.getByRole('dialog', { name: 'Notifications', exact: true });
    // The focus trap and the app's seen state take effect after the opening transition.
    await expect(panel).toBeVisible();
    await expect(panel).toHaveClass(/\bshow\b/);
    return panel;
}
