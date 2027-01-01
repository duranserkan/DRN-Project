import { decode } from '@jridgewell/sourcemap-codec';
import { hash } from 'node:crypto';
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, relative, resolve, sep } from 'node:path';
import { coverageReportPath, coverageSummary } from '../../../../.github/actions/frontend-validation/coverage.mts';
import { publishSummary } from '../reporters/summary.ts';

type BundleHits = { required: boolean; files: Map<string, Set<number>> };
type CoverageMap = { sources: readonly (string | null)[]; mappings: string };
type CoverageChunk = {
    code: string;
    isEntry: boolean;
    modules: Record<string, { renderedLength: number }>;
    map: CoverageMap | null;
};

function projectSource(directory: string, source: string | null) {
    if (!source) return null;
    const file = relative('.', resolve(directory, source)).split(sep).join('/');
    return /^buildwww\/(app|lib)\/.+\.(tsx?|js)$/.test(file) ? file : null;
}

export function mapHits(directory: string, chunk: CoverageChunk, hits: Uint8Array | undefined): BundleHits | undefined {
    // The layout, home and HTMX journeys exercise every static JS entry. Derive that
    // requirement from the build even when Chromium omitted a script or its source.
    const required =
        chunk.isEntry &&
        Object.entries(chunk.modules).some(([id, module]) => module.renderedLength > 0 && projectSource('.', id));
    if (!hits) {
        if (required) throw new Error('Missing browser coverage for a required entry');
        return;
    }
    const { code, map } = chunk;
    if (hits.length !== code.length) throw new Error('Coverage offsets do not match the bundle');
    if (!map) {
        if (required) throw new Error('Missing source map for a required entry');
        return;
    }
    const files = mappedLines(directory, code, map, hits);
    if (files.size) return { required, files };
    if (required) throw new Error('Missing mapped browser lines for a required entry');
    return undefined;
}

function mappedLines(directory: string, code: string, map: CoverageMap, hits: Uint8Array) {
    const paths = map.sources.map((source) => projectSource(directory, source));
    const files = new Map<string, Set<number>>();
    let offset = 0;
    for (const segments of decode(map.mappings)) {
        for (const segment of segments) {
            if (segment.length === 1) continue;
            const [column, index, line] = segment;
            const file = paths[index];
            if (!file || !hits[offset + column]) continue;
            const lines = files.get(file) ?? new Set<number>();
            lines.add(line + 1);
            files.set(file, lines);
        }
        const next = code.indexOf('\n', offset);
        if (next < 0) break;
        offset = next + 1;
    }
    return files;
}

// Vitest owns the executable lines and source filters. Union browser hits without
// duplicating records or inventing function and branch counts from minified code.
export function mergeLineHits(lcov: string, bundles: readonly BundleHits[], filtered = false) {
    const unmatched = new Set(bundles.filter((bundle) => bundle.required));
    let file = '';
    let sources: BundleHits[] = [];
    let hitCount = 0;
    let matched = 0;
    const merged = lcov.split(/\r?\n/).map((record) => {
        if (record.startsWith('SF:')) {
            file = record.slice(3).replace(/^Sample\.Hosted\//, '');
            sources = bundles.filter((bundle) => bundle.files.has(file));
            hitCount = 0;
        }
        if (record === 'end_of_record') sources = [];
        if (!sources.length) return record;
        if (record.startsWith('LH:')) return `LH:${hitCount}`;
        const data = /^DA:(\d+),(\d+)(,.*)?$/.exec(record);
        if (!data) return record;
        const line = Number(data[1]);
        let hit = false;
        // A shared line can satisfy several bundles but contributes only one LCOV hit.
        for (const bundle of sources) {
            if (!bundle.files.get(file)?.has(line)) continue;
            unmatched.delete(bundle);
            hit = true;
        }
        if (hit) matched++;
        if (hit || Number(data[2]) > 0) hitCount++;
        return hit && data[2] === '0' ? `DA:${data[1]},1${data[3] ?? ''}` : record;
    });
    if (!matched && !filtered) throw new Error('No browser lines matched the Vitest report');
    if (unmatched.size && !filtered) throw new Error('Required entry missing from the Vitest report');
    return merged.join('\n');
}

function* coverageChunks(result: Awaited<ReturnType<typeof import('vite').build>>) {
    for (const bundle of Array.isArray(result) ? result : [result]) {
        if (!('output' in bundle)) throw new Error('Unexpected watch build');
        for (const chunk of bundle.output) {
            if (chunk.type === 'chunk') yield chunk;
        }
    }
}

export async function mergeCoverage(directory: string, report: string, filtered: boolean, signal: AbortSignal) {
    signal.throwIfAborted();
    const { build } = await import('vite');
    const { coverageBuilds } = await import('../../../vite.config.ts');
    signal.throwIfAborted();
    const target = coverageReportPath(report);
    const measured = new Set(readdirSync(directory));
    const pending = new Set(measured);
    const bundles: BundleHits[] = [];
    if (!pending.size) throw new Error('Missing hosted JavaScript coverage');
    for (const config of coverageBuilds()) {
        const outDir = config.build?.outDir;
        if (!outDir) throw new Error('Missing bundle directory');
        const result = await build({
            ...config,
            configFile: false,
            logLevel: 'silent',
            build: { ...config.build, write: false, emptyOutDir: false, sourcemap: 'hidden' },
        });
        signal.throwIfAborted();
        for (const chunk of coverageChunks(result)) {
            const digest = hash('sha256', chunk.code);
            const hits = measured.has(digest) ? readFileSync(join(directory, digest)) : undefined;
            const mapped = mapHits(outDir, chunk, hits);
            if (mapped) bundles.push(mapped);
            pending.delete(digest);
        }
    }
    if (pending.size) throw new Error('Hosted bundles differ from coverage builds');
    if (!bundles.length) throw new Error('Missing mapped browser lines');
    const merged = mergeLineHits(readFileSync(target, 'utf8'), bundles, filtered);
    const summary = coverageSummary(merged, [], 'Frontend coverage (Vitest + hosted Playwright)');
    writeFileSync(target, merged);
    console.log(publishSummary(summary));
}
