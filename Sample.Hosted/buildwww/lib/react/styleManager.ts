import { getInlineStyleNonce } from './nonceHelper.ts';

let drnSharedSheet: CSSStyleSheet | null = null;

/**
 * Initializes constructable CSSStyleSheet with bundle styles.
 */
export function initSharedStyleSheet(bundleStyles: string): CSSStyleSheet | null {
    if (typeof window !== 'undefined' && window.CSSStyleSheet) {
        try {
            drnSharedSheet = new CSSStyleSheet();
            drnSharedSheet.replaceSync(bundleStyles);
        } catch (e) {
            drnSharedSheet = null;
            console.warn('[DRN] Constructable stylesheets not supported, falling back to <style> tags', e);
        }
    }
    return drnSharedSheet;
}

/**
 * Ensures bundle styles are present in the document (Light DOM support).
 */
export function ensureDocumentStyles(bundleStyles: string): void {
    if (typeof document === 'undefined') return;

    if (drnSharedSheet && document.adoptedStyleSheets) {
        if (!document.adoptedStyleSheets.includes(drnSharedSheet)) {
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, drnSharedSheet];
        }
        return;
    }

    const styleId = 'drn-react-bundle-styles';
    if (document.getElementById(styleId)) return;

    const styleTag = document.createElement('style');
    styleTag.id = styleId;
    const nonce = getInlineStyleNonce();
    if (nonce) {
        styleTag.nonce = nonce;
        styleTag.setAttribute('nonce', nonce);
    }
    styleTag.textContent = bundleStyles;
    document.head.appendChild(styleTag);
}

/**
 * Sets up Shadow DOM container and attaches adopted or fallback stylesheets.
 */
function setupShadowDomContainer(domElement: HTMLElement, bundleStyles: string): HTMLElement {
    const shadow = domElement.shadowRoot || domElement.attachShadow({ mode: 'open' });
    if (drnSharedSheet && shadow.adoptedStyleSheets) {
        if (!shadow.adoptedStyleSheets.includes(drnSharedSheet)) {
            shadow.adoptedStyleSheets = [...shadow.adoptedStyleSheets, drnSharedSheet];
        }
    } else {
        const styleId = 'drn-shadow-dom-styles';
        if (!shadow.querySelector(`#${styleId}`)) {
            const styleTag = document.createElement('style');
            styleTag.id = styleId;
            const nonce = getInlineStyleNonce();
            if (nonce) {
                styleTag.nonce = nonce;
                styleTag.setAttribute('nonce', nonce);
            }
            styleTag.textContent = bundleStyles;
            shadow.appendChild(styleTag);
        }
    }

    let portalHost = shadow.querySelector<HTMLDivElement>('#drn-portal-root');
    if (!portalHost) {
        portalHost = document.createElement('div');
        portalHost.id = 'drn-portal-root';
        portalHost.className = 'drn-react-root drn-react-portal-root';
        shadow.appendChild(portalHost);
    }
    return portalHost;
}

/**
 * Resolves whether to mount inside Shadow DOM or Light DOM.
 */
export function resolveMountContainer(domElement: HTMLElement, useShadow: boolean, bundleStyles: string): HTMLElement {
    ensureDocumentStyles(bundleStyles);
    if (useShadow) {
        return setupShadowDomContainer(domElement, bundleStyles);
    }
    // A shadow root cannot be detached. Project light children through the former island container.
    const shadow = domElement.shadowRoot;
    if (shadow && !shadow.querySelector('slot:not([name]), slot[name=""]')) {
        shadow.querySelector('#drn-portal-root')?.appendChild(document.createElement('slot'));
    }
    if (!domElement.classList.contains('drn-react-root')) {
        domElement.classList.add('drn-react-root');
    }
    return domElement;
}
