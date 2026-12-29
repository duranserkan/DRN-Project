import { createHash } from 'node:crypto';
import { existsSync, readFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { brotliDecompressSync } from 'node:zlib';
import { defineConfig, normalizePath } from 'vite';
import { parseAssetManifest } from '../../../vite.config.plugin.ts';

// Load the same theme and icon font as Razor without recompiling Bootstrap Sass in the fixture server.
const bootstrapDir = new URL('../../../wwwroot/lib/bootstrap/', import.meta.url);
const bootstrapPath = normalizePath(fileURLToPath(bootstrapDir));
const manifestPath = normalizePath(fileURLToPath(new URL('.vite/manifest.json', bootstrapDir)));
// A stable CSS ID beside the bundle preserves relative font URLs across hashed filename changes.
const fixturePath = normalizePath(fileURLToPath(new URL('fixture-bootstrap.css', bootstrapDir)));
let rebuildRevision = 0;

function readTheme() {
    const manifest = parseAssetManifest(readFileSync(manifestPath, 'utf8'));
    const theme = manifest['buildwww/lib/bootstrap/bootstrap.scss'];
    if (!theme || !/^[\w.-]+\.css$/.test(theme.file) || !theme.hash) {
        throw new Error('Invalid Bootstrap stylesheet or missing hash in the Vite manifest.');
    }

    const file = theme.brotliOnly ? theme.file + '.br' : theme.file;
    return {
        file,
        path: normalizePath(fileURLToPath(new URL(file, bootstrapDir))),
        hash: theme.hash,
        brotliOnly: theme.brotliOnly,
    };
}

export default defineConfig({
    root: fileURLToPath(new URL('.', import.meta.url)),
    tsconfig: '../../../tsconfig.tests.json',
    resolve: { tsconfigPaths: true },
    plugins: [
        {
            name: 'fixture-bootstrap-css',
            enforce: 'pre',
            configureServer(server) {
                // The build clears the output directory and recreates .vite/manifest.json.
                server.watcher.add(bootstrapPath);
            },
            async hotUpdate({ file }) {
                if (this.environment.name !== 'client') return;
                if (file !== manifestPath && !(file.startsWith(bootstrapPath) && /\.css(?:\.br)?$/.test(file))) return;
                const graph = this.environment.moduleGraph;
                const fixture = graph.getModuleById(fixturePath);
                if (!fixture) return;

                // A new hashed file has no dependency edge until the first successful load.
                graph.invalidateModule(fixture);
                const revision = ++rebuildRevision;
                await delay(50);
                if (revision !== rebuildRevision) return [];
                try {
                    if (existsSync(readTheme().path)) return [fixture];
                } catch (error) {
                    if (!(error instanceof Error && 'code' in error && error.code === 'ENOENT')) throw error;
                }

                // The next output event supersedes this one. Report persistent gaps through load.
                await delay(1000);
                return revision === rebuildRevision ? [fixture] : [];
            },
            resolveId(source) {
                return source === 'virtual:fixture-bootstrap.css' ? fixturePath : null;
            },
            load(id) {
                if (id !== fixturePath) return null;
                const theme = readTheme();
                const bytes = readFileSync(theme.path);
                const css = theme.brotliOnly ? brotliDecompressSync(bytes) : bytes;
                if (createHash('sha256').update(css).digest('base64') !== theme.hash) {
                    throw new Error(
                        `Bootstrap stylesheet SHA-256 mismatch for ${theme.file}. Rebuild Bootstrap assets.`,
                    );
                }
                return css.toString('utf8');
            },
        },
    ],
    server: {
        host: '127.0.0.1',
        port: 4175,
        strictPort: true,
        fs: {
            allow: [
                fileURLToPath(new URL('../../../', import.meta.url)),
                fileURLToPath(new URL('../../../../DRN.Framework.Utils/Logging/Diagnostics/', import.meta.url)),
            ],
        },
    },
});
