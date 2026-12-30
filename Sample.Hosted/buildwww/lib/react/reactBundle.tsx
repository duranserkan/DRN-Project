import bundleStyles from './reactBundle.css?inline';

import React from 'react';
import { createRoot, type Root } from 'react-dom/client';
import type { ReactComponentRegistry, RootData, ReactMountOptions } from '@/types/drnReact.types';
import { HelloReact } from './components/HelloReact.tsx';
import { IslandErrorBoundary } from './IslandErrorBoundary.tsx';
import { getGlobalPortalContainer } from './portalHost.ts';
import { PortalContext } from './PortalContext.tsx';
import { getInlineStyleNonce } from './nonceHelper.ts';
import { initSharedStyleSheet, resolveMountContainer } from './styleManager.ts';

const rootMap = new WeakMap<HTMLElement, RootData>();

const COMPONENT_REGISTRY: ReactComponentRegistry = {
    HelloReact,
};

// --- Namespace Verification & Initialization ---
if (!window.DRN?.React) {
    throw new Error("[DRN] Critical Error: 'appPreload.ts' has not been loaded. DRN.React is missing.");
}

let drnSharedSheet: CSSStyleSheet | null | undefined;

// --- Mount API ---
function mount<K extends keyof ReactComponentRegistry>(
    name: K,
    domElement: HTMLElement | null,
    initialProps: React.ComponentProps<ReactComponentRegistry[K]>,
    options: ReactMountOptions = {},
) {
    // Safety Checks
    if (!domElement || !(domElement instanceof HTMLElement)) {
        console.warn(`DRN.React: Invalid host for component '${name}'`);
        return null;
    }

    if (!Object.hasOwn(COMPONENT_REGISTRY, name)) {
        console.error(
            `[DRN] Component '${name}' not registered. Available: ${Object.keys(COMPONENT_REGISTRY).join(', ')}`,
        );
        return null;
    }
    const Component = COMPONENT_REGISTRY[name];

    type Props = React.ComponentProps<ReactComponentRegistry[K]>;
    const { useShadow = true } = options;

    let record = rootMap.get(domElement) as RootData<Props> | undefined;

    // Clean up existing roots if re-mounting a different component or changing shadow mode
    if (record && (record.name !== name || record.isShadow !== useShadow)) {
        record.root.unmount();
        rootMap.delete(domElement);
        record = undefined;
    }

    if (drnSharedSheet === undefined) drnSharedSheet = initSharedStyleSheet(bundleStyles);

    let root: Root;
    if (record) {
        root = record.root;
        record.currentProps = initialProps;
    } else {
        const mountNode = resolveMountContainer(domElement, useShadow, bundleStyles);
        domElement.replaceChildren();
        root = createRoot(mountNode);
        record = { root, name, isShadow: useShadow, currentProps: initialProps };
        rootMap.set(domElement, record);
    }

    const portalContainer =
        typeof document !== 'undefined'
            ? getGlobalPortalContainer(drnSharedSheet, bundleStyles, getInlineStyleNonce())
            : null;

    // React.createElement avoids TS2769 from JSX spreading generic indexed-access component types
    const renderApp = (props: Props) => (
        <React.StrictMode>
            <IslandErrorBoundary resetKey={props}>
                <PortalContext.Provider value={portalContainer}>
                    {React.createElement(Component as React.ElementType, props)}
                </PortalContext.Provider>
            </IslandErrorBoundary>
        </React.StrictMode>
    );

    root.render(renderApp(record.currentProps));

    const capturedRecord = record;

    return {
        update: (newProps: Partial<Props>) => {
            if (rootMap.get(domElement) !== capturedRecord) return;
            capturedRecord.currentProps = { ...capturedRecord.currentProps, ...newProps };
            capturedRecord.root.render(renderApp(capturedRecord.currentProps));
        },
        getProps: () => {
            if (rootMap.get(domElement) !== capturedRecord) return null;
            return { ...capturedRecord.currentProps };
        },
        dispose: () => {
            if (rootMap.get(domElement) !== capturedRecord) return;
            capturedRecord.root.unmount();
            rootMap.delete(domElement);
        },
    };
}

// A second classic-script evaluation must keep the first installation's root map and handles.
const installed = Symbol.for('DRN.React.installed');
if (!Object.hasOwn(window.DRN.React, installed)) {
    window.DRN.React.mount = mount;
    Object.defineProperty(window.DRN.React, installed, { value: true });
    window.DRN.Onmount?.schedulePoll?.();
}
