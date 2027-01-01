import { expect, type Page } from '@playwright/test';
import { visit } from './pageChecks.ts';

export async function openHome(page: Page) {
    await visit(page, './Home', 'HTMX examples', 3);
    await page.waitForURL('./Home');
    await page.getByRole('navigation', { name: 'Sidebar actions' }).waitFor();
}

export async function openHtmx(page: Page) {
    await visit(page, './Test/Htmx', 'HTMX Test Cases');
    await page.waitForURL('./Test/Htmx');
}

export async function reloadShell(page: Page) {
    const url = page.url();
    const response = await page.reload();
    expect(response?.status()).toBe(200);
    expect(page.url() === url).toBe(true);
    await page.getByRole('navigation', { name: 'Sidebar actions' }).waitFor();
}

export function notificationButton(page: Page, unseen = 0) {
    const name = unseen ? `Notifications, ${unseen} unseen` : 'Notifications';
    return page.getByRole('button', { name, exact: true });
}

// Keep the rendered shell and its pending state in place while the HTMX owner changes.
export async function changeNotificationOwner(page: Page) {
    await page.locator('[data-notification-context]').evaluate((marker) => {
        marker.dataset.notificationOwner = 'account-b';
        document.dispatchEvent(new Event('htmx:load'));
    });
}

export async function openNotifications(page: Page, unseen: number) {
    await notificationButton(page, unseen).click();
    const panel = page.getByRole('dialog', { name: 'Notifications', exact: true });
    // The focus trap and the app's seen state take effect after the opening transition.
    await expect(panel).toBeVisible();
    await expect(panel).toHaveClass(/\bshow\b/);
    return panel;
}
