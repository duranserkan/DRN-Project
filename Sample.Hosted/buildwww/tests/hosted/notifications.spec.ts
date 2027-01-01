import type { Page, Request } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import assert from 'node:assert/strict';
import { test, expect, complete } from './hosted.ts';
import { openTab } from './browserCoverage.ts';
import {
    clientReport,
    openHome,
    openHtmx,
    reloadWithHistory,
    notificationButton,
    openNotifications,
} from './fixturePage.ts';

declare global {
    interface Window {
        notificationMarkupExecuted?: boolean;
        notificationLock: Promise<void>;
        releaseNotificationLock: () => void;
    }
}

test.use({ session: 'user' });
test.beforeEach(({ page }) => openHome(page));

const diagnosticLabels = ['Message:', 'Source:', 'Line:', 'column:', 'Page:', 'Stack:'];

async function captureClientReports(page: Page) {
    const reports: Request[] = [];
    await page.route('**/Api/Diagnostics/ClientError/Report', (route) => {
        reports.push(route.request());
        return route.fulfill({ status: 200, body: '' });
    });
    return reports;
}

test('a browser action failure shares its copyable reference with the backend report', async ({ page, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(page.url()).origin });
    const reports = await captureClientReports(page);
    const entry = await page.evaluate(() =>
        window.DRN.ErrorHandler.reportActionError(new Error('Private implementation detail'), {
            operation: 'Save profile',
            message: 'Could not save your profile.',
        }),
    );
    assert.ok(entry, 'Expected a notification for the failed action');
    await expect.poll(() => reports.length).toBe(1);
    const report = clientReport(reports[0]);
    expect(report.clientErrorId).toBe(entry.clientErrorId);
    await expect(page.locator('.toast-body')).toHaveText('Could not save your profile.');
    const panel = await openNotifications(page, 1);
    await expect(panel.locator('pre')).toHaveCount(0);
    const details = panel.locator('details');
    await expect(details).toHaveJSProperty('open', false);
    await details.getByText('Show details', { exact: true }).click();
    await expect(details).toHaveJSProperty('open', true);
    await expect(panel).toContainText(`Client error reference: ${entry.clientErrorId}`);
    await expect(panel).toContainText('Message: Private implementation detail');
    await expect(panel).toContainText('Stack:');
    await expect(panel.locator('pre strong')).toHaveText(diagnosticLabels);
    await panel.getByRole('button', { name: 'Copy reference', exact: true }).click();
    await expect(page.locator('#drn-notification-polite')).toContainText('Error reference copied.');
    const copied = await page.evaluate(
        async (id) => (await navigator.clipboard.readText()) === id,
        entry.clientErrorId,
    );
    expect(copied).toBe(true);
    await details.getByText('Hide details', { exact: true }).click();
    await expect(details).toHaveJSProperty('open', false);
    await expect(panel.locator('pre')).toBeHidden();
});

test('client error details render markup literally after history reload', async ({ page }) => {
    const detail =
        'Message: <img src=x onerror="window.notificationMarkupExecuted=true">\n' +
        'Source: <b>app.js</b>\nLine: 5, column: 17\nPage: https://sample.test/\n' +
        'Stack:\n    at onClick (<anonymous>:5:23)\nMessage: <script>not a label</script>';
    await page.evaluate(
        (detail) =>
            window.DRN.Notifications.publish({
                type: 'error',
                message: 'Browser failure',
                clientErrorId: 'a'.repeat(32),
                clientErrorDetails: detail,
            }),
        detail,
    );
    await reloadWithHistory(page);
    const panel = await openNotifications(page, 1);
    await panel.getByText('Show details', { exact: true }).click();
    await expect(panel.locator('pre')).toHaveJSProperty('textContent', detail);
    await expect(panel.locator('pre strong')).toHaveText(diagnosticLabels);
    await expect(panel.locator('pre')).toHaveCSS('white-space', 'pre-wrap');
    await expect(panel.locator('pre img, pre script, pre b')).toHaveCount(0);
    expect(await page.evaluate(() => window.notificationMarkupExecuted)).toBeUndefined();
});

for (const kind of ['error', 'unhandledrejection']) {
    test(`${kind} appears in notification history with a shared client reference`, async ({ page }) => {
        const reports = await captureClientReports(page);
        await page.evaluate((kind) => {
            if (kind === 'error') {
                setTimeout(() => {
                    throw new Error('Private global diagnostic');
                }, 0);
            } else {
                void Promise.reject(new Error('Private global diagnostic'));
            }
        }, kind);
        await expect.poll(() => reports.length).toBe(1);
        const report = clientReport(reports[0]);
        expect(report.message).toContain('Private global diagnostic');
        const panel = await openNotifications(page, 1);
        await expect(panel).toContainText('An unexpected error occurred');
        await panel.getByText('Show details', { exact: true }).click();
        await expect(panel).toContainText(`Client error reference: ${report.clientErrorId}`);
        await expect(panel.locator('pre')).toContainText(`Message: ${report.message}`);
        await expect(panel).toContainText('Stack:');
        await expect(page.locator('.toast')).toHaveCount(1);
        await expect(page.locator('.toast-body')).toHaveText(
            'A page encountered a problem. If you were completing an action, check its result before trying again.',
        );
        expect(await page.evaluate(() => window.DRN.Notifications.list())).toHaveLength(1);
    });
}

test('uncaught error floods keep three visible toasts and five unique history entries', async ({ page }) => {
    const reports = await captureClientReports(page);
    await page.evaluate(() => {
        for (let index = 0; index < 20; index++) {
            const failure = { message: `Private failure ${index}`, filename: 'test.js' };
            window.dispatchEvent(new ErrorEvent('error', failure));
            window.dispatchEvent(new ErrorEvent('error', failure));
        }
    });
    await expect.poll(() => reports.length).toBe(5);
    await expect(page.locator('.toast')).toHaveCount(3);
    const payloads = reports.map(clientReport);
    const expectedMessages = Array.from({ length: 5 }, (_, index) => `Private failure ${index}`);
    expect(payloads).toHaveLength(expectedMessages.length);
    expect(payloads.map((report) => report.message)).toEqual(expect.arrayContaining(expectedMessages));
    const ids = await page.evaluate(() => DRN.Notifications.list().map((entry) => entry.clientErrorId));
    expect(ids).toHaveLength(5);
    expect(new Set(ids).size).toBe(5);
    expect(payloads.map((report) => report.clientErrorId)).toEqual(expect.arrayContaining(ids));
    await expect(page.locator('.toast-container')).not.toContainText('Private failure');
});

test('toast bursts retain history without queuing excess presentation and recover after cooldown', async ({ page }) => {
    await page.clock.install();
    await page.evaluate(() => {
        for (let index = 0; index < 20; index++)
            window.DRN.Toast.show({ type: 'error', message: `Failure ${index}`, duration: 30000 });
    });
    await expect(page.locator('.toast-body')).toHaveText(['Failure 2', 'Failure 3', 'Failure 4']);
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toHaveLength(20);
    await page.clock.fastForward(10001);
    await expect(page.locator('.toast-body')).toHaveText(['Failure 2', 'Failure 3', 'Failure 4']);
    await page.evaluate(() => window.DRN.Toast.error('Later failure'));
    await expect(page.locator('.toast-body')).toHaveText(['Failure 3', 'Failure 4', 'Later failure']);
    const messages = Array.from({ length: 20 }, (_, index) => `Failure ${19 - index}`);
    expect(await page.evaluate(() => DRN.Notifications.list().map((entry) => entry.message))).toEqual([
        'Later failure',
        ...messages,
    ]);
    const bell = notificationButton(page, 21);
    await expect(bell).toBeVisible();
    await reloadWithHistory(page);
    await expect(bell).toBeVisible();
    await expect(page.locator('.toast')).toHaveCount(0);
});

test('closed notification panels defer list rendering while badges stay current', async ({ page }) => {
    const list = page.locator('#drn-notification-list');
    await page.evaluate(() => {
        window.DRN.Notifications.publish({ message: 'First feedback' });
        window.DRN.Notifications.publish({ message: 'Second feedback' });
    });
    await expect(notificationButton(page, 2)).toBeVisible();
    await expect(list).toBeEmpty();
    const panel = await openNotifications(page, 2);
    await expect(list.locator('[data-notification-group]')).toHaveCount(2);
    await expect(page.locator('[data-notification-count]')).toBeHidden();
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();

    await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Third feedback' }));
    await expect(notificationButton(page, 1)).toBeVisible();
    await expect(list.locator('[data-notification-group]')).toHaveCount(2);
    await openNotifications(page, 1);
    await expect(list.locator('[data-notification-group]')).toHaveCount(3);
    await expect(list).toContainText('Third feedback');
});

for (const hosted of [true, false]) {
    test(`notification panel stays above overlapping toasts, content host: ${hosted}`, async ({ page }) => {
        await page.setViewportSize({ width: 480, height: 800 });
        await page.evaluate((hosted) => {
            const host = document.querySelector('[data-toast-host]')!;
            if (!hosted) host.removeAttribute('data-toast-host');
            window.DRN.Toast.show({ type: 'error', message: 'Please try again.', duration: 30000 });
            bootstrap.Offcanvas.getOrCreateInstance(
                document.getElementById('offCanvasSidebarActionCanvasNotifications')!,
            ).show();
        }, hosted);
        const panel = page.getByRole('dialog', { name: 'Notifications', exact: true });
        await expect(panel).toBeVisible();
        await expect(panel).toHaveClass(/\bshow\b/);
        await expect(page.locator('[data-toast-host] .toast')).toHaveCount(hosted ? 1 : 0);
        await expect
            .poll(() =>
                page.evaluate(() => {
                    const panel = document.getElementById('offCanvasSidebarActionCanvasNotifications');
                    const toast = document.querySelector('.toast');
                    if (!toast || !panel) return false;
                    const panelRect = panel.getBoundingClientRect();
                    const toastRect = toast.getBoundingClientRect();
                    const left = Math.max(panelRect.left, toastRect.left);
                    const right = Math.min(panelRect.right, toastRect.right);
                    const top = Math.max(panelRect.top, toastRect.top);
                    const bottom = Math.min(panelRect.bottom, toastRect.bottom);
                    return (
                        right > left &&
                        bottom > top &&
                        panel.contains(document.elementFromPoint((left + right) / 2, (top + bottom) / 2))
                    );
                }),
            )
            .toBe(true);
        await panel.getByRole('searchbox', { name: 'Search notifications' }).fill('Please try again');
        await expect(panel.locator('#drn-notification-list')).toContainText('Please try again.');
        await panel.getByRole('button', { name: 'Close notifications' }).click();
        await expect(panel).toBeHidden();
        await expect(page.locator('.toast-body')).toHaveText('Please try again.');
        expect(await page.evaluate(() => window.DRN.Notifications.list().length)).toBe(1);
    });
}

test('competing tabs retain publications and dismissals queued behind a real Web Lock', async ({ page, context }) => {
    const other = await openTab(context);
    await openHome(other);
    const old = await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Dismiss this entry' }));
    await expect.poll(() => other.evaluate(() => window.DRN.Notifications.list().length)).toBe(1);

    // The lock is held before either tab mutates, forcing both to use the same saved snapshot.
    await page.evaluate(
        () =>
            new Promise<void>((resolve) => {
                const app = document.querySelector<HTMLElement>('[data-notification-context]')!.dataset.notificationApp;
                window.notificationLock = navigator.locks.request(
                    `drn.notifications.v1:${app}`,
                    () =>
                        new Promise<void>((release) => {
                            window.releaseNotificationLock = release;
                            resolve();
                        }),
                );
            }),
    );
    try {
        await page.evaluate((id) => window.DRN.Notifications.dismiss([id]), old!.id);
        await Promise.all([
            page.evaluate(() => window.DRN.Notifications.publish({ message: 'First tab addition' })),
            other.evaluate(() => window.DRN.Notifications.publish({ message: 'Second tab addition' })),
        ]);
    } finally {
        await page.evaluate(async () => {
            window.releaseNotificationLock();
            await window.notificationLock;
        });
    }
    const expected = ['First tab addition', 'Second tab addition'];
    for (const tab of [page, other]) {
        await expect
            .poll(() =>
                tab.evaluate(() =>
                    window.DRN.Notifications.list()
                        .map((entry) => entry.message)
                        .sort(),
                ),
            )
            .toEqual(expected);
    }
    await reloadWithHistory(page);
});

test('toasts retain notification metadata and deduplicate history by source identity', async ({ page }) => {
    const input = {
        type: 'error' as const,
        title: 'Save failed',
        message: 'Choose another name.',
        sourceId: 'save-profile:one',
        problemType: 'urn:sample:problem:duplicate-name',
        status: 409,
        requestId: 'profile-1',
        operation: 'Save profile',
        target: 'profile',
        persist: false,
    };
    const entries = await page.evaluate((input) => {
        window.DRN.Toast.show({ ...input, duration: 30_000 });
        window.DRN.Toast.show({ ...input, duration: 30_000 });
        return window.DRN.Notifications.list();
    }, input);

    expect(entries).toHaveLength(1);
    expect(entries[0]).toMatchObject(input);
    expect(entries[0]).not.toHaveProperty('duration');
    await expect(page.locator('.toast-body')).toHaveText([input.message, input.message]);
    await expect(notificationButton(page, 1)).toBeVisible();
    await reloadWithHistory(page);
    await expect(notificationButton(page)).toBeVisible();
});

for (const removal of ['timeout', 'close button', 'HTMX cleanup']) {
    test(`toast ${removal} preserves history and its persisted copy`, async ({ page }) => {
        if (removal === 'timeout') await page.clock.install();
        const entries = await page.evaluate((removal) => {
            window.DRN.Toast.show({ message: 'Export completed', duration: removal === 'timeout' ? 1000 : 30_000 });
            return window.DRN.Notifications.list();
        }, removal);
        expect(entries).toHaveLength(1);
        await expect(page.locator('.toast')).toBeVisible();

        if (removal === 'timeout') {
            await page.clock.fastForward(1000);
        } else if (removal === 'close button') {
            await page.locator('.toast').getByRole('button', { name: 'Close', exact: true }).click();
        } else if (removal === 'HTMX cleanup') {
            await page.evaluate(() =>
                document.dispatchEvent(
                    new CustomEvent('htmx:beforeCleanupElement', {
                        detail: { elt: document.querySelector('.toast-container') },
                    }),
                ),
            );
        }

        await expect(page.locator('.toast')).toHaveCount(0);
        expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual(entries);
        const bell = notificationButton(page, entries.length);
        await expect(bell).toBeVisible();
        await reloadWithHistory(page);
        await expect(bell).toBeVisible();
        await expect(page.locator('.toast')).toHaveCount(0);
    });
}

test('toast-only feedback and history-only notifications remain independent', async ({ page }) => {
    const entry = await page.evaluate(() => window.DRN.Notifications.publish({ message: 'Report ready' }));
    await expect(page.locator('.toast')).toHaveCount(0);
    await page.evaluate(() => window.DRN.Toast.show({ message: 'Copied', record: false, duration: 30_000 }));
    await expect(page.locator('.toast-body')).toHaveText('Copied');
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual([entry]);
    await page.locator('.toast').getByRole('button', { name: 'Close', exact: true }).click();
    await expect(page.locator('.toast')).toHaveCount(0);
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual([entry]);
    await reloadWithHistory(page);
    await expect(notificationButton(page, 1)).toBeVisible();
});

test('explicit history dismissal neither closes the toast nor gets undone by closing it', async ({ page }) => {
    await page.evaluate(() => {
        window.DRN.Toast.show({ message: 'Export completed', duration: 30_000 });
        const entry = window.DRN.Notifications.list()[0]!;
        window.DRN.Notifications.dismiss([entry.id]);
    });
    await expect(page.locator('.toast-body')).toHaveText('Export completed');
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual([]);
    await page.locator('.toast').getByRole('button', { name: 'Close', exact: true }).click();
    await expect(page.locator('.toast')).toHaveCount(0);
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual([]);
    await expect(notificationButton(page)).toBeVisible();
    await expect(page.locator('[data-notification-count]')).toBeHidden();
});

test('the bell stays visible and counts only unseen failures without a page banner', async ({ page }) => {
    await openHtmx(page);
    const clientReports = await captureClientReports(page);
    const message =
        'Please try again. If the problem continues, contact support and share the error details from Notifications.';
    const bell = notificationButton(page);
    const badge = page.locator('[data-notification-count]');
    await expect(bell).toBeVisible();
    await expect(badge).toBeHidden();
    const operation = page.getByRole('button', { name: 'Test POST with auto CSRF token', exact: true });
    await operation.click();
    const result = page.locator('#auto-post-result').getByRole('alert');
    await expect(result).toContainText('Request successful');
    await page.route('./Test/Htmx?handler=Auto', (route) =>
        route.fulfill({
            status: 400,
            contentType: 'application/problem+json',
            body: JSON.stringify({ title: 'Bad Request', requestId: 'request-one' }),
        }),
    );
    await operation.click();
    await expect(page.locator('.toast-body')).toHaveText(message);
    await expect(page.locator('#drn-problem-summary')).toBeHidden();
    await expect(page.locator('[data-drn-problem-summary]')).toHaveCount(0);
    await expect(result).toContainText('Request successful');
    await expect(operation).toBeFocused();
    await expect(badge).toHaveText('1');
    await expect(notificationButton(page, 1)).toHaveClass(/text-bg-warning/);
    await expect(badge).toHaveClass(/text-bg-danger/);
    const entries = await page.evaluate(() => window.DRN.Notifications.list());
    expect(entries).toHaveLength(1);
    expect(entries[0]).toMatchObject({ seen: false, status: 400, requestId: 'request-one' });
    expect(clientReports).toHaveLength(0);

    const panel = await openNotifications(page, 1);
    await expect(badge).toBeHidden();
    await expect(panel).toContainText(message);
    await expect(bell).not.toHaveClass(/text-bg-warning/);
    await panel.getByText('Show details', { exact: true }).click();
    await expect(panel).toContainText('Request reference: request-one');
    await expect(panel).toContainText('Share this reference with support so they can investigate the error.');
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toEqual([{ ...entries[0], seen: true }]);
    await panel.getByRole('button', { name: 'Close notifications' }).click();
    await expect(panel).toBeHidden();
    await expect(bell).toBeFocused();

    await reloadWithHistory(page);
    await expect(bell).toBeVisible();
    await expect(bell).not.toHaveClass(/text-bg-warning/);
    await expect(badge).toBeHidden();
    await operation.click();
    await expect(notificationButton(page, 1)).toBeVisible();
    expect(await page.evaluate(() => window.DRN.Notifications.list())).toHaveLength(2);
    expect(clientReports).toHaveLength(0);
});

test('keyboard Undo restores only the entries left after clearing a filtered result', async ({ page }) => {
    await page.evaluate(() => {
        DRN.Notifications.publish({ type: 'error', message: 'Export failed', requestId: 'target' });
        DRN.Notifications.publish({ type: 'error', message: 'Save failed', requestId: 'other' });
        DRN.Notifications.publish({ type: 'success', message: 'Export complete', requestId: 'target' });
    });
    const panel = await openNotifications(page, 3);
    const search = panel.getByRole('searchbox', { name: 'Search notifications' });
    const history = panel.getByRole('list', { name: 'Notification history' });
    const clearFiltered = panel.getByRole('button', { name: 'Clear filtered' });
    await panel.getByRole('button', { name: 'Errors (2)' }).press('Enter');
    await search.fill('target');
    await expect(history.getByRole('listitem')).toHaveCount(1);
    await expect(history).toContainText('Export failed');
    await clearFiltered.press('Enter');
    await expect(search).toBeFocused();
    await expect(clearFiltered).toBeDisabled();
    await expect(panel).toContainText('No matching notifications.');

    await search.clear();
    await panel.getByRole('button', { name: 'All (2)' }).press('Enter');
    await panel.getByRole('button', { name: 'Clear all' }).press('Enter');
    await expect(search).toBeFocused();
    await expect(history).toBeEmpty();
    await panel.getByRole('button', { name: 'Undo' }).press('Enter');
    await expect(search).toBeFocused();
    await expect(history.getByRole('listitem')).toHaveCount(2);
    await expect(history).toContainText('Save failed');
    await expect(history).toContainText('Export complete');
    await expect(history).not.toContainText('Export failed');
    await expect(notificationButton(page)).toBeVisible();
});

test('dismissing a group on the second page removes only its occurrences across reloads', async ({ page }) => {
    const messages = Array.from({ length: 50 }, (_, index) => `Report ${index}`);
    await page.evaluate((messages) => {
        for (const requestId of ['first', 'second']) DRN.Notifications.publish({ message: 'Save failed', requestId });
        for (const message of messages) DRN.Notifications.publish({ message });
    }, messages);
    const panel = await openNotifications(page, 52);
    const history = panel.getByRole('list', { name: 'Notification history' });
    const groups = history.getByRole('listitem');
    const more = panel.getByRole('button', { name: 'Load more', exact: true });
    const search = panel.getByRole('searchbox', { name: 'Search notifications' });
    await expect(groups).toHaveCount(50);
    await expect(history).not.toContainText('Save failed');
    await more.press('Enter');
    await expect(more).toBeHidden();
    await expect(search).toBeFocused();
    await expect(groups).toHaveCount(51);
    const failures = groups.filter({ hasText: 'Save failed' });
    await expect(failures).toContainText('2 occurrences');
    await failures.getByRole('button', { name: 'Dismiss group' }).press('Enter');
    await expect(search).toBeFocused();
    await expect(groups).toHaveCount(50);
    await expect(failures).toHaveCount(0);
    const remaining = await page.evaluate(() => DRN.Notifications.list().map((entry) => entry.message));
    expect(remaining).toEqual(messages.toReversed());
    await reloadWithHistory(page);
    await openNotifications(page, 0);
    await expect(groups).toHaveCount(50);
    await expect(failures).toHaveCount(0);
});

test('keyboard pagination keeps focus on the first new occurrence, including the final page', async ({ page }) => {
    await page.evaluate(() => {
        const now = Date.now();
        window.DRN.Notifications.restore(
            Array.from({ length: 101 }, (_, index) => ({
                id: `entry-${index}`,
                type: 'error',
                title: 'Save failed',
                message: '',
                seen: false,
                persist: true,
                clientErrorId: '',
                clientErrorDetails: '',
                sourceId: '',
                problemType: '',
                status: 0,
                operation: '',
                target: '',
                createdAt: now - index,
                requestId: `reference-${index}`,
            })),
        );
    });
    const panel = await openNotifications(page, 101);
    await panel.getByRole('searchbox', { name: 'Search notifications' }).click();
    const summary = panel.locator('summary').filter({ hasText: 'Show details' });
    await summary.focus();
    await summary.press('Enter');
    const rows = panel.locator('details[open]').getByRole('listitem');
    await expect(rows).toHaveCount(50);
    await expect(panel.locator('summary').filter({ hasText: 'Hide details' })).toBeFocused();
    const scan = await new AxeBuilder({ page }).include('#offCanvasSidebarActionCanvasNotifications').analyze();
    expect(scan.violations.map(({ id }) => id)).toEqual([]);

    const more = panel.getByRole('button', { name: 'Load more occurrences', exact: true });
    for (const firstNew of [50, 100]) {
        await expect(more).toBeVisible();
        await more.press('Enter');
        await expect(rows).toHaveCount(Math.min(firstNew + 50, 101));
        await expect(rows.nth(firstNew)).toBeFocused();
        await expect(rows.nth(firstNew)).toContainText(`Request reference: reference-${firstNew}`);
    }
    await expect(more).toHaveCount(0);
    complete('notifications');
});
