import { resolve } from 'node:path';
import { build, defineConfig, type Plugin, type PluginOption, type Rolldown, type UserConfig } from 'vite';
import { iifeWrap, precompressAssets, stripHtmxEval } from './vite.config.plugin.ts';

type BuildTarget = {
    name: string;
    directory: string;
    // Only source paths requested through the manifest-aware Razor tag helpers belong here.
    razorEntries: Record<string, string>;
};

const behaviors: BuildTarget[] = ['layout', 'home', 'test'].map((domain) => {
    const name = `${domain}Behaviors`;
    return { name, directory: `behaviors/${domain}`, razorEntries: { [name]: `buildwww/app/ts/${name}.ts` } };
});

const targets: BuildTarget[] = [
    {
        name: 'app',
        directory: 'app',
        razorEntries: { app: 'buildwww/app/css/app.css', appPreload: 'buildwww/app/ts/appPreload.ts' },
    },
    {
        name: 'appPostload',
        directory: 'appPostload',
        razorEntries: { appPostload: 'buildwww/app/ts/appPostload.ts' },
    },
    { name: 'htmx', directory: 'lib/htmx', razorEntries: { htmxBundle: 'buildwww/lib/htmx/htmxBundle.ts' } },
    {
        name: 'bootstrap',
        directory: 'lib/bootstrap',
        razorEntries: {
            bootstrap: 'buildwww/lib/bootstrap/bootstrap.scss',
            bootstrapBundle: 'buildwww/lib/bootstrap/bootstrapBundle.ts',
        },
    },
    { name: 'react', directory: 'lib/react', razorEntries: { reactBundle: 'buildwww/lib/react/reactBundle.tsx' } },
    ...behaviors,
];

function configFor({ name, directory, razorEntries }: BuildTarget, compress: boolean): UserConfig {
    const input: Record<string, string> = {};
    for (const [entry, source] of Object.entries(razorEntries)) input[entry] = resolve(import.meta.dirname, source);
    const output: Rolldown.OutputOptions = {
        entryFileNames: '[name].[hash:16].js',
        chunkFileNames: '[name].[hash:16].js',
        assetFileNames: '[name].[hash:16].[ext]',
    };
    const rolldownOptions: Rolldown.RolldownOptions = { input, output };
    const plugins: PluginOption[] = [];
    if (compress) plugins.push(precompressAssets(Object.values(razorEntries)));
    const config: UserConfig = {
        // Relative generated URLs keep assets below the request's proxy prefix.
        base: './',
        build: {
            outDir: `wwwroot/${directory}`,
            emptyOutDir: true,
            manifest: true,
            chunkSizeWarningLimit: 6000,
            rolldownOptions,
        },
        plugins,
        tsconfig: './tsconfig.json',
        resolve: { tsconfigPaths: true },
    };

    if (name === 'react') {
        plugins.push(
            import('@vitejs/plugin-react').then(({ default: react }) => react()),
            import('@tailwindcss/vite').then(({ default: tailwindcss }) => tailwindcss()),
        );
        output.format = 'iife';
        output.name = 'DrnReactMicroFrontend';
        // Classic scripts cannot contain import.meta from React's environment checks.
        rolldownOptions.transform = { define: { 'import.meta': '{}' } };
    } else {
        plugins.push(iifeWrap());
        if (name === 'htmx') plugins.push(stripHtmxEval());
    }
    if (name === 'bootstrap') {
        rolldownOptions.preserveEntrySignatures = 'strict';
        config.css = {
            preprocessorOptions: {
                scss: {
                    // Bootstrap 5 uses legacy Sass APIs. Revisit with Bootstrap 6.
                    silenceDeprecations: ['import', 'color-functions', 'global-builtin', 'if-function'],
                },
            },
        };
    }
    return config;
}

// Reproduce production chunks without compressing or deleting them.
export function coverageBuilds(): UserConfig[] {
    return targets.map((target) => configFor(target, false));
}

function selectTargets(type: string) {
    if (type === 'all') return targets;
    if (type === 'behaviors') return behaviors;
    return targets.filter((target) => target.name === type);
}

export function cliConfig(type: string): UserConfig {
    const [primary, ...remaining] = selectTargets(type);
    if (!primary) throw new Error(`Unknown Vite BUILD_TYPE: ${type}`);
    const first = configFor(primary, true);
    if (!remaining.length) return first;

    // Keep Vite's CLI lock for the group. Each target owns its output and its plugin instances.
    const group: Plugin = {
        name: 'build-targets',
        async buildApp(builder) {
            const client = builder.environments.client;
            if (!client || client.config.build.outDir !== first.build?.outDir || client.config.build.watch)
                throw new Error('Use a single Vite target for output overrides or watch mode');
            await builder.build(client);
            const { root, base, cacheDir, logLevel = 'info', mode, build: options } = client.config;
            const { write, emptyOutDir, target, sourcemap, minify, assetsDir, assetsInlineLimit } = options;
            const shared = { write, emptyOutDir, target, sourcemap, minify, assetsDir, assetsInlineLimit };
            for (const entry of remaining) {
                const config = configFor(entry, true);
                await build({
                    ...config,
                    configFile: false,
                    root,
                    base,
                    cacheDir,
                    logLevel,
                    mode,
                    build: { ...config.build, ...shared },
                });
            }
        },
    };
    return { ...first, plugins: [first.plugins, group] };
}

export default defineConfig(cliConfig(process.env.BUILD_TYPE || 'app'));
