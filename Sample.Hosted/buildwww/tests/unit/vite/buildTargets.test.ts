import assert from 'node:assert/strict';
import { hash } from 'node:crypto';
import { mkdtempDisposableSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { brotliDecompressSync } from 'node:zlib';
import { build, createBuilder, type UserConfig } from 'vite';
import { test, vi } from 'vitest';
import { cliConfig, coverageBuilds } from '../../../../vite.config.ts';
import { parseAssetManifest } from '../../../../vite.config.plugin.ts';

vi.mock('vite', async (importOriginal) => {
    const vite = await importOriginal<typeof import('vite')>();
    return { ...vite, build: vi.fn(vite.build) };
});

function inMemory(config: UserConfig, cacheDir: string) {
    return {
        ...config,
        configFile: false,
        logLevel: 'silent',
        cacheDir,
        build: { ...config.build, write: false, emptyOutDir: false },
    } as const;
}

test('unknown and inherited build names fail before Vite selects an output directory', () => {
    for (const name of ['appp', '__proto__', 'constructor'])
        assert.throws(() => cliConfig(name), /Unknown Vite BUILD_TYPE/);
});

test('the behavior group builds only its own directories and rejects a shared output override', async () => {
    using cache = mkdtempDisposableSync(join(tmpdir(), 'vite-behaviors-'));
    const calls = vi.mocked(build).mockClear();
    const config = inMemory(cliConfig('behaviors'), cache.path);
    const builder = await createBuilder(config, null);
    await builder.buildApp();
    assert.ok(builder.environments.client?.isBuilt);
    const directories = [config.build.outDir, ...calls.mock.calls.map(([options]) => options?.build?.outDir)];
    assert.deepEqual(directories, ['wwwroot/behaviors/layout', 'wwwroot/behaviors/home', 'wwwroot/behaviors/test']);
    for (const [options] of calls.mock.calls) {
        assert.equal(options?.configFile, false);
        assert.equal(options?.root, builder.config.root);
        assert.equal(options?.base, './');
        assert.equal(options?.build?.emptyOutDir, false);
        assert.equal(options?.build?.write, false);
    }

    // Vite populates environments.client.build on the input during resolution.
    const override = inMemory(cliConfig('behaviors'), cache.path);
    const invalid = await createBuilder({ ...override, build: { ...override.build, outDir: 'wwwroot' } }, null);
    assert.equal(invalid.environments.client?.config.build.outDir, 'wwwroot');
    await assert.rejects(invalid.buildApp(), /single Vite target/);
    assert.equal(invalid.environments.client?.isBuilt, false);
});

test('full, targeted and hosted coverage builds agree on the application entry bytes', async () => {
    vi.stubEnv('NODE_ENV', 'production');
    using cache = mkdtempDisposableSync(join(tmpdir(), 'vite-app-'));
    const full = cliConfig('all');
    const target = cliConfig('app');
    const coverage = coverageBuilds().find((config) => config.build?.outDir === target.build?.outDir);
    assert.ok(coverage);
    // Vite build() builds just the first client target. The group hook runs only through buildApp().
    async function compile(config: UserConfig, sourcemap: false | 'hidden') {
        const options = inMemory(config, cache.path);
        const result = await build({ ...options, build: { ...options.build, sourcemap } });
        const [bundle] = Array.isArray(result) ? result : [result];
        assert.ok(bundle && 'output' in bundle);
        return bundle.output;
    }
    async function emitted(config: UserConfig) {
        const files = new Map<string, Buffer>();
        for (const item of await compile(config, false)) {
            assert.ok(item.type === 'asset');
            files.set(item.fileName, Buffer.from(item.source));
        }
        return files;
    }
    const assets = await emitted(full);
    assert.deepEqual(await emitted(target), assets);
    const manifest = assets.get('.vite/manifest.json');
    assert.ok(manifest);
    const preload = parseAssetManifest(manifest.toString())['buildwww/app/ts/appPreload.ts'];
    assert.ok(preload?.brotliOnly);
    const br = assets.get(preload.file + '.br');
    assert.ok(br);
    const original = brotliDecompressSync(br);
    assert.equal(hash('sha256', original, 'base64'), preload.hash);
    const chunk = (await compile(coverage, 'hidden')).find((file) => file.type === 'chunk' && file.isEntry);
    assert.ok(chunk?.type === 'chunk' && chunk.map);
    assert.deepEqual(Buffer.from(chunk.code), original);
});
