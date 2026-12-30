import { test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { behaviorRegistry } from './behaviorRegistry.ts';
import { installBrowserGlobals } from '../browserGlobals.ts';
import drnUtils from '../../../app/ts/drn/drnUtils.ts';

test('footer keeps rendered preferences, writes each choice, and releases click handlers on disposal', async () => {
    class Input extends EventTarget {
        checked = false;
    }
    const analytics = new Input();
    const marketing = new Input();
    const controls = { accept: new EventTarget(), reject: new EventTarget(), save: new EventTarget() };
    const bannerClasses = new Set<string>();
    const classList = (classes: Set<string>) => ({
        toggle(name: string, enabled: boolean) {
            if (enabled) classes.add(name);
            else classes.delete(name);
        },
    });
    const elements = new Map<string, unknown>([
        ['[data-js-cookie-alert]', { classList: classList(bannerClasses) }],
        ['[data-js-analytics-consent]', analytics],
        ['[data-js-marketing-consent]', marketing],
        ...Object.entries(controls).map(([action, button]): [string, EventTarget] => [
            `[data-js-${action}-consent]`,
            button,
        ]),
    ]);
    class Footer {
        dataset = { preferencesCookieName: 'site-preferences', showCookieBanner: 'true' };
        querySelector(selector: string) {
            return elements.get(selector);
        }
    }
    const footer = new Footer();
    const registry = behaviorRegistry();
    const writes = vi.fn();
    const get = vi.fn<() => string | null>().mockReturnValue(null);
    const app = { ShowCookieBanner: false };
    installBrowserGlobals({
        HTMLElement: Footer,
        HTMLInputElement: Input,
        DRN: { App: app, Cookie: { set: writes, get }, Utils: drnUtils, Onmount: registry },
    });
    vi.resetModules();
    await import('../../../app/ts/behaviors/layout/drn-footer.ts');
    const selector = '[data-js-drn-footer]';
    const { disposable } = registry.mount(selector, footer);
    assert.equal(get.mock.calls.length, 0);
    assert.equal(app.ShowCookieBanner, true);
    assert.deepEqual(bannerClasses, new Set(['d-flex']));
    controls.accept.dispatchEvent(new Event('click'));
    assert.equal(app.ShowCookieBanner, false);
    assert.deepEqual(bannerClasses, new Set(['d-none']));
    controls.reject.dispatchEvent(new Event('click'));
    marketing.checked = true;
    controls.save.dispatchEvent(new Event('click'));
    const expected = [
        [true, true],
        [false, false],
        [false, true],
    ].map(([AnalyticsConsent, MarketingConsent]) => [
        'site-preferences',
        { AnalyticsConsent, MarketingConsent },
        { days: 365, encoding: 'base64', sameSite: 'Lax' },
    ]);
    assert.deepEqual(writes.mock.calls, expected);
    assert.ok(disposable);
    disposable.dispose?.();
    for (const button of Object.values(controls)) button.dispatchEvent(new Event('click'));
    assert.equal(writes.mock.calls.length, 3);

    get.mockReturnValue(Buffer.from('{"AnalyticsConsent":false,"MarketingConsent":true}').toString('base64url'));
    marketing.checked = false;
    const delayed = registry.mount(selector, new Footer());
    assert.deepEqual([analytics.checked, marketing.checked], [false, true]);
    assert.equal(app.ShowCookieBanner, false);
    assert.equal(writes.mock.calls.length, 3);
    delayed.disposable?.dispose?.();

    get.mockReturnValue(null);
    footer.dataset.showCookieBanner = 'false';
    analytics.checked = true;
    marketing.checked = false;
    const restored = registry.mount(selector, footer);
    assert.deepEqual([analytics.checked, marketing.checked], [true, false]);
    assert.deepEqual(bannerClasses, new Set(['d-none']));
    assert.equal(writes.mock.calls.length, 3);
    restored.disposable?.dispose?.();
});
