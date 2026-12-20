import { expect, test, type Page } from '@playwright/test';
import { loadFixture, notificationButton, openNotifications } from './fixturePage.ts';

test.beforeEach(({ page }) => loadFixture(page));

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
    await list.locator('li').evaluate((item, label) => {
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
    await page.getByLabel('Unsubmitted draft').hover();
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
    await page.getByRole('button', { name: 'Support', exact: true }).focus();
    await page.keyboard.press('Tab');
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
    await page.getByLabel('Unsubmitted draft').click();
    await expect(details).toBeHidden();
});

test('the raw notification trigger uses the action button layout', async ({ page }) => {
    const bell = notificationButton(page);
    await expect(bell).toHaveCSS('display', 'flex');
    await expect(bell).not.toHaveAttribute('class', /@/);
    await expect(bell).toHaveAttribute('aria-controls', 'offCanvasSidebarActionCanvasNotifications');
});

test.describe('touch status controls', () => {
    test.use({ hasTouch: true, viewport: { width: 320, height: 480 } });

    test('activation without prior hover or focus opens the status label', async ({ page }) => {
        const status = statusButton(page);
        await status.evaluate((button) => (button as HTMLElement).click());
        await expect(status).toBeFocused();
        await expect(page.getByRole('tooltip')).toHaveText('Development environment');
        await page.getByLabel('Unsubmitted draft').tap();
        await expect(page.getByRole('tooltip')).toHaveCount(0);
    });

    test('tapping a status icon reveals its label and tapping away dismisses it', async ({ page }) => {
        const status = statusButton(page);
        const details = page.getByRole('tooltip');
        await status.tap();
        await expect(details).toHaveText('Development environment');
        await expect(details).toBeInViewport({ ratio: 1 });
        await page.getByLabel('Unsubmitted draft').tap();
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
    await expect(page.locator('#messages-badge')).toHaveClass(/text-bg-danger/);
    await expect(messages).toHaveAccessibleDescription('9+ unread messages');
    await panel.getByRole('button', { name: 'Close Messages', exact: true }).click();
    await expect(panel).toBeHidden();
    await expect(messages).toBeFocused();
    await expect(messages).not.toHaveClass(/text-bg-warning/);
    await loadFixture(page, 'reload');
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
    await page.locator('[data-notification-context]').evaluate((marker) => {
        marker.dataset.notificationOwner = 'account-b';
        document.dispatchEvent(new Event('htmx:load'));
    });
    await expect(messages).toHaveClass(/text-bg-warning/);
});

test('overlapping acknowledgments of different panels preserve both updates', async ({ page, context }) => {
    const other = await context.newPage();
    await loadFixture(other);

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
        await loadFixture(tab, 'reload');
        await expectPanelsAcknowledged(tab);
    }
    await other.close();
});

test('legacy attendance survives migration and failed writes remain acknowledged locally', async ({ page }) => {
    await page.evaluate(() =>
        localStorage.setItem(
            'drn.actionbar.v2:["/","account-a"]',
            JSON.stringify({ owner: 'account-a', entries: [['#messages-panel', '9+']] }),
        ),
    );
    await loadFixture(page, 'reload');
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
    await loadFixture(page, 'reload');
    await expect(page.getByRole('button', { name: 'Support', exact: true })).toHaveClass(/text-bg-warning/);
    await expect(page.getByRole('button', { name: 'Messages', exact: true })).not.toHaveClass(/text-bg-warning/);
});

test('new and existing tabs share actionbar attendance and unseen notifications', async ({ page, context }) => {
    await acknowledgePanel(page, 'Messages');
    await page.getByRole('button', { name: 'Close Messages', exact: true }).click();
    await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Shared report ready' }));

    const other = await context.newPage();
    await loadFixture(other);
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
    await other.close();
});
