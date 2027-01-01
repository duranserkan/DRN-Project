import { spawn } from 'node:child_process';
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
import { inventory, origins, stopHost, suites } from './control.ts';
import { printHostedSummary, printScenarioCoverage } from './hostedOutput.ts';
import { comparePages, environments } from './pageCoverage.ts';
import { owners } from './pages.ts';

const integration = resolve(import.meta.dirname, '../../../../DRN.Test.Integration');
const sample = resolve(import.meta.dirname, '../../..');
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
    const child = spawn(
        process.execPath,
        [
            'node_modules/playwright/cli.js',
            'test',
            '--config',
            'buildwww/tests/hosted/playwright.config.ts',
            '--output',
            output,
        ],
        {
            cwd: sample,
            signal,
            timeout: probe ? 120_000 : 600_000,
            env: {
                ...environment,
                PLAYWRIGHT_BROWSERS_PATH: process.env.PLAYWRIGHT_BROWSERS_PATH || join(cache, 'ms-playwright'),
                SAMPLE_EXPECT_STRICT: 'true',
                PLAYWRIGHT_NO_COPY_PROMPT: '1',
                ...(probe ? { DRN_PRIVACY_PROBE: '1', DRN_BROWSER_CANARY: marker } : {}),
            },
            stdio: ['ignore', 'pipe', 'pipe', 'ipc'],
        },
    );
    let log = '';
    const collect = (data: Buffer) => {
        if (log.length < 262_144) log += data.toString();
        else controller.abort();
    };
    child.stdout?.on('data', collect);
    child.stderr?.on('data', collect);
    // Only the reporter sends progress over IPC. Keep stdout and stderr private.
    child.on('message', (message) => {
        if (typeof message !== 'object' || !message || !('hostedProgress' in message)) return;
        const line = message.hostedProgress;
        if (!probe && typeof line === 'string' && /^(?:Running |✓ )[a-zA-Z0-9 ,’.:/()›_-]{1,300}$/.test(line))
            console.log(line);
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
    for (const line of lines) {
        if (/^Hosted \w+ at [a-zA-Z]+\.spec\.ts:\d+$/.test(line)) console.error(line);
        if (/^(?:Missing browser proof|Unsuccessful scenario|Unexpected or duplicate scenario) [a-zA-Z/-]+$/.test(line))
            console.error(line);
    }
    const success = code === 0 && lines.includes('Hosted Razor coverage complete');
    const results = lines.find((line) => /^Hosted results( \d+){6}$/.test(line));
    if (!results) throw new Error('Missing hosted results');
    const [, , duration, passed, failed, skipped, didNotRun, covered] = results.split(' ').map(Number);
    printHostedSummary(success, duration!, passed!, failed!, skipped!, didNotRun!);
    printScenarioCoverage(covered!);
    if (!success) throw new Error('Incomplete browser run');
}

async function run() {
    process.umask(0o077);
    const report = process.env.DRN_HOSTED_LCOV;
    if (process.env.CI && !report) throw new Error('CI requires merged frontend coverage');
    using root = mkdtempDisposableSync(join(realpathSync('/tmp'), 'drn-web-'));
    const directory = root.path;
    process.env.DRN_BROWSER_DIRECTORY = directory;
    const environment: NodeJS.ProcessEnv = {
        PATH: process.env.PATH,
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
    stage = 'integration host startup';
    const host = spawn(
        'dotnet',
        [
            'bin/Release/net11.0/DRN.Test.Integration.dll',
            '--filter-class',
            'DRN.Test.Integration.Tests.Browser.BrowserHostTests',
            '--explicit',
            'only',
        ],
        {
            cwd: integration,
            signal,
            stdio: 'ignore',
            env: {
                ...environment,
                Environment: 'Development',
                DRN_BROWSER_REPOSITORY: resolve(integration, '..'),
                // Bootstrap runs before the factory clears providers. Silence the existing rule in this process only.
                NLog__internalLogLevel: 'Off',
                NLog__rules__0__minLevel: 'Off',
                DOTNET_ROOT: process.env.DOTNET_ROOT,
                DOTNET_CLI_HOME: directory,
                DOTNET_CLI_TELEMETRY_OPTOUT: '1',
                TESTINGPLATFORM_TELEMETRY_OPTOUT: '1',
                DrnAppDataSettings__DataPath: join(directory, 'data'),
                DrnAppDataSettings__TempPath: join(directory, 'temp'),
            },
        },
    );
    const stopped = waitForClose(host);
    let listening = false;
    try {
        await ready(directory, 'ready', 300_000, stopped);
        listening = true;
        stage = 'Razor Page discovery';
        const pages = await inventory();
        const errors = comparePages(pages, owners);
        if (errors.length) {
            for (const message of errors) console.error(message);
            throw new Error('Page inventory mismatch');
        }
        console.log(`Reconciled ${pages.length} Razor selectors across hosts and environments`);
        const urls = await origins();
        for (const suite of suites) environment[`DRN_URL_${suite}`] = urls[suite];
        const output = join(directory, 'output');
        mkdirSync(output);
        stage = 'browser readiness and privacy probes';
        await runBrowser(environment, output, true);
        stage = 'required hosted scenarios';
        const coverage = join(directory, 'coverage');
        if (report) {
            mkdirSync(coverage);
            environment.DRN_BROWSER_COVERAGE = coverage;
        }
        await runBrowser(environment, output, false);
        stage = 'host teardown';
        if (!(await stopHost()) || (await stopped) !== 0) throw new Error('Host did not complete');
        signal.throwIfAborted();
        if (report) {
            stage = 'frontend coverage merge';
            process.env.NODE_ENV = 'production';
            const { mergeCoverage } = await import('./mergeCoverage.ts');
            const filtered = !process.env.CI && process.env.DRN_FILTERED_COVERAGE === '1';
            await mergeCoverage(coverage, report, filtered, signal);
        }
        return !!report;
    } catch {
        const failure = join(directory, 'failure');
        if (existsSync(failure)) {
            const detail = readFileSync(failure, 'utf8');
            const stages = [
                'private PostgreSQL',
                'browser control',
                'host teardown',
                ...suites.map((suite) => suite + ' startup'),
                ...environments.flatMap((mode) => ['Sample', 'Nexus'].map((name) => name + ' ' + mode + ' discovery')),
            ];
            if (stages.includes(detail)) stage = detail;
        }
        if (listening && host.exitCode === null && host.signalCode === null && (await stopHost().catch(() => false)))
            await Promise.race([stopped, once(AbortSignal.timeout(30_000), 'abort')]);
        throw new Error('Hosted run failed');
    } finally {
        if (host.exitCode === null && host.signalCode === null && !host.killed) host.kill();
        await stopped;
    }
}

if (import.meta.main) {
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
    } catch {
        console.error(`Hosted Playwright failed during ${stage}.`);
        process.exitCode = 1;
    }
}
