import { test, expect } from '@playwright/test';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('../../../../DRN.Framework.Hosting/wwwroot/js/error-page.js', import.meta.url));
const stylesheet = fileURLToPath(
    new URL('../../../../DRN.Framework.Hosting/wwwroot/css/error-page.css', import.meta.url),
);

test('Enter and Space toggle one frame once and preserve the other frame', async ({ page }) => {
    await page.setContent(`
        <div id="stackpage" class="page">
            <ul>
                <li id="frame1" class="frame">
                    <button type="button" class="expandCollapseButton" aria-expanded="false" aria-label="Toggle source code context">+</button>
                    <div class="source"><ol class="collapsible" hidden><li><span>First context</span></li></ol></div>
                </li>
                <li id="frame2" class="frame">
                    <button type="button" class="expandCollapseButton" aria-expanded="false" aria-label="Toggle source code context">+</button>
                    <div class="source"><ol class="collapsible" hidden><li><span>Second context</span></li></ol></div>
                </li>
            </ul>
        </div>`);
    await page.addStyleTag({ path: stylesheet });
    await page.addScriptTag({ path: script });
    const toggle = page.locator('#frame2 button');
    await expect(page.getByText('Second context')).toBeHidden();
    await toggle.focus();
    await page.keyboard.press('Enter');
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await expect(toggle).toHaveText('-');
    await expect(page.getByText('Second context')).toBeVisible();
    await expect(page.getByText('First context')).toBeHidden();
    await page.keyboard.press('Space');
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await expect(toggle).toHaveText('+');
    await expect(page.getByText('Second context')).toBeHidden();
});

test('keyboard activation switches panels and toggles raw exception details', async ({ page }) => {
    await page.setContent(`
        <ul id="header">
            <li><button type="button" aria-controls="stackpage" aria-pressed="true">Stack Frames</button></li>
            <li><button type="button" aria-controls="logpage" aria-pressed="false">Logs</button></li>
        </ul>
        <div id="stackpage" class="page">
            <button type="button" class="showRawException" data-exceptionDetailId="exceptionDetail0"
                    aria-controls="exceptionDetail0" aria-expanded="false">Show exception details</button>
            <div id="exceptionDetail0" class="rawExceptionDetails" hidden><pre>Raw stack trace</pre></div>
        </div>
        <div id="logpage" class="page" hidden>Request logs</div>`);
    await page.addStyleTag({ path: stylesheet });
    await page.addScriptTag({ path: script });

    const stack = page.getByRole('button', { name: 'Stack Frames' });
    const logs = page.getByRole('button', { name: 'Logs' });
    const showDetails = page.getByRole('button', { name: 'Show exception details' });
    const details = page.locator('#exceptionDetail0');
    const logPanel = page.locator('#logpage');

    await expect(showDetails).toBeVisible();
    await expect(details).toBeHidden();
    await expect(logPanel).toBeHidden();

    await logs.press('Enter');
    await expect(logs).toHaveAttribute('aria-pressed', 'true');
    await expect(stack).toHaveAttribute('aria-pressed', 'false');
    await expect(logPanel).toBeVisible();
    await expect(page.locator('#stackpage')).toBeHidden();

    await stack.press('Space');
    await expect(stack).toHaveAttribute('aria-pressed', 'true');
    await expect(logs).toHaveAttribute('aria-pressed', 'false');
    await expect(logPanel).toBeHidden();
    await expect(showDetails).toBeVisible();
    await expect(details).toBeHidden();

    await showDetails.press('Enter');
    await expect(details).toBeVisible();
    await expect(showDetails).toHaveAttribute('aria-expanded', 'true');
    await showDetails.press('Space');
    await expect(details).toBeHidden();
    await expect(showDetails).toHaveAttribute('aria-expanded', 'false');
});
