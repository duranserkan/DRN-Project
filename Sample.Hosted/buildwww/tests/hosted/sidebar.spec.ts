import type { Page } from '@playwright/test';
import { test, expect, complete } from './hosted.ts';
import { openTab, startCoverage } from './browserCoverage.ts';
import {
    changeNotificationOwner,
    openHome,
    reloadShell,
    reloadWithHistory,
    notificationButton,
    openNotifications,
} from './fixturePage.ts';
import { followBoostedLink, phoneViewport } from './pageChecks.ts';

test.use({ session: 'user' });
test.beforeEach(({ page }) => openHome(page));

function statusButton(page: Page) {
    return page.getByRole('button', { name: 'Development environment', exact: true });
}

async function acknowledgePanel(page: Page, name: 'Messages' | 'Support') {
    const button = page.getByRole('button', { name, exact: true });
    await expect(button).toHaveClass(/text-bg-warning/);
    await button.click();
    await expect(button).not.toHaveClass(/text-bg-warning/);
}

async function expectPanelsAcknowledged(page: Page) {
    for (const name of ['Messages', 'Support'])
        await expect(page.getByRole('button', { name, exact: true })).not.toHaveClass(/text-bg-warning/);
}

test('sidebar labels remain hoverable and Escape dismisses without moving the pointer', async ({ page }) => {
    const messages = page.getByRole('button', { name: 'Messages', exact: true });
    await messages.hover();
    const tooltip = page.getByRole('tooltip');
    await expect(tooltip).toHaveText('Messages');
    await tooltip.hover();
    await expect(tooltip).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(tooltip).toHaveCount(0);
    await expect(messages).toHaveAccessibleDescription('9+ unread messages');
});

test('long status labels fit and scroll mid-toolbar after resizing', async ({ page }) => {
    const list = page.getByRole('list', { name: 'Development status' });
    const label = 'Prototyping enabled. ' + 'PrototypeModel'.repeat(200);
    const environment = list.getByRole('listitem').filter({ has: statusButton(page) });
    await environment.evaluate((item, label) => {
        const replacement = item.cloneNode(true) as HTMLElement;
        replacement.dataset.bsTitle = label;
        replacement.querySelector('button')!.setAttribute('aria-label', label);
        // Fill both sides so the trigger can scroll to the middle of a phone viewport.
        const neighbors = () => Array.from({ length: 5 }, () => item.cloneNode(true));
        item.replaceWith(...neighbors(), replacement, ...neighbors());
        window.onmount();
    }, label);
    const trigger = list.getByRole('button', { name: label });
    await trigger.focus();
    const details = list.getByRole('tooltip');
    await expect(details).toHaveText(label);
    await page.setViewportSize({ width: 320, height: 360 });
    await trigger.evaluate((button) => button.scrollIntoView({ inline: 'center', block: 'nearest' }));
    await expect(trigger).toBeInViewport({ ratio: 1 });
    const offset = await trigger.evaluate((button) => {
        const { left, width } = button.getBoundingClientRect();
        return left + width / 2 - window.innerWidth / 2;
    });
    expect(Math.abs(offset)).toBeLessThan(2);
    await expect(details).toBeInViewport({ ratio: 1 });
    const text = details.locator('.tooltip-inner');
    await expect.poll(() => text.evaluate((node) => node.scrollWidth - node.clientWidth)).toBe(0);
    await text.hover();
    await page.mouse.wheel(0, 300);
    await expect.poll(() => text.evaluate((node) => node.scrollTop)).toBeGreaterThan(0);
    await page.keyboard.press('Escape');
    await expect(details).toBeHidden();
    await expect(trigger).toBeFocused();
});

test('status labels use one hoverable tooltip without a native title', async ({ page }) => {
    const status = statusButton(page);
    const details = page.getByRole('tooltip');
    await expect(status).not.toHaveAttribute('title');
    await status.hover();
    await expect(details).toHaveText('Development environment');
    await expect(details).toBeInViewport({ ratio: 1 });
    await expect(details).toHaveCSS('overflow-x', 'visible');
    const text = details.locator('.tooltip-inner');
    await expect.poll(() => text.evaluate((node) => node.scrollHeight - node.clientHeight)).toBe(0);
    await details.hover();
    await expect(details).toBeVisible();
    await page.getByRole('heading', { name: 'Examples', exact: true }).hover();
    await expect(details).toBeHidden();
    await status.hover();
    await expect(details).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(details).toBeHidden();
});

test('status labels open on keyboard focus and dismiss without losing focus', async ({ page }) => {
    const status = statusButton(page);
    const details = page.getByRole('list', { name: 'Development status' }).getByRole('tooltip');
    await expect(details).toBeHidden();
    const actions = page.getByRole('navigation', { name: 'Sidebar actions' });
    await actions.getByRole('button', { name: 'Support', exact: true }).focus();
    const tools = page.getByRole('complementary', { name: 'Tools' });
    const limit = await tools.getByRole('button').count();
    for (let i = 0; i < limit; i++) {
        await page.keyboard.press('Tab');
        if (await status.evaluate((button) => button === document.activeElement)) break;
    }
    await expect(status).toBeFocused();
    await expect(status).not.toHaveCSS('box-shadow', 'none');
    await expect(details).toHaveText('Development environment');
    await page.keyboard.press('Escape');
    await expect(details).toBeHidden();
    await expect(status).toBeFocused();
    for (const key of ['Enter', 'Space']) {
        await page.keyboard.press(key);
        await expect(details).toHaveText('Development environment');
        await page.keyboard.press('Escape');
        await expect(details).toBeHidden();
        await expect(status).toBeFocused();
    }
    await page.keyboard.press('Shift+Tab');
    await page.keyboard.press('Tab');
    await expect(details).toHaveText('Development environment');
    await page.getByRole('heading', { name: 'Examples', exact: true }).click();
    await expect(details).toBeHidden();
});

test('sidebar action panels link to the permitted destinations and return focus', async ({ page, context }) => {
    const actions = page.getByRole('navigation', { name: 'Sidebar actions' });
    await expect(actions.getByRole('button')).toHaveCount(7);
    for (const name of ['Documentation', 'Download', 'Upload', 'Service Status', 'Support']) {
        const button = actions.getByRole('button', { name, exact: true });
        await button.press('Enter');
        const title = name === 'Support' ? 'Support 1 unread support response' : name;
        const panel = page.getByRole('dialog', { name: title, exact: true });
        await expect(panel).toHaveClass(/\bshow\b/);
        await expect(panel).toHaveId((await button.getAttribute('aria-controls'))!);
        if (name === 'Documentation') {
            await expect(panel.getByRole('link', { name: 'Edit your profile' })).toHaveAttribute(
                'href',
                /\/User\/Profile\/Edit$/,
            );
            await expect(panel.getByRole('link', { name: 'replace recovery codes' })).toHaveAttribute(
                'href',
                /\/User\/Management\/EnableAuthenticator$/,
            );
            const link = panel.getByRole('link', { name: /Open Swagger/ });
            await expect(link).toHaveAttribute('target', '_blank');
            // The UI redirects its document request to the generated, versioned URL.
            const [swagger, document] = await Promise.all([
                context.waitForEvent('page'),
                context.waitForEvent('response', (item) =>
                    Boolean(item.request().redirectedFrom()?.url().endsWith('/openapi-document.json')),
                ),
                link.click(),
            ]);
            await startCoverage(swagger);
            expect(document.frame() === swagger.mainFrame()).toBe(true);
            expect(new URL(document.url()).origin).toBe(new URL(page.url()).origin);
            expect(document.status()).toBe(200);
            const operation = swagger.getByRole('button').filter({ hasText: '/Api/Diagnostics/WeatherForecast/Nexus' });
            await expect(operation).toBeVisible();
            await expect(operation).toContainText('GET');
            await page.bringToFront();
        } else if (name === 'Download' || name === 'Upload') {
            const label = name === 'Download' ? 'View profile picture' : 'Change profile picture';
            const link = panel.getByRole('link', { name: label });
            await expect(link).toHaveAttribute('href', /\/User\/Profile\/Picture$/);
            await expect(link).toHaveAttribute('hx-boost', 'false');
        } else {
            const heading = name === 'Support' ? 'Get help with an error' : 'Check service availability';
            await expect(panel.getByRole('heading', { name: heading })).toBeVisible();
        }
        await page.keyboard.press('Escape');
        await expect(panel).toBeHidden();
        await expect(button).toBeFocused();
    }
});

test('boosted navigation releases the previously opened action panel', async ({ page }) => {
    await page.getByRole('button', { name: 'Documentation', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Documentation', exact: true });
    await expect(dialog).toHaveClass(/\bshow\b/);
    await using previous = await dialog.elementHandle();
    expect(await previous.evaluate((node) => !!bootstrap.Offcanvas.getInstance(node))).toBe(true);
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await followBoostedLink(page, page.getByRole('contentinfo').getByRole('link', { name: 'Privacy', exact: true }));
    await expect.poll(() => previous.evaluate((node) => bootstrap.Offcanvas.getInstance(node) === null)).toBe(true);
    await expect(page.getByRole('heading', { name: 'Privacy', level: 1 })).toBeFocused();
});

test.describe('touch status controls', () => {
    test.use({ hasTouch: true, viewport: phoneViewport });

    test('activation without prior hover or focus opens the status label', async ({ page }) => {
        const status = statusButton(page);
        await status.evaluate((button) => (button as HTMLElement).click());
        await expect(status).toBeFocused();
        await expect(page.getByRole('tooltip')).toHaveText('Development environment');
        await page.getByRole('heading', { name: 'Examples', exact: true }).tap();
        await expect(page.getByRole('tooltip')).toHaveCount(0);
    });

    test('tapping a status icon reveals its label and tapping away dismisses it', async ({ page }) => {
        const status = statusButton(page);
        const details = page.getByRole('tooltip');
        await status.tap();
        await expect(details).toHaveText('Development environment');
        await expect(details).toBeInViewport({ ratio: 1 });
        await page.getByRole('heading', { name: 'Examples', exact: true }).tap();
        await expect(details).toBeHidden();
    });
});

test('opening an action panel clears only its highlight and preserves its count', async ({ page }) => {
    await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Report ready' }));
    const notifications = notificationButton(page, 1);
    const messages = page.getByRole('button', { name: 'Messages', exact: true });
    await expect(messages).toHaveAccessibleDescription('9+ unread messages');
    await expect(page.getByRole('button', { name: 'Support', exact: true })).toHaveAccessibleDescription(
        '1 unread support response',
    );
    await acknowledgePanel(page, 'Messages');
    const panel = page.getByRole('dialog', { name: 'Messages 9+ unread messages', exact: true });
    await expect(panel).toBeVisible();
    await expect(panel).toHaveId((await messages.getAttribute('aria-controls'))!);
    await expect(notifications).toHaveClass(/text-bg-warning/);
    await expect(messages.locator('[data-actionbar-count]')).toHaveText('9+');
    const badge = await messages.getAttribute('aria-describedby');
    await expect(messages.locator(`[id="${badge}"]`)).toHaveClass(/text-bg-danger/);
    await expect(messages).toHaveAccessibleDescription('9+ unread messages');
    await panel.getByRole('button', { name: 'Close Messages', exact: true }).click();
    await expect(panel).toBeHidden();
    await expect(messages).toBeFocused();
    await expect(messages).not.toHaveClass(/text-bg-warning/);
    await reloadWithHistory(page);
    await expect(messages).not.toHaveClass(/text-bg-warning/);
    await expect(messages.locator('[data-actionbar-count]')).toHaveText('9+');

    // A new activity version must re-highlight even when a capped count stays at 9+.
    await messages.evaluate((control) => {
        control.dataset.actionbarAttentionVersion = 'new-message';
        document.dispatchEvent(new Event('htmx:load'));
    });
    await acknowledgePanel(page, 'Messages');
    await expect(panel).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(panel).toBeHidden();
    await expect(messages).toBeFocused();

    const history = await openNotifications(page, 1);
    await expect(history).toContainText('Report ready');
    await history.getByRole('button', { name: 'Clear all' }).click();
    const undo = history.getByRole('button', { name: 'Undo' });
    await expect(undo).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(history).toBeHidden();
    await page.evaluate(() => DRN.Notifications.publish({ message: 'Another report ready' }));
    await expect(notifications).toBeVisible();
    const count = page.locator('[data-notification-count]');
    await expect(count).toBeVisible();
    await expect(count).toHaveText('1');
    const undoRegion = page.locator('[data-notification-undo-region]');
    await expect(undoRegion).toHaveJSProperty('hidden', false);

    await changeNotificationOwner(page);
    await expect(messages).toHaveClass(/text-bg-warning/);
    await expect(undoRegion).toHaveJSProperty('hidden', true);
    await expect(count).toBeHidden();
    await openNotifications(page, 0);
    await expect(undo).toBeHidden();
    await expect(history.getByRole('list', { name: 'Notification history' })).toBeEmpty();
    complete('sidebar');
});

test('overlapping acknowledgments of different panels preserve both updates', async ({ page, context }) => {
    const other = await openTab(context);
    await openHome(other);

    // Both handlers read the same snapshot, reproducing the lost-update interleaving deterministically.
    for (const tab of [page, other]) {
        await tab.evaluate(() => {
            // oxlint-disable-next-line typescript/unbound-method -- The wrappers forward their receiver with .call().
            const { getItem, setItem } = Storage.prototype;
            const snapshot = new Map(Object.keys(localStorage).map((key) => [key, localStorage.getItem(key)]));
            Storage.prototype.getItem = function (key) {
                return this === localStorage && key.startsWith('drn.actionbar.')
                    ? (snapshot.get(key) ?? null)
                    : getItem.call(this, key);
            };
            Storage.prototype.setItem = function (key, value) {
                if (this === localStorage && key.startsWith('drn.actionbar.')) {
                    Storage.prototype.getItem = getItem;
                    Storage.prototype.setItem = setItem;
                }
                return setItem.call(this, key, value);
            };
        });
    }
    await acknowledgePanel(page, 'Messages');
    await acknowledgePanel(other, 'Support');

    for (const tab of [page, other]) {
        await tab.evaluate(() => document.dispatchEvent(new Event('htmx:load')));
        await expectPanelsAcknowledged(tab);
        await reloadShell(tab);
        await expectPanelsAcknowledged(tab);
    }
});

test('legacy attendance survives migration and failed writes remain acknowledged locally', async ({ page }) => {
    await page.getByRole('button', { name: 'Messages', exact: true }).evaluate((control) => {
        const marker = document.querySelector<HTMLElement>('[data-notification-context]')!;
        const { notificationApp, notificationOwner } = marker.dataset;
        const target = control.getAttribute('data-bs-target');
        localStorage.setItem(
            `drn.actionbar.v2:${JSON.stringify([notificationApp, notificationOwner])}`,
            JSON.stringify({ owner: notificationOwner, entries: [[target, '9+']] }),
        );
    });
    await reloadShell(page);
    await expect(page.getByRole('button', { name: 'Messages', exact: true })).not.toHaveClass(/text-bg-warning/);
    await page.evaluate(() => {
        // oxlint-disable-next-line typescript/unbound-method -- The wrapper forwards its receiver with .call().
        const setItem = Storage.prototype.setItem;
        Storage.prototype.setItem = function (key, value) {
            if (this === localStorage && key.startsWith('drn.actionbar.'))
                throw new DOMException('Quota exceeded', 'QuotaExceededError');
            return setItem.call(this, key, value);
        };
    });
    await acknowledgePanel(page, 'Support');
    await page.evaluate(() => document.dispatchEvent(new Event('htmx:load')));
    await expectPanelsAcknowledged(page);
    await reloadShell(page);
    await expect(page.getByRole('button', { name: 'Support', exact: true })).toHaveClass(/text-bg-warning/);
    await expect(page.getByRole('button', { name: 'Messages', exact: true })).not.toHaveClass(/text-bg-warning/);
});

test('new and existing tabs share actionbar attendance and unseen notifications', async ({ page, context }) => {
    await acknowledgePanel(page, 'Messages');
    await page.getByRole('button', { name: 'Close Messages', exact: true }).click();
    await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Shared report ready' }));

    const other = await openTab(context);
    await openHome(other);
    await expect(other.getByRole('button', { name: 'Messages', exact: true })).not.toHaveClass(/text-bg-warning/);
    await expect(other.getByRole('button', { name: 'Messages', exact: true })).toHaveAccessibleDescription(
        '9+ unread messages',
    );
    await openNotifications(other, 1);
    await expect(page.locator('[data-notification-count]')).toBeHidden();
    await expect(notificationButton(page)).not.toHaveClass(/text-bg-warning/);
    await expect(other.locator('[data-notification-count]')).toBeHidden();

    await other.evaluate(() => window.DRN.Notifications.publish({ message: 'New shared activity' }));
    await expect(notificationButton(page, 1)).toHaveClass(/text-bg-warning/);
    await expect(page.locator('.toast')).toHaveCount(0);
    await other.evaluate(() => window.DRN.Notifications.clear());
    await expect(page.locator('[data-notification-count]')).toBeHidden();

    // An already-open tab also receives attendance updates for the same activity revision.
    for (const tab of [page, other]) {
        await tab.getByRole('button', { name: 'Messages', exact: true }).evaluate((control) => {
            control.dataset.actionbarAttentionVersion = 'next-revision';
            document.dispatchEvent(new Event('htmx:load'));
        });
    }
    await expect(other.getByRole('button', { name: 'Messages', exact: true })).toHaveClass(/text-bg-warning/);
    await acknowledgePanel(page, 'Messages');
    await expect(other.getByRole('button', { name: 'Messages', exact: true })).not.toHaveClass(/text-bg-warning/);
});
