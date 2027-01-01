import assert from 'node:assert/strict';
import type { Frame } from '@playwright/test';
import { test } from 'vitest';
import {
    compareOutcomes,
    comparePages,
    missingRenders,
    renderedPage,
    renderKey,
    type PageOwner,
    type PageSelector,
} from './pageCoverage.ts';
import { requiredScenarios } from './pages.ts';

const root: PageSelector = {
    host: 'Sample',
    environment: 'Development',
    area: '',
    page: '/Start',
    relativePath: '/Pages/Start.cshtml',
    pattern: '',
    access: 'anonymous',
    directBlocked: false,
    linkSuppressed: false,
    order: 0,
    methods: '',
};
const smoke: PageOwner = {
    page: root.page,
    pattern: '',
    access: 'anonymous',
    scenario: 'welcome',
    environments: ['Development'],
};
const diagnostic: PageSelector = {
    ...root,
    page: '/CompilationExceptionPage',
    relativePath: '/Areas/Developer/Pages/CompilationExceptionPage.cshtml',
    area: 'Developer',
    pattern: 'Developer/CompilationExceptionPage',
    directBlocked: true,
};
const alternate: PageOwner = {
    ...smoke,
    page: diagnostic.page,
    area: diagnostic.area,
    pattern: diagnostic.pattern,
    scenario: 'compilation',
    exclusion: 'CompilationExceptionPage requires a renderer-initialized failure. The middleware aborts direct access.',
};

test('root, custom aliases and same-named pages in another area have separate owners', () => {
    const area = { ...root, area: 'Ops', relativePath: '/Areas/Ops/Pages/Start.cshtml', pattern: 'Ops/Start' };
    const alias = { ...root, pattern: 'start-here' };
    assert.deepEqual(
        comparePages(
            [root, area, alias],
            [smoke, { ...smoke, area: 'Ops', pattern: area.pattern }, { ...smoke, pattern: alias.pattern }],
        ),
        [],
    );
    assert.match(comparePages([root, alias], [smoke]).join(), /Missing browser owner/);
});

test('a new environment-only page fails even if all previous pages still have owners', () => {
    const added: PageSelector = { ...root, environment: 'Production', page: '/New', pattern: 'New' };
    assert.match(comparePages([root, added], [smoke]).join(), /Missing browser owner.*Production.*New/);
});

test('renames report both stale and missing coverage and policy changes require review', () => {
    const errors = comparePages([{ ...root, page: '/Renamed' }], [smoke]);
    assert.match(errors.join(), /Stale owner.*Start/);
    assert.match(errors.join(), /Missing browser owner.*Renamed/);
    assert.match(comparePages([{ ...root, access: 'mfa' }], [smoke]).join(), /Access changed/);
    assert.match(comparePages([{ ...root, order: 1 }], [smoke]).join(), /Selector changed/);
    assert.match(comparePages([{ ...root, linkSuppressed: true }], [smoke]).join(), /Selector changed/);
    assert.match(comparePages([], [smoke]).join(), /No Razor Page selectors discovered/);
});

test('exclusions require a discovered blocked template, reason, alternate proof and no other owner', () => {
    assert.deepEqual(comparePages([diagnostic], [alternate]), []);
    assert.match(comparePages([root], [smoke, alternate]).join(), /Stale owner/);
    assert.match(comparePages([diagnostic], [{ ...alternate, exclusion: ' ' }]).join(), /Invalid direct/);
    assert.match(comparePages([diagnostic], [{ ...alternate, exclusion: 'skip' }]).join(), /Invalid direct/);
    assert.match(comparePages([diagnostic], [{ ...alternate, scenario: '' }]).join(), /Invalid owner/);
    assert.match(comparePages([diagnostic], [{ ...alternate, scenario: 'welcome' }]).join(), /Invalid direct/);
    assert.match(comparePages([{ ...diagnostic, directBlocked: false }], [alternate]).join(), /Invalid direct/);
    assert.match(comparePages([root], [smoke, { ...smoke, exclusion: 'skip' }]).join(), /contradictory/);
    assert.match(comparePages([root], [smoke, smoke]).join(), /Duplicate/);
});

test('only main-frame navigation or boosted HTML contributes evidence and queries stay private', () => {
    const frame = {} as Frame;
    const origin = 'https://sample.test';
    const request = {
        isNavigationRequest: () => true,
        headers: () => ({}),
        serviceWorker: () => null,
        method: () => 'GET',
    };
    const response = {
        request: () => request,
        frame: () => frame,
        url: () => origin + '/Profile?ticket=private',
        headers: () => ({ 'content-type': 'text/html; charset=utf-8' }),
        status: () => 200,
    };
    const expected = renderKey('GET', '/Profile', 200);
    assert.equal(renderedPage(response, frame, origin), expected);
    assert.equal(renderedPage(response, {} as Frame, origin), undefined);
    assert.equal(renderedPage(response, frame, 'https://other.test'), undefined);
    request.isNavigationRequest = () => false;
    assert.equal(renderedPage(response, frame, origin), undefined);
    request.headers = () => ({ 'hx-boosted': 'true' });
    assert.equal(renderedPage(response, frame, origin), expected);
    response.headers = () => ({ 'content-type': 'text/html-invalid' });
    assert.equal(renderedPage(response, frame, origin), undefined);
});

test('owners cannot opt into redirects or protected failures as render evidence', () => {
    const secured = { ...root, access: 'mfa' };
    for (const status of [303, 401, 403]) {
        const owner = { ...smoke, access: secured.access, status };
        assert.match(comparePages([secured], [owner]).join(), /Invalid owner/);
    }
    assert.match(comparePages([root], [{ ...smoke, status: 303 }]).join(), /Invalid owner/);
    assert.deepEqual(comparePages([root], [{ ...smoke, status: 403 }]), []);
});

test('a login redirect or a shared scenario name cannot prove a second page rendered', () => {
    const profile = { ...smoke, page: '/Profile', pattern: 'Profile', access: 'mfa' };
    const paths = new Set([
        renderKey('GET', '/', 200),
        renderKey('GET', '/Profile', 303),
        renderKey('GET', '/Login', 200),
    ]);
    assert.deepEqual(missingRenders('welcome', [smoke, profile], paths), [profile]);
    paths.add(renderKey('GET', '/Profile', 200));
    assert.deepEqual(missingRenders('welcome', [smoke, profile], paths), []);
});

test('the result view needs both a direct rejection and the confirmed POST', () => {
    const result = {
        ...smoke,
        page: '/User/ConfirmationResult',
        pattern: 'User/ConfirmationResult',
        scenario: 'signup',
        renderedByPost: { page: '/User/ConfirmEmail', reason: 'The result filter returns 404 on direct access.' },
    };
    const paths = new Set([renderKey('GET', result.page, 404)]);
    assert.deepEqual(missingRenders('signup', [result], paths), [result]);
    paths.add(renderKey('POST', result.renderedByPost.page, 200));
    assert.deepEqual(missingRenders('signup', [result], paths), []);
    assert.match(comparePages([], [{ ...result, page: '/Other' }]).join(), /Invalid alternate render/);
});

test('each public visit and HTMX feedback regression needs its own browser proof', () => {
    const passed = requiredScenarios.map((scenario) => ({ scenario, completed: true }));
    assert.deepEqual(compareOutcomes(requiredScenarios, passed), []);
    for (const missing of [
        'boosted-heading',
        'boosted-history',
        'home-revisits',
        'feedback-account-switch',
        'feedback-retention',
    ]) {
        const remaining = passed.filter((result) => result.scenario !== missing);
        assert.deepEqual(compareOutcomes(requiredScenarios, remaining), [`Missing browser proof ${missing}`]);
    }
});

test('filtered, skipped, empty and duplicate scenarios cannot satisfy the required set', () => {
    const passed = { scenario: smoke.scenario, completed: true };
    assert.deepEqual(compareOutcomes(['welcome'], [passed]), []);
    assert.match(compareOutcomes(['welcome', 'login'], [passed]).join(), /Missing browser proof login/);
    assert.match(compareOutcomes(['welcome'], [{ ...passed, completed: false }]).join(), /Unsuccessful/);
    assert.match(compareOutcomes(['welcome'], [passed, passed]).join(), /duplicate/);
    assert.match(compareOutcomes([], []).join(), /Empty/);
});
