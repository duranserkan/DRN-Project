import { expect, type Page } from '@playwright/test';
import { documentFor, test } from './classicScripts.ts';

async function openDocument(page: Page, area: string, content: string) {
    const path = `/${area}-page`;
    await page.route(path, (route) =>
        route.fulfill({ contentType: 'text/html', body: documentFor(area, 'test-nonce', false, content) }),
    );
    await page.goto(path);
}

async function visit(page: Page, area: 'blank' | 'away') {
    const [result] = await Promise.all([
        page.waitForResponse(`/behavior-pages/${area}`),
        page.getByRole('link', { name: area === 'blank' ? 'Blank' : 'Away', exact: true }).click(),
    ]);
    expect(result.ok()).toBe(true);
    expect(result.request().headers()).toMatchObject({ 'hx-request': 'true', 'hx-boosted': 'true' });
    await expect(page.locator('main')).toHaveAttribute('data-page', area);
}

test('sidebar tooltips hide and recover around dropdowns, offcanvas panels and modals', async ({ page }) => {
    const content = `
        <div data-js-sidebar-tooltips="true">
            <aside>
                <div class="dropup" data-bs-toggle="tooltip" data-bs-title="Settings">
                    <button data-bs-toggle="dropdown">Settings</button>
                    <div class="dropdown-menu"><button class="dropdown-item">Profile</button></div>
                </div>
            </aside>
            <aside>
                <div data-bs-toggle="tooltip" data-bs-title="Messages">
                    <button data-bs-toggle="offcanvas" data-bs-target="#messages">Messages</button>
                </div>
                <div data-bs-toggle="tooltip" data-bs-title="Preview">
                    <button data-bs-toggle="modal" data-bs-target="#preview">Preview</button>
                </div>
            </aside>
        </div>
        <div class="modal" id="preview" tabindex="-1"><div class="modal-dialog"></div></div>
        <div class="offcanvas offcanvas-end" id="messages" tabindex="-1"></div>`;
    await openDocument(page, 'sidebar', content);
    const tooltip = page.getByRole('tooltip');
    const away = page.getByRole('link', { name: 'Away' });
    for (const [name, selector] of [
        ['Settings', '.dropdown-menu.show'],
        ['Messages', '.offcanvas.show'],
        ['Preview', '.modal.show'],
    ] as const) {
        const button = page.getByRole('button', { name });
        await button.focus();
        await expect(tooltip).toHaveText(name);
        await button.press('Escape');
        await expect(tooltip).toHaveCount(0);
        await expect(button).toBeFocused();
        await away.focus();
        await button.focus();
        await expect(tooltip).toHaveText(name);
        await button.press('Enter');
        await expect(page.locator(selector)).toHaveCount(1);
        await expect(tooltip).toHaveCount(0);

        // A delayed hover or focus event can request a tooltip on either side.
        await page.locator('[data-bs-toggle="tooltip"]').evaluateAll((triggers) => {
            for (const trigger of triggers) bootstrap.Tooltip.getInstance(trigger)?.show();
        });
        await expect(tooltip).toHaveCount(0);
        await page.keyboard.press('Escape');
        await expect(page.locator(selector)).toHaveCount(0);
        await away.focus();
        await expect(tooltip).toHaveCount(0);
        await button.hover();
        await expect(tooltip).toHaveText(name);
        await away.hover();
        await expect(tooltip).toHaveCount(0);
    }
});

test('boosted revisits dispose detached tooltip instances and restore keyboard dismissal', async ({ page }) => {
    const content = `<div data-js-sidebar-tooltips="true"><aside>
        <div data-bs-toggle="tooltip" data-bs-title="Account"><button>Account</button></div>
    </aside></div>`;
    await page.route('**/behavior-pages/away', (route) =>
        route.fulfill({ contentType: 'text/html', body: documentFor('away', 'away', true, content) }),
    );
    await page.goto('/behavior-pages/blank');
    for (let i = 0; i < 2; i++) {
        await visit(page, 'away');
        await using trigger = await page.locator('[data-bs-toggle="tooltip"]').elementHandle();
        await expect.poll(() => trigger.evaluate((node) => !!bootstrap.Tooltip.getInstance(node))).toBe(true);
        await page.getByRole('button', { name: 'Account' }).focus();
        await expect(page.getByRole('tooltip')).toHaveText('Account');
        await page.keyboard.press('Escape');
        await expect(page.getByRole('tooltip')).toHaveCount(0);
        await visit(page, 'blank');
        await expect.poll(() => trigger.evaluate((node) => bootstrap.Tooltip.getInstance(node) === null)).toBe(true);
    }
});

test('clearing a field error preserves invalidity while a related error remains', async ({ page }) => {
    const form = `<form>
        <input name="Document" type="file" aria-invalid="true" aria-describedby="hint document-error filename-error">
        <span id="hint">Choose a PDF.</span>
        <span id="document-error" data-valmsg-for="Document" class="field-validation-error">Invalid document.</span>
        <span id="filename-error" data-valmsg-for="FileName" class="field-validation-error">Invalid extension.</span>
        </form>`;
    await openDocument(page, 'related-errors', form);
    const field = page.locator('input[name="Document"]');
    const clearError = () => field.evaluate((input) => DRN.Validation!.removeError(input as HTMLInputElement));
    await clearError();
    await expect(page.locator('#document-error')).toBeEmpty();
    await expect(field).toHaveAttribute('aria-invalid', 'true');
    await expect(field).toHaveAccessibleDescription('Choose a PDF. Invalid extension.');

    await page.locator('#filename-error').evaluate((error) => error.remove());
    await clearError();
    await expect(field).toHaveAttribute('aria-invalid', 'false');
    await expect(field).toHaveAccessibleDescription('Choose a PDF.');
});

test('partial field swaps retain sibling validation and submit the current form once', async ({ page }) => {
    const field = (version: number) =>
        `<input aria-label="Name" name="Name" data-val="true" data-val-required="Name ${version} is required">
        <span data-valmsg-for="Name"></span>`;
    const form = `<form hx-boost="false" action="/validation-result" target="result">
        <div id="replace-field">${field(0)}</div><span id="persistent-message" data-valmsg-for="Name"></span>
        <input aria-label="City" name="City" data-val="true" data-val-required="City is required">
        <span data-valmsg-for="City"></span><button>Save</button></form><iframe name="result"></iframe>`;
    let version = 0;
    await page.route('**/validation-field', (route) =>
        route.fulfill({ contentType: 'text/html', body: field(++version) }),
    );
    await page.route('**/validation-result?*', (route) => route.fulfill({ contentType: 'text/html', body: 'Saved' }));
    await openDocument(page, 'validation', form);
    const profileForm = page.locator('form');
    await profileForm.evaluate((element) => {
        element.dataset.submissions = '0';
        element.addEventListener('formdata', () => {
            element.dataset.submissions = String(Number(element.dataset.submissions) + 1);
        });
    });
    const save = page.getByRole('button', { name: 'Save' });
    const name = page.getByRole('textbox', { name: 'Name' });
    const city = page.getByRole('textbox', { name: 'City' });
    const nameError = profileForm.locator('#replace-field [data-valmsg-for="Name"]');
    const persistent = profileForm.locator('#persistent-message');
    const cityError = profileForm.locator('[data-valmsg-for="City"]');
    for (const round of [1, 2]) {
        await using previousMessage = await nameError.elementHandle();
        await page.evaluate(() => window.htmx.ajax('get', '/validation-field', { target: '#replace-field' }));
        await city.fill('');
        await save.click();
        await expect(nameError).toHaveText(`Name ${round} is required`);
        await expect(persistent).toHaveText(`Name ${round} is required`);
        expect(await previousMessage.textContent()).toBe('');
        await expect(cityError).toHaveText('City is required');
        await expect(profileForm).toHaveAttribute('data-submissions', String(round - 1));

        // Validation moves focus after rendering the errors. Let it finish before typing.
        await expect(profileForm.locator('input:focus')).toHaveCount(1);
        await name.fill(`User ${round}`);
        await expect(name).toHaveValue(`User ${round}`);
        await city.fill('Ankara');
        // Clearing either inline error can move Save during the click.
        await expect(nameError).toBeEmpty();
        await expect(persistent).toBeEmpty();
        await expect(cityError).toBeEmpty();
        const [saved] = await Promise.all([page.waitForResponse('**/validation-result?*'), save.click()]);
        const fields = new URL(saved.url()).searchParams;
        expect(fields.getAll('Name')).toEqual([`User ${round}`]);
        expect(fields.getAll('City')).toEqual(['Ankara']);
        await expect(profileForm).toHaveAttribute('data-submissions', String(round));
    }
});

test('native fragment navigation preserves a draft', async ({ page }) => {
    const content = '<a href="#section">Jump</a><section id="section"><input aria-label="Draft"></section>';
    await openDocument(page, 'fragment', content);
    const draft = page.getByRole('textbox', { name: 'Draft' });
    await draft.fill('unsaved');
    await page.getByRole('link', { name: 'Jump' }).click();
    await expect(page).toHaveURL(/#section$/);
    await expect(draft).toHaveValue('unsaved');
    await page.goBack();
    await expect(page).toHaveURL(/\/fragment-page$/);
    await expect(draft).toHaveValue('unsaved');
    await page.goForward();
    await expect(page).toHaveURL(/#section$/);
    await expect(draft).toHaveValue('unsaved');
});

test('HTMX disposes and remounts the same node after swaps that insert no elements', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    const lifecycle = await page.evaluate(async () => {
        const container = document.querySelector('main')!;
        const node = document.createElement('div');
        node.dataset.probe = '';
        container.appendChild(node);
        const events: string[] = [];
        DRN.Onmount.registerFull('[data-probe]', function (options) {
            events.push('mounted');
            options.disposable = { dispose: () => events.push('disposed') };
        });
        for (const swapStyle of ['delete', 'innerHTML', 'textContent']) {
            const target = swapStyle === 'delete' ? node : container;
            window.htmx.swap(target, '', { swapStyle, settleDelay: 0, swapDelay: 0 });
            await Promise.resolve();
            container.appendChild(node);
            window.onmount();
        }
        return events;
    });
    expect(lifecycle).toEqual(['mounted', 'disposed', 'mounted', 'disposed', 'mounted', 'disposed', 'mounted']);
});

test('a text-only swap releases Bootstrap controls without an HTMX cleanup event', async ({ page }) => {
    await openDocument(page, 'bootstrap-cleanup', '<div class="collapse"></div>');
    const disposed = await page.evaluate(async () => {
        const container = document.querySelector('main')!;
        const menu = container.querySelector<HTMLElement>('.collapse')!;
        const instance = new bootstrap.Collapse(menu, { toggle: false });
        if (bootstrap.Collapse.getInstance(menu) !== instance) return false;
        window.htmx.swap(container, 'done', { swapStyle: 'textContent', settleDelay: 0, swapDelay: 0 });
        await Promise.resolve();
        return !menu.isConnected && bootstrap.Collapse.getInstance(menu) === null;
    });
    expect(disposed).toBe(true);
});

test('a bad selector or throwing component cannot block later components and retries', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    const lifecycle = await page.evaluate(() => {
        const events: string[] = [];
        const container = document.querySelector('main')!;
        container.setAttribute('role', 'main');
        const first = document.createElement('div');
        const second = document.createElement('div');
        first.dataset.probe = 'first';
        second.dataset.probe = 'second';
        container.append(first, second);
        DRN.Onmount.register('[', () => {
            events.push('invalid');
        });
        DRN.Onmount.register('constructor', () => {
            events.push('reserved');
        });
        let ready = false;
        DRN.Onmount.register('[data-probe]', function (options) {
            const name = this.getAttribute('data-probe')!;
            events.push(name);
            options.disposable = { dispose: () => events.push('released ' + name) };
            if (this === first && !ready) throw new Error('Controlled initialization failure');
        });
        DRN.Onmount.register('@main', () => {
            events.push('role');
        });
        ready = true;
        window.onmount();
        const keys = DRN.Onmount.listRegistrationKeys();
        return { events, invalidKey: keys.includes('[_') || keys.includes('constructor_') };
    });
    expect(lifecycle).toEqual({ events: ['first', 'released first', 'second', 'role', 'first'], invalidKey: false });
});

test('reloading preload and postload preserves services and handles each event once', async ({ page }) => {
    await page.goto('/behavior-pages/away');
    await using installed = await page.evaluateHandle(() => {
        DRN.App.Environment = 'Staging';
        return { namespace: DRN, validation: DRN.Validation, mount: DRN.React.mount };
    });
    const preload = page.locator('script[src*="/behavior-assets/app/"]');
    await page.addScriptTag({ url: (await preload.getAttribute('src'))! });
    const postload = page.locator('script[src*="/behavior-assets/appPostload/"]');
    await page.addScriptTag({ url: (await postload.getAttribute('src'))! });
    expect(
        await installed.evaluate((previous) => ({
            namespace: DRN === previous.namespace,
            environment: DRN.App.Environment,
            validation:
                typeof previous.validation?.addProvider === 'function' && DRN.Validation === previous.validation,
            mount: DRN.React.mount === previous.mount,
        })),
    ).toEqual({ namespace: true, environment: 'Staging', validation: true, mount: true });

    const refreshes = await page.evaluate(() => {
        let count = 0;
        const sync = DRN.Notifications.sync.bind(DRN.Notifications);
        DRN.Notifications.sync = () => {
            count++;
            sync();
        };
        document.dispatchEvent(new Event('htmx:load'));
        return count;
    });
    expect(refreshes).toBe(1);

    const reports = await page.evaluate(() => {
        document.body.dataset.notificationContext = '';
        document.body.dataset.notificationOwner = 'reload-test-user';
        const endpoints: string[] = [];
        navigator.sendBeacon = (url) => {
            endpoints.push(String(url));
            return true;
        };
        window.dispatchEvent(new ErrorEvent('error', { message: 'Preload reload regression' }));
        return endpoints;
    });
    expect(reports).toEqual(['/Api/Diagnostics/ClientError/Report']);
});

test('late React retries missed mounts and reloading preserves the root registry', async ({ page }) => {
    const reactBundle = /\/behavior-assets\/lib\/react\/[^/]+\.js(?:\.br)?$/;
    await page.route(reactBundle, (route) => route.abort(), { times: 1 });
    await page.goto('/behavior-pages/island');
    const host = page.locator('[data-js-hello-react-island]');
    expect(
        await host.evaluate((element) =>
            DRN.React.mount('HelloReact', element as HTMLElement, { title: 'Early mount' }),
        ),
    ).toBeNull();
    const url = (await page.locator('script[src*="/behavior-assets/lib/react/"]').getAttribute('src'))!;
    await page.addScriptTag({ url });
    await expect(host.locator('.hello-react')).toBeVisible();
    await using installed = await page.evaluateHandle(() => DRN.React.mount);
    await page.addScriptTag({ url });
    expect(await installed.evaluate((mount) => mount === DRN.React.mount)).toBe(true);
    await expect(host.locator('.hello-react')).toHaveCount(1);
});

test('a single island host remains visible when switching between shadow and light DOM', async ({ page }) => {
    await page.goto('/behavior-pages/blank');
    await using host = await page.evaluateHandle(() => document.body.appendChild(document.createElement('div')));
    await using first = await host.evaluateHandle((node) =>
        DRN.React.mount('HelloReact', node, { title: 'First shadow' }),
    );
    await expect(page.getByText('First shadow', { exact: true })).toBeVisible();
    await using light = await host.evaluateHandle((node) =>
        DRN.React.mount('HelloReact', node, { title: 'Light content' }, { useShadow: false }),
    );
    await first.evaluate((island) => island?.dispose());
    await expect(page.getByText('Light content', { exact: true })).toBeVisible();
    expect(await host.evaluate((node) => !!node.querySelector('.hello-react'))).toBe(true);
    await using last = await host.evaluateHandle((node) =>
        DRN.React.mount('HelloReact', node, { title: 'Last shadow' }),
    );
    await light.evaluate((island) => island?.dispose());
    await expect(page.getByText('Last shadow', { exact: true })).toBeVisible();
    expect(await host.evaluate((node) => !!node.querySelector('.hello-react'))).toBe(false);
    await last.evaluate((island) => island?.dispose());
    await expect(page.getByText('Last shadow', { exact: true })).toHaveCount(0);
});

test('home islands validate version data before mounting', async ({ page }) => {
    await page.goto('/behavior-pages/island');
    for (const [raw, expected] of [
        ['{', 'React 19'],
        ['{"react":{"major":20}}', 'React 19'],
        ['{"react":"20"}', 'React 20'],
    ] as const) {
        await page.evaluate((versions) => {
            const host = document.createElement('div');
            host.dataset.jsHelloReactIsland = '';
            host.dataset.versions = versions;
            document.body.appendChild(host);
            window.onmount();
        }, raw);
        const island = page.locator('[data-js-hello-react-island]').last();
        await expect(island.getByText(expected, { exact: true })).toBeVisible();
    }
});
