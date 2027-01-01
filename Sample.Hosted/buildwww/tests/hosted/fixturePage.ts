import { expect, type Page, type Request } from '@playwright/test';
import assert from 'node:assert/strict';
import { visit } from './pageChecks.ts';

export function clientReport(request: Request | undefined) {
    assert.ok(request, 'Expected a client error report');
    let payload: unknown;
    try {
        payload = request.postDataJSON();
    } catch {
        // Playwright includes the submitted body in its JSON parse error.
        throw new Error('Invalid client report JSON');
    }
    assert.ok(payload && typeof payload === 'object');
    assert.ok('message' in payload && typeof payload.message === 'string');
    assert.ok('clientErrorId' in payload && typeof payload.clientErrorId === 'string');
    const { message, clientErrorId } = payload;
    assert.ok(/^[a-f0-9]{32}$/.test(clientErrorId), 'Invalid client error reference');
    return { message, clientErrorId };
}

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

export async function reloadWithHistory(page: Page) {
    // The badge updates synchronously, but navigating can cancel a pending Web Lock write.
    const entries = await page.evaluate(() => DRN.Notifications.list().filter((entry) => entry.persist));
    await expect
        .poll(() =>
            page.evaluate(() => {
                const app = document.querySelector<HTMLElement>('[data-notification-context]')!.dataset.notificationApp;
                const saved: unknown = JSON.parse(localStorage.getItem(`drn.notifications.v1:${app}`) ?? 'null');
                return saved && typeof saved === 'object' && 'entries' in saved ? saved.entries : undefined;
            }),
        )
        .toEqual(entries);
    await reloadShell(page);
    expect(await page.evaluate(() => DRN.Notifications.list())).toEqual(entries);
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
