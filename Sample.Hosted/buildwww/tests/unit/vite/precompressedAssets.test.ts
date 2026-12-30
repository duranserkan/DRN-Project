import { onTestFinished, test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, readFile, readdir, rm, stat, utimes, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { brotliCompress, brotliCompressSync, brotliDecompressSync, constants } from 'node:zlib';
import type { BrotliOptions, CompressCallback } from 'node:zlib';
import { build } from 'vite';
import type { Plugin, Rolldown } from 'vite';
import { parseAssetManifest, precompressAssets } from '../../../../vite.config.plugin.ts';

const compression = vi.hoisted(() => ({ active: 0, peak: 0 }));

vi.mock('node:zlib', async (importOriginal) => {
    const zlib = await importOriginal<typeof import('node:zlib')>();
    const trackedCompress = vi.fn((input: Buffer, options: BrotliOptions, callback: CompressCallback) => {
        compression.active++;
        compression.peak = Math.max(compression.peak, compression.active);
        zlib.brotliCompress(input, options, (error, result) => {
            compression.active--;
            callback(error, result);
        });
    });
    return { ...zlib, brotliCompress: trackedCompress };
});

async function temporaryCache() {
    const directory = await mkdtemp(join(tmpdir(), 'vite-precompress-'));
    onTestFinished(() => rm(directory, { recursive: true, force: true }));
    return directory;
}

test('manifest parsing rejects malformed entries before compression', () => {
    assert.throws(() => parseAssetManifest('[]'), /Expected a Vite manifest object/);
    for (const app of [
        null,
        {},
        { file: 'app.js', imports: [1] },
        { file: 'app.js', hash: 5 },
        { file: 'app.js', brotliOnly: 'false' },
        { file: 'app.js', isEntry: 'true' },
    ]) {
        assert.throws(() => parseAssetManifest(JSON.stringify({ app })), /Invalid Vite manifest entry: app/);
    }
});

for (const referenced of [false, true])
    test(`Vite hashes decoded bytes and respects original URL references (referenced=${referenced})`, async () => {
        const key = 'buildwww/app/ts/drn/drnUtils.ts';
        const entry = fileURLToPath(new URL('../../../app/ts/drn/drnUtils.ts', import.meta.url));
        const result = await build({
            configFile: false,
            cacheDir: await temporaryCache(),
            publicDir: false,
            logLevel: 'silent',
            plugins: [
                {
                    name: 'fixture-reference',
                    generateBundle() {
                        if (referenced)
                            this.emitFile({
                                type: 'asset',
                                fileName: 'page.html',
                                source: '<script src="app.js"></script>',
                            });
                    },
                },
                precompressAssets([key]),
            ],
            build: { manifest: true, write: false, lib: { entry, formats: ['es'], fileName: () => 'app.js' } },
        });
        const [bundle] = Array.isArray(result) ? result : [result];
        assert.ok(bundle && 'output' in bundle);
        const original = bundle.output.find((file) => file.fileName === 'app.js');
        const br = bundle.output.find((file) => file.fileName === 'app.js.br');
        assert.ok(br?.type === 'asset' && typeof br.source !== 'string');
        const decoded = brotliDecompressSync(br.source);
        assert.ok(br.source.length < decoded.length);
        const manifest = bundle.output.find((file) => file.fileName === '.vite/manifest.json');
        assert.ok(manifest?.type === 'asset');
        const entries = parseAssetManifest(Buffer.from(manifest.source).toString());
        const item = entries[key];
        assert.ok(item, `Missing manifest entry: ${key}`);
        assert.equal(item.hash, createHash('sha256').update(decoded).digest('base64'));
        assert.equal(item.brotliOnly === true, !referenced);
        if (referenced) {
            assert.ok(original?.type === 'chunk');
            assert.equal(decoded.toString(), original.code);
        } else assert.equal(original, undefined);
        assert.ok(!bundle.output.some((file) => file.fileName.endsWith('.gz')));
    });

test('Vite limits cold-cache compression to two assets and emits every sidecar', async () => {
    const root = await temporaryCache();
    const entries = ['one', 'two', 'three', 'four', 'five'];
    const input = entries.map((name) => join(root, name + '.ts'));
    await Promise.all(input.map((path) => writeFile(path, `console.log("${basename(path).repeat(1000)}");`)));
    compression.peak = 0;
    const result = await build({
        root,
        configFile: false,
        cacheDir: join(root, 'cache'),
        publicDir: false,
        logLevel: 'silent',
        plugins: [precompressAssets([])],
        build: { manifest: true, write: false, rolldownOptions: { input } },
    });
    const [bundle] = Array.isArray(result) ? result : [result];
    assert.ok(bundle && 'output' in bundle);
    assert.ok(compression.peak > 0 && compression.peak <= 2, `Peak compressions: ${compression.peak}`);
    const chunks = bundle.output.filter((file) => file.type === 'chunk');
    assert.equal(chunks.length, entries.length);
    const sidecars = new Map<string, Rolldown.OutputAsset>();
    for (const file of bundle.output) {
        if (file.type === 'asset' && file.fileName.endsWith('.br')) sidecars.set(file.fileName, file);
    }
    for (const chunk of chunks) {
        const br = sidecars.get(chunk.fileName + '.br');
        assert.ok(br && typeof br.source !== 'string');
        assert.equal(brotliDecompressSync(br.source).toString(), chunk.code);
    }
});

const sourceKey = 'buildwww/app/ts/drn/drnUtils.ts';

async function buildAsset(cacheDir: string, razorEntries: string[] = [], fixture?: Plugin) {
    const entry = fileURLToPath(new URL('../../../app/ts/drn/drnUtils.ts', import.meta.url));
    const result = await build({
        configFile: false,
        cacheDir,
        publicDir: false,
        logLevel: 'silent',
        plugins: [fixture, precompressAssets(razorEntries)],
        build: { manifest: true, write: false, lib: { entry, formats: ['es'], fileName: () => 'app.js' } },
    });
    const [bundle] = Array.isArray(result) ? result : [result];
    assert.ok(bundle && 'output' in bundle);
    const original = bundle.output.find((file) => file.fileName === 'app.js');
    const br = bundle.output.find((file) => file.fileName === 'app.js.br');
    assert.ok(original?.type === 'chunk');
    assert.ok(br?.type === 'asset' && typeof br.source !== 'string');
    const decoded = brotliDecompressSync(br.source);
    assert.equal(decoded.toString(), original.code);
    const manifest = bundle.output.find((file) => file.fileName === '.vite/manifest.json');
    assert.ok(manifest?.type === 'asset');
    const manifestEntries = parseAssetManifest(Buffer.from(manifest.source).toString());
    const item = manifestEntries[sourceKey];
    assert.ok(item, `Missing manifest entry: ${sourceKey}`);
    const hash = createHash('sha256').update(decoded).digest('base64');
    for (const alias of Object.values(manifestEntries)) {
        assert.equal(alias.file, original.fileName);
        assert.equal(alias.hash, hash);
        assert.equal(alias.brotliOnly, undefined);
    }
    return { original: decoded, compressed: Buffer.from(br.source) };
}

// Exercise aliases and references the single-entry fixture does not normally emit.
function editManifest(edit: (manifest: ReturnType<typeof parseAssetManifest>) => void): Plugin {
    return {
        name: 'fixture-manifest',
        generateBundle: {
            order: 'post',
            handler(_options, bundle) {
                const asset = bundle['.vite/manifest.json'];
                assert.ok(asset?.type === 'asset');
                const manifest = parseAssetManifest(Buffer.from(asset.source).toString());
                edit(manifest);
                asset.source = JSON.stringify(manifest);
            },
        },
    };
}

test('aliases and manifest references keep originals and clear stale Brotli-only flags', async () => {
    const cache = await temporaryCache();
    const compress = vi.mocked(brotliCompress).mockClear();
    for (const reference of ['alias', 'imports', 'dynamicImports', 'assets', 'css'] as const) {
        const fixture = editManifest((manifest) => {
            const entry = manifest[sourceKey];
            assert.ok(entry);
            entry.brotliOnly = true;
            if (reference === 'alias') manifest.alias = { ...entry, isEntry: false };
            else if (reference === 'imports' || reference === 'dynamicImports') entry[reference] = [sourceKey];
            else entry[reference] = [entry.file];
        });
        await buildAsset(cache, [sourceKey], fixture);
    }
    assert.equal(compress.mock.calls.length, 1);
});

test('absent Razor inputs and inherited import names fail before compression', async () => {
    const cache = await temporaryCache();
    const compress = vi.mocked(brotliCompress).mockClear();
    await assert.rejects(buildAsset(cache, ['missing.ts']), /Missing Razor entry/);
    const fixture = editManifest((manifest) => {
        const entry = manifest[sourceKey];
        assert.ok(entry);
        entry.imports = ['constructor'];
    });
    await assert.rejects(buildAsset(cache, [sourceKey], fixture), /Missing manifest import: constructor/);
    assert.equal(compress.mock.calls.length, 0);
});

test('a sidecar cannot overwrite another emitted file', async () => {
    const cache = await temporaryCache();
    const fixture: Plugin = {
        name: 'fixture-existing-sidecar',
        generateBundle() {
            this.emitFile({ type: 'asset', fileName: 'app.js.br', source: 'another file' });
        },
    };
    await assert.rejects(buildAsset(cache, [sourceKey], fixture), /Brotli sidecar conflicts with output: app.js.br/);
});

test('Vite reuses maximum-quality Brotli output across builds and repairs invalid entries', async () => {
    const cacheDir = await temporaryCache();
    const compress = vi.mocked(brotliCompress).mockClear();
    const first = await buildAsset(cacheDir);
    assert.equal(compress.mock.calls.length, 1);
    const expected = brotliCompressSync(first.original, {
        params: { [constants.BROTLI_PARAM_QUALITY]: constants.BROTLI_MAX_QUALITY },
    });
    assert.deepEqual(first.compressed, expected);
    const key = createHash('sha256').update(first.original).digest('hex') + '.br';
    const cached = (await readdir(cacheDir, { recursive: true })).find((file) => file.endsWith(key));
    assert.ok(cached);
    const path = join(cacheDir, cached);
    await utimes(path, 1, 1);
    const before = await stat(path);
    compress.mockClear();
    assert.deepEqual(await buildAsset(cacheDir), first);
    assert.equal(compress.mock.calls.length, 0);
    assert.equal((await stat(path)).mtimeMs, before.mtimeMs);

    const trailingGarbage = Buffer.concat([expected, Buffer.from('trailing garbage')]);
    assert.ok(trailingGarbage.length < first.original.length, 'Fixture must pass the cache size check');
    const invalidEntries = [
        Buffer.from('invalid'),
        brotliCompressSync('different asset'),
        trailingGarbage,
        Buffer.alloc(first.original.length + 1),
    ];
    for (const badEntry of invalidEntries) {
        await writeFile(path, badEntry);
        assert.deepEqual(await buildAsset(cacheDir), first);
        assert.deepEqual(await readFile(path), expected);
    }
});
