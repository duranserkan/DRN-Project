DRN.Onmount.register('[data-js-drn-footer]', function (options) {
    if (!(this instanceof HTMLElement)) return;
    const cookieName = this.dataset.preferencesCookieName;
    if (!cookieName?.trim()) {
        console.warn('Footer mount skipped: data-preferences-cookie-name is missing or blank.');
        return;
    }
    const alert = this.querySelector('[data-js-cookie-alert]');
    const analytics = this.querySelector('[data-js-analytics-consent]');
    const marketing = this.querySelector('[data-js-marketing-consent]');
    const accept = this.querySelector('[data-js-accept-consent]');
    const reject = this.querySelector('[data-js-reject-consent]');
    const save = this.querySelector('[data-js-save-consent]');
    if (
        !alert ||
        !(analytics instanceof HTMLInputElement) ||
        !(marketing instanceof HTMLInputElement) ||
        !accept ||
        !reject ||
        !save
    ) {
        console.warn(
            'Footer mount skipped: expected a cookie alert, both consent inputs, and accept, reject, and save controls.',
            this,
        );
        return;
    }
    const preferences = DRN.Cookie.get<{ AnalyticsConsent?: boolean; MarketingConsent?: boolean }>(cookieName, {
        encoding: 'base64',
    });
    analytics.checked = preferences?.AnalyticsConsent ?? false;
    marketing.checked = preferences?.MarketingConsent ?? false;

    const showBanner = (visible: boolean) => {
        alert.classList.toggle('d-none', !visible);
        alert.classList.toggle('d-flex', visible);
    };

    const savePreferences = (analyticsConsent: boolean, marketingConsent: boolean) => {
        analytics.checked = analyticsConsent;
        marketing.checked = marketingConsent;
        const consent = { AnalyticsConsent: analyticsConsent, MarketingConsent: marketingConsent };
        DRN.Cookie.set(cookieName, consent, { days: 365, encoding: 'base64' });
        showBanner(false);
    };

    const controller = new AbortController();
    const { signal } = controller;
    accept.addEventListener('click', () => savePreferences(true, true), { signal });
    reject.addEventListener('click', () => savePreferences(false, false), { signal });
    save.addEventListener('click', () => savePreferences(analytics.checked, marketing.checked), { signal });

    DRN.App.ShowCookieBanner = this.dataset.showCookieBanner === 'true';
    showBanner(DRN.App.ShowCookieBanner);
    options.disposable = { dispose: () => controller.abort() };
});
