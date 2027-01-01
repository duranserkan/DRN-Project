import { test, vi } from 'vitest';
import assert from 'node:assert/strict';
import { installBrowserGlobals } from '../browserGlobals.ts';

test('React islands skip mounting without a host, render props, and reset errors when the key changes', async () => {
    vi.resetModules();
    const { createElement } = await import('react');
    const { renderToStaticMarkup } = await import('react-dom/server');
    installBrowserGlobals({ window: { DRN: { React: {} } } });
    await import('../../../lib/react/reactBundle.tsx');
    assert.equal(window.DRN.React.mount('HelloReact', null, { title: 'Sample' }), null);

    const { HelloReact } = await import('../../../lib/react/components/HelloReact.tsx');
    const html = renderToStaticMarkup(createElement(HelloReact, { title: 'Sample island', versions: { react: 'X' } }));
    assert.match(html, /Sample island/);
    assert.match(html, /React X/);

    const { IslandPortal } = await import('../../../lib/react/PortalContext.tsx');
    assert.equal(renderToStaticMarkup(createElement(IslandPortal, null, 'Hidden without a portal')), '');

    const { IslandErrorBoundary } = await import('../../../lib/react/IslandErrorBoundary.tsx');
    const boundary = new IslandErrorBoundary({ children: 'Ready', resetKey: 'first' });
    assert.equal(boundary.render(), 'Ready');
    boundary.state = { ...boundary.state, ...IslandErrorBoundary.getDerivedStateFromError() };
    assert.match(renderToStaticMarkup(boundary.render()), /Failed to load component/);
    assert.deepEqual(
        IslandErrorBoundary.getDerivedStateFromProps({ children: 'Ready', resetKey: 'next' }, boundary.state),
        {
            hasError: false,
            prevResetKey: 'next',
        },
    );
});
