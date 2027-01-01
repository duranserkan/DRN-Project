import assert from 'node:assert/strict';
import { test } from 'vitest';
import { hostedLabel } from './hostedOutput.ts';

const location = { file: '/private/tests/new-page.spec.ts', line: 6, column: 5 };
const source = 'new-page.spec.ts:6:5';

test('discovered titles include new parameterized cases without a registry', () => {
    const title = '/NewPage renders its own page with HTTP 200';
    assert.equal(hostedLabel({ location, title }), `${source} › ${title}`);
});

test('unsafe titles fall back to the source location', () => {
    for (const title of [
        '/Reset?ticket=secret',
        'https://example.test',
        'reader@example.test',
        'title\n::warning::private',
    ])
        assert.equal(hostedLabel({ location, title }), source);
});
