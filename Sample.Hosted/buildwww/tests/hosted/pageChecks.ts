import { expect, type Locator, type Page } from '@playwright/test';

export const phoneViewport = { width: 320, height: 480 };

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
