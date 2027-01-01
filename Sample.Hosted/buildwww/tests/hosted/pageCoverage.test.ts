import assert from 'node:assert/strict';
import type { Frame } from '@playwright/test';
import { test } from 'vitest';
import { compareOutcomes, renderedPage, requireRenders } from './pageCoverage.ts';
import { requiredRenders } from './pages.ts';

test('only successful main-frame navigations or boosted HTML count and queries stay private', () => {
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
        url: () => origin + '/User/ConfirmEmail?ticket=private',
        headers: () => ({ 'content-type': 'text/html; charset=utf-8' }),
        status: () => 200,
    };
    const preview = renderedPage(response, frame, origin);
    assert.equal(preview, 'GET /User/ConfirmEmail');
    assert.equal(renderedPage(response, {} as Frame, origin), undefined);
    assert.equal(renderedPage(response, frame, 'https://other.test'), undefined);
    for (const status of [303, 401, 403, 404]) {
        assert.equal(renderedPage({ ...response, status: () => status }, frame, origin), undefined);
    }
    request.method = () => 'POST';
    const confirmed = renderedPage(response, frame, origin);
    assert.equal(confirmed, 'POST /User/ConfirmEmail');
    request.isNavigationRequest = () => false;
    assert.equal(renderedPage(response, frame, origin), undefined);
    request.headers = () => ({ 'hx-boosted': 'true' });
    assert.equal(renderedPage(response, frame, origin), confirmed);
    response.headers = () => ({ 'content-type': 'text/html-invalid' });
    assert.equal(renderedPage(response, frame, origin), undefined);
});

test('signup requires a tracked page and the confirmation POST in addition to the preview', () => {
    assert.throws(() => requireRenders('signup', undefined), /Required Razor response missing/);
    const observed = new Set(requiredRenders.signup);
    requireRenders('signup', observed);
    observed.delete('POST /User/ConfirmEmail');
    assert.throws(() => requireRenders('signup', observed), /Required Razor response missing/);
});

test('unsuccessful, empty and duplicate scenarios cannot satisfy the required set', () => {
    const passed = { scenario: 'home', completed: true };
    assert.match(compareOutcomes(['home'], [{ ...passed, completed: false }]).join(), /Unsuccessful/);
    assert.match(compareOutcomes(['home'], [passed, passed]).join(), /duplicate/);
    assert.match(compareOutcomes([], []).join(), /Empty/);
});
