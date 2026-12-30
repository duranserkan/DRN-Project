import { complete, expect, test } from './hosted.ts';
import { followBoostedLink } from './pageChecks.ts';

test('boosted navigation applies the new heading style before the request finishes', async ({ page }) => {
    await page.goto('./');
    await page.evaluate(() => {
        document.addEventListener(
            'htmx:afterRequest',
            () => {
                const title = document.getElementById('page-title')!;
                title.dataset.classAtCompletion = title.className;
            },
            { once: true },
        );
    });
    await followBoostedLink(page, page.getByRole('link', { name: 'Log in', exact: true }));
    const title = page.getByRole('heading', { name: 'Log in', level: 1, exact: true });
    await expect(title).toBeFocused();
    await expect(title).toHaveClass(/\bcard-header\b.*\bh3\b/);
    await expect(title).toHaveAttribute('data-class-at-completion', (await title.getAttribute('class'))!);
    complete('boosted-heading');
});

test('Back and Forward reload boosted pages', async ({ page }) => {
    await page.goto('./');
    const resources = page.getByRole('navigation', { name: 'Project resources' });
    const privacy = await followBoostedLink(page, resources.getByRole('link', { name: 'Privacy', exact: true }));
    const privacyHeading = page.getByRole('heading', { name: 'Privacy', level: 1, exact: true });
    await expect(privacyHeading).toBeFocused();
    const terms = await followBoostedLink(page, resources.getByRole('link', { name: 'Terms', exact: true }));
    const termsHeading = page.getByRole('heading', { name: 'Terms', level: 1, exact: true });
    await expect(termsHeading).toBeFocused();

    const documentResponse = (url: string) =>
        page.waitForResponse((response) => response.url() === url && response.request().isNavigationRequest());
    const [back] = await Promise.all([documentResponse(privacy), page.goBack()]);
    expect(back.status()).toBe(200);
    await expect(privacyHeading).toBeVisible();
    const [forward] = await Promise.all([documentResponse(terms), page.goForward()]);
    expect(forward.status()).toBe(200);
    await expect(termsHeading).toBeVisible();
    complete('boosted-history');
});

type TimerAudit = { intervals: Set<number>; timeouts: Set<number>; ticks: number; transitions: number };
type TimerCallback = string | ((...args: unknown[]) => void);
declare global {
    var homeTimers: TimerAudit;
}

test('repeated home visits dispose React roots, intervals, and in-flight title timeouts', async ({ page }) => {
    const clicks: string[] = [];
    let errors = 0;
    page.on('console', (message) => {
        if (message.text().startsWith('Card clicked!')) clicks.push(message.text());
    });
    page.on('pageerror', () => {
        errors++;
    });
    await page.clock.install();
    await page.goto('./Privacy');
    await page.clock.pauseAt(Date.now() + 1000);
    await page.evaluate(() => {
        const audit: TimerAudit = (window.homeTimers = {
            intervals: new Set(),
            timeouts: new Set(),
            ticks: 0,
            transitions: 0,
        });
        // Track only the shipped home behavior. The shared shell has independent timers.
        for (const [method, collection, counter] of [
            ['setInterval', 'intervals', 'ticks'],
            ['setTimeout', 'timeouts', 'transitions'],
        ] as const) {
            const original = window[method].bind(window);
            const trackTimer = (callback: TimerCallback, delay?: number, ...args: unknown[]) => {
                if (typeof callback !== 'function' || !new Error().stack?.includes('/behaviors/home/'))
                    return original(callback, delay, ...args);
                const id = original(() => {
                    if (collection === 'timeouts') audit[collection].delete(id);
                    audit[counter]++;
                    callback(...args);
                }, delay);
                audit[collection].add(id);
                return id;
            };
            Object.assign(window, { [method]: trackTimer });
        }
        for (const method of ['clearInterval', 'clearTimeout'] as const) {
            const original = window[method].bind(window);
            const clearTimer = (id?: number) => {
                if (id !== undefined) audit.intervals.delete(id);
                if (id !== undefined) audit.timeouts.delete(id);
                return original(id);
            };
            Object.assign(window, { [method]: clearTimer });
        }
    });

    const brand = page.getByRole('banner').getByRole('link').first();
    const privacy = page.getByRole('contentinfo').getByRole('link', { name: 'Privacy', exact: true });
    for (let visitNumber = 1; visitNumber <= 3; visitNumber++) {
        await followBoostedLink(page, brand);
        const island = page.locator('[data-js-hello-react-island]');
        await expect(island.getByRole('heading', { name: 'Build Better, Ship Faster' })).toBeVisible();
        const version = await island.evaluate((element) => {
            const versions: unknown = JSON.parse(element.dataset.versions ?? 'null');
            if (
                !versions ||
                typeof versions !== 'object' ||
                !('react' in versions) ||
                typeof versions.react !== 'string'
            )
                throw new Error('Missing React version from Razor');
            return versions.react;
        });
        await expect(island.getByText(`React ${version}`, { exact: true })).toBeVisible();
        await expect.poll(() => page.evaluate(() => window.homeTimers.intervals.size)).toBe(1);
        await island.getByRole('button', { name: /Blazing Performance/ }).click();
        const expectedClicks = Array<string>(visitNumber).fill('Card clicked! Total clicks outside the component: 1');
        await expect.poll(() => clicks).toEqual(expectedClicks);
        await using oldIsland = await island.elementHandle();

        // Leave during the fade, when both the recurring timer and a timeout exist.
        await page.clock.runFor(4000);
        expect(
            await page.evaluate(() => ({
                intervals: homeTimers.intervals.size,
                timeouts: homeTimers.timeouts.size,
                ticks: homeTimers.ticks,
                transitions: homeTimers.transitions,
            })),
        ).toEqual({ intervals: 1, timeouts: 1, ticks: visitNumber, transitions: 0 });
        await followBoostedLink(page, privacy);
        await expect(page.getByRole('heading', { name: 'Privacy', level: 1 })).toBeVisible();
        await expect
            .poll(() => page.evaluate(() => [homeTimers.intervals.size, homeTimers.timeouts.size]))
            .toEqual([0, 0]);
        expect(await oldIsland.evaluate((element) => element.shadowRoot!.querySelector('.hello-react'))).toBeNull();

        await page.clock.runFor(8000);
        expect(await page.evaluate(() => [homeTimers.ticks, homeTimers.transitions])).toEqual([visitNumber, 0]);
    }
    expect(errors).toBe(0);
    complete('home-revisits');
});
