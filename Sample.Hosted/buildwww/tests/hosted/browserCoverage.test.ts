import { encode } from '@jridgewell/sourcemap-codec';
import type { Page } from '@playwright/test';
import assert from 'node:assert/strict';
import { hash } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempDisposableSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { setImmediate as nextTurn } from 'node:timers/promises';
import type { InlineConfig } from 'vite';
import { test, vi } from 'vitest';
import { closeTabs, scriptHits } from './browserCoverage.ts';
import { mapHits, mergeCoverage, mergeLineHits } from './mergeCoverage.ts';

const build = vi.hoisted(() => vi.fn());
vi.mock('vite', () => ({ build }));
vi.mock('../../../vite.config.ts', () => ({ coverageBuilds: () => [{ build: { outDir: 'wwwroot/app' } }] }));

function entry(file: string, code = 'x') {
    return {
        code,
        isEntry: true,
        modules: { [file]: { renderedLength: code.length } },
        map: { sources: ['../../' + file], mappings: encode([[[0, 0, 0, 0]]]) },
    };
}

function recordedEntry(directory: string) {
    const coverage = join(directory, 'coverage');
    const report = join(directory, 'unit.info');
    const summary = join(directory, 'summary.md');
    vi.stubEnv('GITHUB_STEP_SUMMARY', summary);
    vi.spyOn(console, 'log').mockImplementation(() => {});
    const file = 'buildwww/app/ts/home.ts';
    const unit = `SF:${file}\nDA:1,0\nLH:0\nend_of_record\n`;
    const chunk = entry(file);
    mkdirSync(coverage);
    writeFileSync(join(coverage, hash('sha256', chunk.code)), Uint8Array.of(1));
    writeFileSync(report, unit);
    return { coverage, report, summary, unit, chunk };
}

test.each([false, true])('coverage publication after the final build (aborted=%s)', async (aborted) => {
    using directory = mkdtempDisposableSync(join(process.cwd(), '.coverage-test-'));
    const { coverage, report, summary, unit, chunk } = recordedEntry(directory.path);
    const controller = new AbortController();
    build.mockImplementationOnce((config: InlineConfig) => {
        assert.equal(config.configFile, false);
        assert.equal(config.build?.sourcemap, 'hidden');
        assert.equal(config.build?.write, false);
        assert.equal(config.build?.emptyOutDir, false);
        if (aborted) controller.abort();
        return { output: [{ type: 'chunk', ...chunk }] };
    });
    const merge = mergeCoverage(coverage, report, false, controller.signal);
    if (aborted) {
        await assert.rejects(merge, { name: 'AbortError' });
        assert.equal(readFileSync(report, 'utf8'), unit);
        assert.equal(existsSync(summary), false);
    } else {
        await merge;
        assert.match(readFileSync(report, 'utf8'), /DA:1,1\nLH:1/);
        assert.match(readFileSync(summary, 'utf8'), /Vitest \+ hosted Playwright/);
    }
});

test('a matched entry cannot hide a stale browser digest, even for filtered coverage', async () => {
    using directory = mkdtempDisposableSync(join(process.cwd(), '.coverage-test-'));
    const { coverage, report, summary, unit, chunk } = recordedEntry(directory.path);
    writeFileSync(join(coverage, hash('sha256', 'y')), Uint8Array.of(1));
    build.mockReturnValueOnce({ output: [{ type: 'chunk', ...chunk }] });
    await assert.rejects(
        mergeCoverage(coverage, report, true, new AbortController().signal),
        /Hosted bundles differ from coverage builds/,
    );
    assert.equal(readFileSync(report, 'utf8'), unit);
    assert.equal(existsSync(summary), false);
});

test('teardown waits for sibling tabs and keeps browser failure details private', async () => {
    let closed = false;
    const broken = {
        async close(): Promise<void> {
            throw new Error('private@example.test');
        },
    } as Page;
    const sibling = {
        async close() {
            await nextTurn();
            closed = true;
        },
    } as Page;
    await assert.rejects(closeTabs({ pages: () => [broken, sibling] }), { message: 'Hosted tab teardown failed' });
    assert.equal(closed, true);
});

test('V8 block and function ranges override their parents independently of order', () => {
    const hits = scriptHits(8, [
        { startOffset: 2, endOffset: 6, count: 0 },
        { startOffset: 0, endOffset: 8, count: 3 },
        { startOffset: 2, endOffset: 4, count: 1 },
    ]);
    assert.deepEqual([...hits], [1, 1, 1, 1, 0, 0, 1, 1]);
});

test('source maps translate UTF-16 offsets, skip vendor code and union hits from separate bundles', () => {
    const map = {
        sources: ['../../buildwww/lib/react/card.tsx', '../../node_modules/vendor/index.js', null],
        mappings: encode([
            [[0, 1, 1, 0], [2, 0, 4, 0], [3]],
            [
                [0, 0, 5, 0],
                [1, 0, 6, 0],
                [2, 2, 1, 0],
            ],
        ]),
    };
    const file = 'buildwww/lib/react/card.tsx';
    const chunk = { ...entry(file, '😀ab\nxyz'), map };
    const first = mapHits('wwwroot/app', chunk, Uint8Array.from([1, 1, 1, 1, 0, 0, 0, 1]));
    const second = mapHits('wwwroot/app', chunk, Uint8Array.from([0, 0, 0, 0, 0, 1, 0, 0]));
    assert.ok(first && second);
    assert.deepEqual(first.files, new Map([[file, new Set([5])]]));
    assert.deepEqual(second.files, new Map([[file, new Set([6])]]));
    const report = `SF:${file}\nDA:5,0\nDA:6,0\nLH:0\nend_of_record`;
    assert.equal(mergeLineHits(report, [first, second]), `SF:${file}\nDA:5,1\nDA:6,1\nLH:2\nend_of_record`);
    assert.throws(() => mapHits('wwwroot/app', chunk, new Uint8Array(1)), /offsets/);
});

test('layout hits cannot mask missing measurements or mappings for the HTMX journey', () => {
    const directory = 'wwwroot/app';
    const hits = Uint8Array.of(1);
    const layout = mapHits(directory, entry('buildwww/app/ts/appPreload.ts'), hits);
    const htmx = entry('buildwww/app/ts/behaviors/test/unhandled-browser-exception.ts');
    assert.throws(() => mapHits(directory, htmx, undefined), /Missing browser coverage/);
    assert.throws(() => mapHits(directory, { ...htmx, map: null }, hits), /Missing source map/);
    assert.throws(() => mapHits(directory, htmx, Uint8Array.of(0)), /Missing mapped/);
    const vendor = entry('node_modules/vendor/index.js');
    assert.throws(() => mapHits(directory, { ...htmx, map: vendor.map }, hits), /Missing mapped/);
    const behavior = mapHits(directory, htmx, hits);
    assert.ok(layout && behavior);
    const partial = 'SF:Sample.Hosted/buildwww/app/ts/appPreload.ts\nDA:1,0\nLH:0\nend_of_record';
    assert.throws(() => mergeLineHits(partial, [layout, behavior]), /Required entry missing/);
    assert.equal(mergeLineHits(partial, [layout, behavior], true), partial.replace('DA:1,0\nLH:0', 'DA:1,1\nLH:1'));
});

test('vendor-only entries and unused lazy chunks do not require project hits', () => {
    const vendor = entry('node_modules/vendor/index.js');
    const lazy = { ...entry('buildwww/app/ts/lazy.ts'), isEntry: false };
    assert.equal(mapHits('wwwroot/app', vendor, undefined), undefined);
    assert.equal(mapHits('wwwroot/app', vendor, Uint8Array.of(1)), undefined);
    assert.equal(mapHits('wwwroot/app', lazy, undefined), undefined);
});

test.each(['', 'Sample.Hosted/'])('LCOV preserves %s paths, filters, checksums and unit counters', (prefix) => {
    const file = 'buildwww/app/ts/home.ts';
    const report = [
        'TN:',
        'SF:' + prefix + file,
        'FN:1,load',
        'FNDA:4,load',
        'BRDA:2,0,0,0',
        'DA:1,4',
        'DA:2,0,abc',
        'DA:3,0',
        'LH:1',
        'LF:3',
        'end_of_record',
        'SF:' + prefix + 'buildwww/app/ts/other.ts',
        'DA:2,0',
        'LH:0',
        'LF:1',
        'end_of_record',
        '',
    ].join('\n');
    const files = new Map([[file, new Set([1, 2, 99])]]);
    const bundles = [
        { required: true, files },
        { required: true, files },
    ];
    const merged = mergeLineHits(report, bundles);
    assert.equal(merged, report.replace('DA:2,0,abc', 'DA:2,1,abc').replace('LH:1', 'LH:2'));
    assert.equal(mergeLineHits(merged, bundles), merged);
    assert.throws(() => mergeLineHits(report, []), /No browser lines/);
    assert.equal(mergeLineHits(report, [], true), report);
});
