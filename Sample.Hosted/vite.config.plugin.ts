import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, rename, unlink, writeFile } from 'node:fs/promises';
import { basename, dirname, join } from 'node:path';
import { promisify } from 'node:util';
import { brotliCompress, brotliDecompress, constants } from 'node:zlib';
import type { ManifestChunk, Plugin, Rolldown } from 'vite';

type AssetEntry = Pick<ManifestChunk, 'file' | 'imports' | 'dynamicImports' | 'assets' | 'css' | 'isEntry'> & {
    hash?: string;
    brotliOnly?: boolean;
};
type AssetManifest = Record<string, AssetEntry>;
type ProcessedAsset = {
    file: string;
    entries: AssetEntry[];
    hash: string;
    br: Buffer | undefined;
};

function isRecord(value: unknown): value is Record<string, unknown> {
    return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isAssetEntry(value: unknown): value is AssetEntry {
    if (!isRecord(value) || typeof value.file !== 'string' || !value.file) return false;
    if (value.hash !== undefined && typeof value.hash !== 'string') return false;
    if (value.brotliOnly !== undefined && typeof value.brotliOnly !== 'boolean') return false;
    if (value.isEntry !== undefined && typeof value.isEntry !== 'boolean') return false;
    for (const files of [value.imports, value.dynamicImports, value.assets, value.css]) {
        if (files !== undefined && (!Array.isArray(files) || !files.every((file) => typeof file === 'string')))
            return false;
    }
    return true;
}

function assertAssetManifest(manifest: unknown): asserts manifest is AssetManifest {
    if (!isRecord(manifest)) throw new Error('Expected a Vite manifest object');
    for (const [key, entry] of Object.entries(manifest)) {
        if (!isAssetEntry(entry)) throw new Error(`Invalid Vite manifest entry: ${key}`);
    }
}

export function parseAssetManifest(json: string): AssetManifest {
    const manifest: unknown = JSON.parse(json);
    assertAssetManifest(manifest);
    return manifest;
}

function keepImportedFiles(
    manifest: AssetManifest,
    key: string,
    imports: string[] | undefined,
    originals: Set<string>,
) {
    if (!imports) return;
    for (const dependency of imports) {
        const imported = Object.hasOwn(manifest, dependency) ? manifest[dependency] : undefined;
        if (!imported) throw new Error(`Missing manifest import: ${dependency} from ${key}`);
        originals.add(imported.file);
    }
}

function collectRequiredOriginals(manifest: AssetManifest, razorEntries: readonly string[]): Set<string> {
    for (const key of razorEntries) {
        if (!Object.hasOwn(manifest, key) || !manifest[key]?.isEntry)
            throw new Error(`Missing Razor entry in Vite manifest: ${key}`);
    }
    const keepOriginal = new Set<string>();
    for (const [key, entry] of Object.entries(manifest)) {
        if (!entry.isEntry || !razorEntries.includes(key)) keepOriginal.add(entry.file);
        keepImportedFiles(manifest, key, entry.imports, keepOriginal);
        keepImportedFiles(manifest, key, entry.dynamicImports, keepOriginal);
        for (const file of entry.assets ?? []) keepOriginal.add(file);
        for (const file of entry.css ?? []) keepOriginal.add(file);
    }
    return keepOriginal;
}

function outputBytes(output: Rolldown.OutputBundle[string]): Buffer {
    const source = output.type === 'chunk' ? output.code : output.source;
    return typeof source === 'string'
        ? Buffer.from(source)
        : Buffer.from(source.buffer, source.byteOffset, source.byteLength);
}

const compress = promisify(brotliCompress);
const decompress = promisify(brotliDecompress);
const quality = constants.BROTLI_MAX_QUALITY;
const maxConcurrentAssets = 2;

async function readCachedAsset(path: string, original: Buffer): Promise<Buffer | undefined> {
    try {
        const cached = await readFile(path, {
            buffer: (size) => {
                if (size === 0 || size >= original.length) throw new RangeError('Invalid Brotli cache entry size');
                return Buffer.alloc(size);
            },
        });
        const decoded = await decompress(cached, { maxOutputLength: original.length, rejectGarbageAfterEnd: true });
        return decoded.equals(original) ? cached : undefined;
    } catch {
        // Missing, unreadable and corrupt entries are all cache misses.
        return undefined;
    }
}

async function cacheAsset(path: string, compressed: Buffer): Promise<void> {
    const temporary = path + '.' + randomUUID();
    try {
        await mkdir(dirname(path), { recursive: true });
        await writeFile(temporary, compressed, { flag: 'wx' });
        // Publish only complete entries, even when builds share a cache.
        await rename(temporary, path);
    } catch {
        // A read-only cache must not prevent the build from emitting the asset.
        await unlink(temporary).catch(() => undefined);
    }
}

async function compressIfSmaller(file: string, original: Buffer, cacheDir: string, digest: Buffer) {
    if (!/\.(?:js|css|svg|json|txt|xml|wasm|ttf|otf)$/i.test(file)) return undefined;
    const path = join(cacheDir, digest.toString('hex') + '.br');
    const cached = await readCachedAsset(path, original);
    if (cached) return cached;
    const compressed = await compress(original, {
        params: { [constants.BROTLI_PARAM_QUALITY]: quality },
    });
    if (compressed.length >= original.length) return undefined;
    await cacheAsset(path, compressed);
    return compressed;
}

async function compressAssets(manifest: AssetManifest, bodies: Map<string, Buffer>, cacheDir: string) {
    const groups = Map.groupBy(Object.values(manifest), (entry) => entry.file);
    for (const file of groups.keys()) {
        if (bodies.has(file + '.br')) throw new Error(`Brotli sidecar conflicts with output: ${file}.br`);
    }
    const assets: ProcessedAsset[] = [];
    // Workers share one iterator so only a bounded number of Brotli encoders are live.
    const pending = groups.entries();
    async function compressNextAssets() {
        for (const [file, entries] of pending) {
            const original = bodies.get(file);
            if (!original) throw new Error(`Missing manifest output: ${file}`);
            const digest = createHash('sha256').update(original).digest();
            const asset: ProcessedAsset = { file, entries, hash: digest.toString('base64'), br: undefined };
            assets.push(asset);
            asset.br = await compressIfSmaller(file, original, cacheDir, digest);
        }
    }
    const workerCount = Math.min(maxConcurrentAssets, groups.size);
    await Promise.all(Array.from({ length: workerCount }, compressNextAssets));
    return assets;
}

function updateManifestEntries(entries: AssetEntry[], hash: string, brotliOnly: boolean) {
    for (const entry of entries) {
        entry.hash = hash;
        if (brotliOnly) entry.brotliOnly = true;
        else delete entry.brotliOnly;
    }
}

export function precompressAssets(razorEntries: readonly string[]): Plugin {
    let cacheDir: string;
    return {
        name: 'precompress-assets',
        apply: 'build',
        configResolved(config) {
            cacheDir = join(config.cacheDir, 'precompress-assets', `brotli-${process.versions.brotli}-q${quality}`);
        },
        generateBundle: {
            order: 'post',
            async handler(_options, bundle) {
                const manifestAsset = bundle['.vite/manifest.json'];
                if (manifestAsset?.type !== 'asset') throw new Error('Expected the Vite build manifest');
                const source = manifestAsset.source;
                const json = typeof source === 'string' ? source : Buffer.from(source).toString();
                const manifest = parseAssetManifest(json);
                const keepOriginal = collectRequiredOriginals(manifest, razorEntries);
                // Literal URLs in HTML, CSS or scripts can also bypass the manifest.
                const bodies = new Map<string, Buffer>();
                for (const output of Object.values(bundle)) {
                    if (output.fileName !== manifestAsset.fileName) bodies.set(output.fileName, outputBytes(output));
                }
                const assets = await compressAssets(manifest, bodies, cacheDir);
                // Keep manifest and bundle mutations in input order regardless of completion order.
                for (const { file, entries, hash, br } of assets) {
                    if (br) this.emitFile({ type: 'asset', fileName: file + '.br', source: br });
                    const brotliOnly =
                        br !== undefined &&
                        !keepOriginal.has(file) &&
                        !bodies.values().some((body) => body.includes(basename(file)));
                    if (brotliOnly) delete bundle[file];
                    updateManifestEntries(entries, hash, brotliOnly);
                }
                manifestAsset.source = JSON.stringify(manifest, null, 2) + '\n';
            },
        },
    };
}

// Classic scripts need isolated bindings even in builds with separate CSS entries.
export function iifeWrap(): Plugin {
    return {
        name: 'iife-wrap',
        enforce: 'post',
        outputOptions(options) {
            // The minifier assumes ESM strictness. Preserve it when the chunk runs as a classic script.
            options.postBanner = '(function(){"use strict";';
            options.postFooter = '})();';
            return options;
        },
        generateBundle(_options, bundle) {
            // Check after Vite removes pure CSS chunks. ES module edges cannot cross an IIFE.
            for (const output of Object.values(bundle)) {
                if (output.type !== 'chunk') continue;
                if (output.imports.length || output.exports.length || output.isDynamicEntry)
                    throw new Error(`Classic script ${output.fileName} must be self-contained. Use a separate target.`);
            }
        },
    };
}

// Strips direct eval from htmx.org's internalEval function during bundling.
// htmx uses eval for hx-vars, hx-on:*, and trigger conditions — none of which
// this project uses. config.allowEval is already false at runtime; this plugin
// physically removes the eval token for defense-in-depth and CSP auditability.
export function stripHtmxEval(): Plugin {
    const htmxPathRegex = /(?:^|[/\\])htmx\.org(?:[/\\]|$)/;
    return {
        name: 'strip-htmx-eval',
        transform(code, id) {
            // Precise path matching resolves CodeQL "Incomplete URL substring sanitization" warning
            if (!htmxPathRegex.test(id)) return null;
            const target = 'return eval(str)';
            if (!code.includes(target)) return null;
            return {
                code: code.replace(target, 'return undefined'),
                map: null,
            };
        },
    };
}
