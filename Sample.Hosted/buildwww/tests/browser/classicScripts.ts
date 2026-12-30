import { test as base } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { brotliDecompressSync } from 'node:zlib';
import { parseAssetManifest } from '../../../vite.config.plugin.ts';

// Exercise the shipped classic scripts: ES-module fixtures would execute imports only once.
// Rebuild affected frontend assets before running this suite after source changes.
const webRoot = new URL('../../../wwwroot/', import.meta.url);
const assets = new Map<string, Buffer>();
function bundle(directory: string, source: string) {
    const path = new URL(`${directory}/.vite/manifest.json`, webRoot);
    const manifest = parseAssetManifest(readFileSync(path, 'utf8'));
    const entry = manifest[source];
    if (!entry?.hash) throw new Error(`Missing hashed entry for ${source} in ${path.pathname}`);
    const file = entry.brotliOnly ? entry.file + '.br' : entry.file;
    const bytes = readFileSync(new URL(`${directory}/${file}`, webRoot));
    const body = entry.brotliOnly ? brotliDecompressSync(bytes) : bytes;
    const url = `/behavior-assets/${directory}/${file}`;
    assets.set(url, body);
    const integrity = `sha256-${entry.hash}`;
    return (nonce: string) => `<script nonce="${nonce}" src="${url}" integrity="${integrity}"></script>`;
}

const runtime = [
    bundle('app', 'buildwww/app/ts/appPreload.ts'),
    bundle('lib/htmx', 'buildwww/lib/htmx/htmxBundle.ts'),
    bundle('lib/bootstrap', 'buildwww/lib/bootstrap/bootstrapBundle.ts'),
    bundle('appPostload', 'buildwww/app/ts/appPostload.ts'),
    bundle('lib/react', 'buildwww/lib/react/reactBundle.tsx'),
    bundle('behaviors/layout', 'buildwww/app/ts/layoutBehaviors.ts'),
];
const home = bundle('behaviors/home', 'buildwww/app/ts/homeBehaviors.ts');

export function documentFor(
    area: string,
    nonce: string,
    partial: boolean,
    fallbackContent = '<p>No page behaviors needed</p>',
) {
    // A bare mount point lets the isolated cases control bundle availability and invalid props.
    const content = area === 'island' ? '<div data-js-hello-react-island></div>' : fallbackContent;
    const pageScript = area === 'island' ? home(nonce) : '';
    return `<!doctype html><html><head>
        <meta name="drn-app-base" content="/">
        <meta name="htmx-config" content='{"inlineScriptNonce":"${nonce}","inlineStyleNonce":"${nonce}"}'>
        ${partial ? '' : runtime.map((script) => script(nonce)).join('\n')}
        </head><body hx-boost="true" hx-ext="safe-nonce" hx-history="false">
        <nav><a href="/behavior-pages/blank">Blank</a>
        <a href="/behavior-pages/away">Away</a></nav>
        <main data-page="${area}">${content}</main>${pageScript}</body></html>`;
}

export const test = base.extend({
    page: async ({ page }, provide) => {
        await page.route('**/behavior-assets/**', (route) => {
            const body = assets.get(new URL(route.request().url()).pathname);
            return route.fulfill({ status: body ? 200 : 404, contentType: 'text/javascript', body: body || '' });
        });
        let responseNumber = 0;
        await page.route('**/behavior-pages/*', (route) => {
            const area = new URL(route.request().url()).pathname.split('/').at(-1)!;
            const nonce = `behavior-response-${++responseNumber}`;
            const partial = route.request().headers()['hx-request'] === 'true';
            return route.fulfill({
                contentType: 'text/html',
                headers: {
                    'HX-Nonce': nonce,
                    'Content-Security-Policy': `default-src 'self'; script-src 'self' 'nonce-${nonce}'; style-src 'self' 'nonce-${nonce}'`,
                },
                body: documentFor(area, nonce, partial),
            });
        });
        await provide(page);
    },
});
