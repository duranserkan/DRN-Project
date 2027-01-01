import type { Frame, Request, Response } from '@playwright/test';

type Environment = 'Development' | 'Staging' | 'Production';
export type Host = 'Sample' | 'Nexus';

// The integration host supplies one row for each matchable page selector.
export type PageSelector = {
    host: Host;
    environment: Environment;
    area: string;
    page: string;
    relativePath: string;
    pattern: string;
    access: string;
    directBlocked: boolean;
    linkSuppressed: boolean;
    order: number;
    methods: string;
};

export type PageOwner = {
    page: string;
    area?: string;
    host?: Host;
    environments?: readonly Environment[];
    pattern?: string;
    access: string;
    scenario: string;
    status?: number;
    renderedByPost?: { page: string; reason: string };
    exclusion?: string;
    linkSuppressed?: boolean;
    order?: number;
    methods?: string;
};

export type Outcome = { scenario: string; completed: boolean };

export const environments: readonly Environment[] = ['Development', 'Staging', 'Production'];

function selectorKey({ host, environment, area, page, pattern }: PageSelector) {
    return JSON.stringify([host, environment, area, page, pattern]);
}

function expectedSelector(owner: PageOwner, environment: Environment): PageSelector {
    const { area = '', host = 'Sample', page, access } = owner;
    return {
        host,
        environment,
        area,
        page,
        relativePath: (area ? `/Areas/${area}` : '') + `/Pages${page}.cshtml`,
        pattern: owner.pattern ?? (area ? area + page : page.slice(1)),
        access,
        directBlocked: owner.exclusion !== undefined,
        linkSuppressed: owner.linkSuppressed ?? false,
        order: owner.order ?? 0,
        methods: owner.methods ?? '',
    };
}

function validExclusion(owner: PageOwner, selector: PageSelector) {
    // These are the two renderer-only models protected by HttpScopeMiddleware.
    return (
        selector.area === 'Developer' &&
        ((selector.page === '/RuntimeExceptionPage' && owner.scenario === 'developer') ||
            (selector.page === '/CompilationExceptionPage' && owner.scenario === 'compilation')) &&
        selector.pattern === selector.area + selector.page &&
        !!owner.exclusion?.startsWith(selector.page.slice(1) + ' requires ') &&
        owner.exclusion.includes('middleware aborts direct access')
    );
}

export function comparePages(discovered: readonly PageSelector[], owners: readonly PageOwner[]): string[] {
    const errors: string[] = [];
    if (!discovered.length) errors.push('No Razor Page selectors discovered');
    const available = new Map<string, PageSelector>();
    for (const selector of discovered) {
        const key = selectorKey(selector);
        if (available.has(key)) errors.push(`Duplicate selector ${key}`);
        available.set(key, selector);
    }
    const claimed = new Set<string>();
    for (const owner of owners) {
        const scope = owner.environments ?? environments;
        const status = owner.status ?? 200;
        const publicError = owner.access === 'anonymous' && status >= 400 && status < 600;
        if (!owner.scenario.trim() || !scope.length || (status !== 200 && !publicError))
            errors.push(`Invalid owner ${owner.page}`);
        for (const environment of scope) {
            const expected = expectedSelector(owner, environment);
            const key = selectorKey(expected);
            const resultPage =
                expected.host === 'Sample' && !expected.area && owner.page === '/User/ConfirmationResult';
            if (
                resultPage !== !!owner.renderedByPost ||
                (owner.renderedByPost &&
                    (expected.pattern !== 'User/ConfirmationResult' ||
                        owner.scenario !== 'signup' ||
                        owner.renderedByPost.page !== '/User/ConfirmEmail' ||
                        !owner.renderedByPost.reason.includes('404')))
            )
                errors.push(`Invalid alternate render ${key}`);
            if (claimed.has(key)) errors.push(`Duplicate or contradictory owner ${key}`);
            claimed.add(key);
            const actual = available.get(key);
            if (!actual || actual.relativePath !== expected.relativePath) {
                errors.push(`Stale owner ${key}`);
                continue;
            }
            if (actual.access !== expected.access) errors.push(`Access changed ${key}`);
            if (
                actual.linkSuppressed !== expected.linkSuppressed ||
                actual.order !== expected.order ||
                actual.methods !== expected.methods
            )
                errors.push(`Selector changed ${key}`);
            if (
                actual.directBlocked !== expected.directBlocked ||
                (expected.directBlocked && !validExclusion(owner, actual))
            )
                errors.push(`Invalid direct-navigation exclusion ${key}`);
        }
    }
    for (const key of available.keys()) {
        if (!claimed.has(key)) errors.push(`Missing browser owner ${key}`);
    }
    return errors;
}

// A successful journey must also have received the HTML for each of its selectors.
// Never retain the query or body.
export function renderKey(method: string, path: string, status: number) {
    return `${method} ${path} ${status}`;
}

type RenderResponse = Pick<Response, 'frame' | 'url' | 'headers' | 'status'> & {
    request(): Pick<Request, 'isNavigationRequest' | 'headers' | 'serviceWorker' | 'method'>;
};

export function renderedPage(response: RenderResponse, mainFrame: Frame, origin: string) {
    const request = response.request();
    if (!request.isNavigationRequest() && request.headers()['hx-boosted'] !== 'true') return;
    if (request.serviceWorker() || response.frame() !== mainFrame) return;
    const url = new URL(response.url());
    if (url.origin !== origin || !/^text\/html\s*(?:;|$)/i.test(response.headers()['content-type'] ?? '')) return;
    return renderKey(request.method(), url.pathname, response.status());
}

export function missingRenders(scenario: string, owners: readonly PageOwner[], observed: ReadonlySet<string>) {
    return owners.filter((owner) => {
        if (owner.scenario !== scenario || owner.exclusion) return false;
        if ((owner.host ?? 'Sample') !== 'Sample' || !(owner.environments ?? environments).includes('Development'))
            return true;
        const selector = expectedSelector(owner, 'Development');
        if (owner.renderedByPost)
            return (
                !observed.has(renderKey('GET', '/' + selector.pattern, 404)) ||
                !observed.has(renderKey('POST', owner.renderedByPost.page, owner.status ?? 200))
            );
        return !observed.has(renderKey('GET', '/' + selector.pattern, owner.status ?? 200));
    });
}

// Compare with the whole contract, independently of the selected Playwright suite.
export function compareOutcomes(required: readonly string[], results: readonly Outcome[]): string[] {
    const errors: string[] = [];
    const pending = new Set(required);
    if (!pending.size || pending.size !== required.length) errors.push('Empty or duplicate scenario contract');
    for (const result of results) {
        if (!pending.delete(result.scenario)) errors.push(`Unexpected or duplicate scenario ${result.scenario}`);
        if (!result.completed) errors.push(`Unsuccessful scenario ${result.scenario}`);
    }
    for (const scenario of pending) errors.push(`Missing browser proof ${scenario}`);
    return errors;
}
