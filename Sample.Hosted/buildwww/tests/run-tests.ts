import { spawn } from 'node:child_process';
import { copyFileSync, globSync, mkdtempDisposableSync, statSync } from 'node:fs';
import { basename, dirname, join, matchesGlob, normalize, relative, sep } from 'node:path';
import { tmpdir } from 'node:os';
import { parseArgs } from 'node:util';
import { startVitest, type CoverageOptions } from 'vitest/node';
import { defaultCoverageExcludes, unitTestPattern } from '../../vitest.config.ts';
import { coverageReportPath } from '../../../.github/actions/frontend-validation/coverage.mts';
import { waitForClose } from './childProcess.ts';
import { printCoverageReport } from './reporters/summary.ts';

const { values, positionals: testFiles } = parseArgs({
    allowPositionals: true,
    options: {
        browser: { type: 'boolean' },
        hosted: { type: 'boolean' },
        'default-pattern': { type: 'string', multiple: true },
        coverage: { type: 'boolean' },
        include: { type: 'string', multiple: true },
        exclude: { type: 'string', multiple: true },
        report: { type: 'string' },
    },
});

function runNode(args: string[], env = process.env): Promise<number> {
    const child = spawn(process.execPath, args, { stdio: 'inherit', env });
    const logError = (error: Error) => console.error(error);
    child.once('error', logError);
    return waitForClose(child).then((code) => {
        child.off('error', logError);
        return code ?? 1;
    });
}

const collectCoverage = values.coverage || (values.hosted && process.env.CI === 'true');
const report = collectCoverage ? coverageReportPath(values.report ?? 'coverage-frontend.info') : undefined;
// Keep the intermediate LCOV private until both suites succeed. The hosted runner
// accepts report paths only inside the frontend package.
const coverageRoot = values.hosted ? process.cwd() : tmpdir();
using output = report ? mkdtempDisposableSync(join(coverageRoot, '.sample-unit-coverage-')) : undefined;
const coverage: CoverageOptions = { enabled: output !== undefined };
if (output) {
    coverage.reportsDirectory = output.path;
    if (values.include) {
        coverage.include = values.include.map((pattern) => {
            if (!statSync(pattern, { throwIfNoEntry: false })?.isFile()) return pattern;
            // Vitest treats plain paths as directories. A single-choice glob matches the exact filename.
            const file = relative('.', pattern);
            return join(dirname(file), `@(${basename(file)})`)
                .split(sep)
                .join('/');
        });
    }
    // Exact test selection narrows Vitest's automatic coverage exclusions.
    coverage.exclude = [...(values.exclude ?? defaultCoverageExcludes), unitTestPattern];
} else if (values.include || values.exclude || values.report) {
    throw new Error('Coverage options require --coverage.');
}

// Resolve selectors against discovered unit tests before configuring Vitest.
const defaultPatterns = values['default-pattern'];
const unitFiles = globSync(unitTestPattern).filter(
    (file) => !defaultPatterns || defaultPatterns.some((pattern) => matchesGlob(file, pattern)),
);
if (!unitFiles.length) {
    const filter = defaultPatterns?.length ? ` for ${defaultPatterns.join(', ')}` : '';
    throw new Error(`No matching frontend unit tests found${filter}`);
}
const selectedFiles = new Set<string>();
for (const selector of testFiles) {
    const pattern = normalize(selector);
    const matches = unitFiles.filter((file) => matchesGlob(file, pattern));
    if (!matches.length) throw new Error(`No matching frontend unit tests found for ${selector}`);
    for (const file of matches) selectedFiles.add(file);
}
const files = testFiles.length ? selectedFiles : unitFiles;
// Vitest's positional filters also match substrings of other paths.
const include = Array.from(files, (file) =>
    file
        .split(sep)
        .join('/')
        .replace(/[\\()[\]{}*?!+@|]/g, String.raw`\$&`),
);
const browser = values.browser ? runNode(['--run', 'test:browser']) : 0;
let browserStatus: number;
try {
    await startVitest([], { run: true, include, coverage });
} finally {
    // Preparation and shutdown can throw before Vitest sets its exit code.
    browserStatus = await browser;
}
const unitStatus = process.exitCode ?? 0;
process.exitCode = unitStatus || browserStatus;
const intermediate = output && join(output.path, 'lcov.info');
if (unitStatus === 0 && report && intermediate) {
    if (!values.hosted) copyFileSync(intermediate, coverageReportPath(report));
    const requiredSources = values.include || values.exclude ? [] : globSync('buildwww/{app,lib}/**/*.tsx');
    if (!printCoverageReport(values.hosted ? intermediate : report, requiredSources)) process.exitCode = 1;
}
if (values.hosted && process.exitCode === 0) {
    // The fixture suite already installed Chromium when both browser suites were requested.
    const env = {
        ...process.env,
        HOSTED_LCOV: intermediate,
        DRN_HOSTED_LCOV: intermediate,
        DRN_FILTERED_COVERAGE: values.include || values.exclude ? '1' : '0',
    };
    process.exitCode = await runNode(['--run', values.browser ? 'test:browser:managed' : 'test:browser:full'], env);
    if (process.exitCode === 0 && report && intermediate) copyFileSync(intermediate, coverageReportPath(report));
}
