import { spawn, type ChildProcess } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import {
    existsSync,
    lstatSync,
    mkdirSync,
    mkdtempDisposableSync,
    readdirSync,
    readFileSync,
    realpathSync,
    watch,
} from 'node:fs';
import { homedir } from 'node:os';
import { join, resolve } from 'node:path';
import { waitForClose } from '../childProcess.ts';
import { origins, stopHost, suites } from './control.ts';
import { ManagedHostedOutput } from './hostedOutput.ts';

const sample = resolve(import.meta.dirname, '../../..');
const repository = realpathSync(resolve(sample, '..'));
const playwright = ['node_modules/playwright/cli.js', 'test', '--config', 'buildwww/tests/hosted/playwright.config.ts'];
const controller = new AbortController();
const { signal } = controller;
let stage = 'initialization';

async function ready(directory: string, name: string, deadline: number, stopped?: Promise<number | null>) {
    const path = join(directory, name);
    const watcher = watch(directory);
    const timeout = AbortSignal.any([signal, AbortSignal.timeout(deadline)]);
    try {
        while (!existsSync(path)) {
            const change = once(watcher, 'change', { signal: timeout });
            const event = stopped ? await Promise.race([change, stopped]) : await change;
            if (!Array.isArray(event)) throw new Error('Host stopped');
        }
    } finally {
        watcher.close();
    }
}

function checkOutput(directory: string, markers: string[]) {
    for (const item of readdirSync(directory, { withFileTypes: true })) {
        const path = join(directory, item.name);
        if (item.isDirectory()) checkOutput(path, markers);
        else {
            if (!item.isFile() || item.name !== '.last-run.json') throw new Error('Unexpected browser artifact');
            const content = readFileSync(path, 'utf8');
            if (markers.some((value) => content.includes(value))) throw new Error('Unsafe output');
        }
    }
}

async function runBrowser(environment: NodeJS.ProcessEnv, output: string, probe: boolean) {
    signal.throwIfAborted();
    const cache =
        process.platform === 'darwin'
            ? join(homedir(), 'Library/Caches')
            : process.env.XDG_CACHE_HOME || join(homedir(), '.cache');
    const marker = randomUUID() + '@probe.invalid';
    const markers = [marker, encodeURIComponent(marker), Buffer.from(marker).toString('base64')];
    const child = spawn(process.execPath, [...playwright, '--output', output], {
        cwd: sample,
        signal,
        timeout: probe ? 120_000 : 600_000,
        env: {
            ...environment,
            PLAYWRIGHT_BROWSERS_PATH: process.env.PLAYWRIGHT_BROWSERS_PATH || join(cache, 'ms-playwright'),
            PLAYWRIGHT_NO_COPY_PROMPT: '1',
            ...(probe ? { DRN_PRIVACY_PROBE: '1', DRN_BROWSER_CANARY: marker } : {}),
        },
        stdio: ['ignore', 'pipe', 'pipe', 'ipc'],
    });
    let log = '';
    const collect = (data: Buffer) => {
        if (log.length < 262_144) log += data.toString();
        else controller.abort();
    };
    child.stdout?.on('data', collect);
    child.stderr?.on('data', collect);
    const results = new ManagedHostedOutput();
    child.on('message', (message) => {
        if (!probe) results.receive(message);
    });
    const code = await waitForClose(child);
    signal.throwIfAborted();
    if (markers.some((value) => log.includes(value))) throw new Error('Unsafe browser diagnostics');
    checkOutput(output, markers);
    const lines = log.split(/\r?\n/);
    if (probe) {
        if (code !== 1 || !lines.includes('Hosted privacy failures observed')) throw new Error('Privacy checks failed');
        return;
    }
    if (!results.finish(code, lines.includes('Hosted Razor coverage complete')))
        throw new Error('Incomplete browser run');
}

async function hostedEnvironment(directory: string) {
    const environment: NodeJS.ProcessEnv = {
        // Both entry points use absolute paths. Child tools must never search npm or workspace directories.
        PATH: '/usr/bin:/bin',
        CI: process.env.CI,
        HOME: directory,
        TMPDIR: directory,
        DRN_BROWSER_DIRECTORY: directory,
    };
    const transport = process.env.DRN_BROWSER_TRANSPORT;
    if (process.env.CI && !transport) throw new Error('Missing browser container');
    if (transport) {
        stage = 'browser transport';
        await ready(transport, 'browser.sock', 30_000);
        const socket = join(transport, 'browser.sock');
        if (!lstatSync(socket).isSocket()) throw new Error('Invalid browser socket');
        environment.DRN_BROWSER_WS = `ws+unix://localhost${socket}:/`;
    }
    return environment;
}

class BrowserHostConfigurationError extends Error {}

function isProjectList(value: unknown): value is string[] {
    return Array.isArray(value) && value.every((project: unknown) => typeof project === 'string');
}

function localBrowserHost(root: string) {
    const inventory: unknown = JSON.parse(
        readFileSync(join(root, '.github/actions/ci-settings/repository.json'), 'utf8'),
    );
    if (
        !inventory ||
        typeof inventory !== 'object' ||
        !('browserHost' in inventory) ||
        typeof inventory.browserHost !== 'string' ||
        !('apps' in inventory) ||
        !isProjectList(inventory.apps) ||
        !('backendTests' in inventory) ||
        !isProjectList(inventory.backendTests) ||
        !inventory.backendTests.length
    )
        throw new BrowserHostConfigurationError('Invalid browser host inventory');

    const host = inventory.browserHost.toLowerCase();
    for (const projects of [inventory.apps, inventory.backendTests]) {
        if (projects.some((project) => project.toLowerCase() === host))
            throw new BrowserHostConfigurationError('The browser host must be separate from apps and backend tests');
    }
    return inventory.browserHost;
}

export function browserHost(root: string, env: NodeJS.ProcessEnv) {
    const retiredSettings = [
        'SAMPLE_EXPECT_STRICT',
        'SAMPLE_HOSTED_URL',
        'SAMPLE_TEST_EMAIL',
        'SAMPLE_TEST_PASSWORD',
        'SAMPLE_TEST_RECOVERY_CODE',
        'SAMPLE_LAX_HOSTED_URL',
        'SAMPLE_LAX_TEST_EMAIL',
        'SAMPLE_LAX_TEST_PASSWORD',
        'SAMPLE_LAX_TEST_RECOVERY_CODE',
    ];
    if (retiredSettings.some((key) => env[key] !== undefined))
        throw new BrowserHostConfigurationError(
            'Hosted tests use disposable hosts only. Unset the legacy Sample host, policy and account variables.',
        );

    // CI already validated the host against the protected inventory. Never read candidate settings there.
    const project = env.DRN_BROWSER_HOST_PROJECT;
    const name = env.CI ? project?.split('/')[0] : localBrowserHost(root);
    if (
        typeof name !== 'string' ||
        name.length > 100 ||
        !/^[A-Za-z0-9][A-Za-z0-9_-]*(?:\.[A-Za-z0-9][A-Za-z0-9_-]*)*$/.test(name) ||
        /-$|\.csproj$/i.test(name)
    )
        throw new Error('Unexpected browser host project');
    const path = `${name}/${name}.csproj`;
    if (env.CI && project !== path) throw new Error('Unexpected browser host project');
    return { name, path };
}

async function buildHost(project: string) {
    const path = join(repository, project);
    if (realpathSync(path) !== path) throw new Error('Linked browser host project');
    const build = spawn('dotnet', ['build', path, '--configuration', 'Release', '-p:RestoreLockedMode=true'], {
        cwd: sample,
        stdio: 'inherit',
        signal,
    });
    if ((await waitForClose(build)) !== 0) throw new Error('Browser host build failed');
    signal.throwIfAborted();
}

function startHost(hostName: string, directory: string, environment: NodeJS.ProcessEnv) {
    const hostDirectory = join(repository, hostName);
    const executable = join(hostDirectory, 'bin/Release/net11.0', hostName);
    if (realpathSync(executable) !== executable) throw new Error('Linked browser host executable');
    return spawn(executable, [], {
        cwd: hostDirectory,
        signal,
        stdio: 'ignore',
        env: {
            ...environment,
            Environment: 'Development',
            DRN_BROWSER_REPOSITORY: repository,
            // Bootstrap runs before the factory clears providers. Silence the existing rule in this process only.
            NLog__internalLogLevel: 'Off',
            NLog__rules__0__minLevel: 'Off',
            DOTNET_ROOT: process.env.DOTNET_ROOT,
            DOTNET_CLI_HOME: directory,
            DOTNET_CLI_TELEMETRY_OPTOUT: '1',
            DrnAppDataSettings__DataPath: join(directory, 'data'),
            DrnAppDataSettings__TempPath: join(directory, 'temp'),
        },
    });
}

async function runJourneys(directory: string, environment: NodeJS.ProcessEnv, coverage: string | undefined) {
    stage = 'browser origins';
    const urls = await origins();
    for (const suite of suites) environment[`DRN_URL_${suite}`] = urls[suite];
    const output = join(directory, 'output');
    mkdirSync(output);
    stage = 'browser readiness and privacy probes';
    await runBrowser(environment, output, true);
    stage = 'required hosted scenarios';
    if (coverage) {
        mkdirSync(coverage);
        environment.DRN_BROWSER_COVERAGE = coverage;
    }
    await runBrowser(environment, output, false);
}

function readHostFailure(directory: string) {
    const failure = join(directory, 'failure');
    if (!existsSync(failure)) return;
    const detail = readFileSync(failure, 'utf8');
    const stages = [
        'private PostgreSQL',
        'browser control',
        'host teardown',
        ...suites.map((suite) => suite + ' startup'),
    ];
    if (stages.includes(detail)) stage = detail;
}

export async function closeHost(
    host: Pick<ChildProcess, 'exitCode' | 'signalCode' | 'killed' | 'kill' | 'unref'>,
    stopped: Promise<number | null>,
    listening: boolean,
) {
    const running = () => host.exitCode === null && host.signalCode === null;
    const timeout = Promise.withResolvers<never>();
    let timer = setTimeout(() => {
        // SIGTERM requests cooperative cancellation. Container disposal may still be waiting on Docker.
        if (running()) host.kill('SIGKILL');
        timer = setTimeout(() => {
            if (running()) host.unref();
            timeout.reject(new Error('Host shutdown timed out'));
        }, 5_000);
    }, 30_000);
    try {
        const acknowledged =
            listening &&
            running() &&
            !host.killed &&
            (await Promise.race([stopHost().catch(() => false), timeout.promise]));
        if (!acknowledged && running() && !host.killed) host.kill();
        const code = await Promise.race([stopped, timeout.promise]);
        if (code !== 0 || !acknowledged) throw new Error('Host did not complete');
    } finally {
        clearTimeout(timer);
    }
}

async function run() {
    stage = 'browser host configuration';
    const project = browserHost(repository, process.env);
    if (!process.env.CI) {
        stage = 'browser host build';
        await buildHost(project.path);
    }
    stage = 'initialization';
    process.umask(0o077);
    const report = process.env.DRN_HOSTED_LCOV;
    if (process.env.CI && !report) throw new Error('CI requires merged frontend coverage');
    using root = mkdtempDisposableSync(join(realpathSync('/tmp'), 'drn-web-'));
    const directory = root.path;
    process.env.DRN_BROWSER_DIRECTORY = directory;
    const environment = await hostedEnvironment(directory);
    const coverage = report ? join(directory, 'coverage') : undefined;
    stage = 'browser host startup';
    const host = startHost(project.name, directory, environment);
    const stopped = waitForClose(host);
    let listening = false;
    try {
        try {
            await ready(directory, 'ready', 300_000, stopped);
            listening = true;
            await runJourneys(directory, environment, coverage);
            stage = 'host teardown';
        } finally {
            await closeHost(host, stopped, listening);
        }
        signal.throwIfAborted();
        if (report && coverage) {
            stage = 'frontend coverage merge';
            process.env.NODE_ENV = 'production';
            const { mergeCoverage } = await import('./mergeCoverage.ts');
            const filtered = !process.env.CI && process.env.DRN_FILTERED_COVERAGE === '1';
            await mergeCoverage(coverage, report, filtered, signal);
        }
        return !!report;
    } catch {
        readHostFailure(directory);
        throw new Error('Hosted run failed');
    }
}

async function main(args: string[]) {
    if (args.length) {
        if (args.length !== 1 || args[0] !== '--list') {
            console.error('Hosted tests accept only --list or no arguments.');
            process.exitCode = 1;
            return;
        }
        const discovery = spawn(process.execPath, [...playwright, '--list'], {
            cwd: sample,
            env: { PATH: '/usr/bin:/bin' },
            stdio: 'inherit',
        });
        process.exitCode = (await waitForClose(discovery)) ?? 1;
        return;
    }

    const cancel = () => {
        process.exitCode = 1;
        controller.abort();
    };
    process.once('SIGINT', cancel);
    process.once('SIGTERM', cancel);
    try {
        const merged = await run();
        signal.throwIfAborted();
        if (merged) console.log('Hosted JavaScript coverage merged');
        console.log('Hosted Razor coverage complete');
    } catch (error) {
        if (error instanceof BrowserHostConfigurationError) console.error(error.message);
        else console.error(`Hosted Playwright failed during ${stage}.`);
        process.exitCode = 1;
    }
}

if (import.meta.main) await main(process.argv.slice(2));
