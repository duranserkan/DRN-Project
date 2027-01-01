import { hash } from 'node:crypto';
import { existsSync, globSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import type { BrowserContext, Page } from '@playwright/test';
import { parseAssetManifest } from '../../../vite.config.plugin.ts';

const directory = process.env.DRN_BROWSER_COVERAGE;
const bundles = new Set<string>();
const recording = new WeakSet<Page>();
if (directory) {
    for (const path of globSync('wwwroot/**/.vite/manifest.json')) {
        for (const entry of Object.values(parseAssetManifest(readFileSync(path, 'utf8')))) {
            if (entry.file.endsWith('.js') && entry.hash)
                bundles.add(Buffer.from(entry.hash, 'base64').toString('hex'));
        }
    }
    if (!bundles.size) throw new Error('Missing browser coverage manifests');
}

type Range = { startOffset: number; endOffset: number; count: number };

// V8 offsets and source-map columns both count UTF-16 code units. Inner ranges override parents.
export function scriptHits(length: number, ranges: Range[]) {
    const hits = Buffer.alloc(length);
    ranges.sort((a, b) => a.startOffset - b.startOffset || b.endOffset - a.endOffset);
    for (const range of ranges) hits.fill(range.count > 0 ? 1 : 0, range.startOffset, range.endOffset);
    return hits;
}

export async function startCoverage(page: Page) {
    if (!directory) return;
    await page.coverage.startJSCoverage({ resetOnNavigation: false });
    recording.add(page);
}

export async function openTab(context: BrowserContext) {
    const page = await context.newPage();
    await startCoverage(page);
    return page;
}

export async function closeTabs(context: Pick<BrowserContext, 'pages'>) {
    // Let every tab finish, even when a sibling fails. Never forward a browser error or its call log.
    const coverage = await Promise.allSettled(context.pages().map(stopCoverage));
    const closed = await Promise.allSettled(context.pages().map((tab) => tab.close()));
    if (coverage.some((result) => result.status === 'rejected')) throw new Error('Hosted coverage teardown failed');
    if (closed.some((result) => result.status === 'rejected')) throw new Error('Hosted tab teardown failed');
}

function mergeScriptHits(totals: Map<string, Buffer>, file: string, hits: Buffer) {
    const previous = totals.get(file) ?? (existsSync(file) ? readFileSync(file) : undefined);
    if (previous) {
        for (let i = 0; i < hits.length; i++) if (previous[i]) hits[i] = 1;
    }
    totals.set(file, hits);
}

async function stopCoverage(page: Page) {
    if (!directory || !recording.delete(page)) return;
    // Only persist hit bits for byte-identical manifest assets. Never serialize browser entries.
    const totals = new Map<string, Buffer>();
    for (const { source, functions } of await page.coverage.stopJSCoverage()) {
        if (!source) continue;
        const digest = hash('sha256', source);
        if (!bundles.has(digest)) continue;
        const file = join(directory, digest);
        const hits = scriptHits(
            source.length,
            functions.flatMap((fn) => fn.ranges),
        );
        mergeScriptHits(totals, file, hits);
    }
    // The managed suite uses one worker. Flush synchronously before another tab can merge.
    for (const [file, hits] of totals) writeFileSync(file, hits);
}
