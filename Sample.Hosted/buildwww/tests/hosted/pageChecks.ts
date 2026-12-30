import { expect, type Locator, type Page } from '@playwright/test';

export const phoneViewport = { width: 320, height: 480 };

export async function visit(page: Page, path: string, heading: string, level = 1) {
    const response = await page.goto(path);
    if (!response || response.status() !== 200 || response.request().redirectedFrom())
        throw new Error('Expected a direct page response');
    await page.getByRole('heading', { name: heading, level, exact: true }).waitFor();
    return response;
}

export async function submit(page: Page, action: string, status = 303) {
    const button = page.getByRole('main').getByRole('button', { name: action, exact: true });
    const [response] = await Promise.all([
        page.waitForResponse((item) => item.request().isNavigationRequest() && item.request().method() === 'POST'),
        button.click(),
    ]);
    expect(response.status()).toBe(status);
    return response;
}

export async function followBoostedLink(page: Page, link: Locator, expectedPath?: string) {
    const url = expectedPath ?? (await link.evaluate((anchor: HTMLAnchorElement) => anchor.href));
    const [response] = await Promise.all([page.waitForResponse(url), link.click()]);
    expect(response.status()).toBe(200);
    expect(await response.request().headerValue('hx-request')).toBe('true');
    expect(await response.request().headerValue('hx-boosted')).toBe('true');
    await page.waitForURL(url);
    return url;
}

export async function skipToContent(page: Page, name: string, target: Locator) {
    await page.keyboard.press('Tab');
    const link = page.getByRole('link', { name, exact: true });
    await expect(link).toBeFocused();
    await expect(link).toHaveCSS('clip', 'auto');
    await expect(link).toBeInViewport({ ratio: 1 });
    await page.keyboard.press('Enter');
    await expect(target).toBeFocused();
}

export async function expectNoHorizontalOverflow(main: Locator) {
    // The full layout scrolls around main. Standalone pages scroll the document.
    const overflow = await main.evaluate((element) => {
        const root = document.documentElement;
        const viewport = element.id === 'drn-main-content' ? element.parentElement! : root;
        return Math.max(root.scrollWidth - root.clientWidth, viewport.scrollWidth - viewport.clientWidth);
    });
    expect(overflow).toBe(0);
}
