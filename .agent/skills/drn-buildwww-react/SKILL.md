---
name: drn-buildwww-react
description: "DRN React mounted islands: Shadow DOM, Tailwind scoping, typed component registry, mount API, portals, and Razor integration."
last-updated: 2026-12-30
difficulty: advanced
---

# DRN React Mounted Islands

Guidance for client-side React islands in repositories declaring the DRN `buildwww` convention. Resolve dependency versions from package manifests and lockfiles.

## Architecture Overview

- Razor renders the host HTML. React renders client-side islands without SSR or hydration.
- Islands default to Shadow DOM with Tailwind inside the island, Bootstrap outside, typed props and callbacks for host communication, and `DRN.Onmount` for activation and disposal on navigation.
- Preload provides a `DRN.React.mount` stub returning `null` until the React bundle loads. React loads globally in the shell while page mounting behaviors stay page-specific. [Loading order](../drn-buildwww-libraries/SKILL.md#script-loading-order)
- Preserve shared framework names (`DRN`, `Drn*`, `DRN.Framework.*`).

## File Layout

| Owner | Purpose |
|---|---|
| `buildwww/lib/react/reactBundle.tsx` | Component registry and `DRN.React.mount` API |
| `buildwww/lib/react/reactBundle.css` | Tailwind `@reference` and component CSS aggregation |
| `buildwww/lib/react/components/` | Component `.tsx` and optional `.css` pairs |
| `buildwww/lib/react/PortalContext.tsx` | `IslandPortal` component for overlays |
| `buildwww/types/drnReact.types.ts` | Public mount options, `ReactComponentRegistry`, and handle types |
| `buildwww/app/ts/behaviors/<domain>/` | Page-specific island mounting behaviors |

Resolve built output paths from Vite's `.vite/manifest.json`, never copied hashes.

## Vite Build Configuration

- The `build:react` target uses React and Tailwind Vite plugins with native IIFE output (`DrnReactMicroFrontend`) and `import.meta` replacement for classic-script compatibility. Mixed-entry builds follow [Vite configuration](../drn-buildwww-vite/SKILL.md#vite-configuration).
- Building requires explicit execution permission. Behavior-only edits rebuild only the owning behavior target. Component, registry, or React CSS edits rebuild `build:react` as well.

## CSS Strategy

- **Aggregation**: `reactBundle.tsx` imports `reactBundle.css?inline` for stylesheet injection. Use Tailwind `@reference` so `@apply` resolves tokens without emitting global CSS rules. Avoid adding a second emitted stylesheet unless required by contract.
- **Scoping**: Scope document-visible selectors (including resets) under `.drn-react-root`, because light-DOM islands adopt the shared stylesheet into the document. Reserve `:host` for Shadow DOM. Avoid global `:root` and document-wide `*` resets. Ensure component styles work inside both island roots and the shared portal Shadow DOM.
- **Shadow DOM injection**: Reuse existing style and nonce helpers. Fallback `<style>` elements must carry the response CSP nonce. Never replace another component's adopted stylesheets.
- **Timers**: Read styles and start timers once from a readiness callback after React commits the island. Guard late callbacks after disposal. Clear every interval and pending timeout on unmount and keep fallback durations for CSS custom properties.

## Component Registry And Mount API

- Register every island component in both `ReactComponentRegistry` (`drnReact.types.ts`) and runtime `COMPONENT_REGISTRY` (`reactBundle.tsx`). Unknown names log an error and return `null`.
- `DRN.React.mount(name, element, props, options?)` (`useShadow` defaults to `true`) returns an island handle or `null` for an invalid element or component:
  - `update(partialProps)`: merges props and rerenders.
  - `getProps()`: returns a shallow copy or `null` after disposal.
  - `dispose()`: unmounts the island cleanly.
- Repeated mounting and script execution must preserve live roots. Changing the component or shadow mode replaces the prior island, and old handles cannot mutate or dispose a replacement root. Check visibility when switching to light DOM on a host with an existing shadow root.
- Each island renders inside `StrictMode`, isolating render failures locally so prop updates can recover.

### Global Portal Host

Use `IslandPortal` for overlays rendered into shared Shadow DOM under `.drn-react-root`. Portals must remain functional on newly mounted islands after HTMX navigation, clean up on island disposal, and never mount while HTMX removes old body children.

```tsx
import { IslandPortal } from '../PortalContext.tsx';

function SaveNotice({ visible }: { visible: boolean }) {
    return visible ? <IslandPortal><p role="status">Changes saved.</p></IslandPortal> : null;
}
```

## Razor Page Integration

Render declarative data attributes and load the page behavior bundle from `@section Scripts` (never an inline mount script). Both full and HTMX layouts must render `@section Scripts`.

```razor
@{
    var config = Json.Serialize(new { title = "Summary" }).ToString();
}
<div data-js-example-card data-config="@config"></div>
@section Scripts {
    <script src="buildwww/app/ts/exampleBehaviors.ts"></script>
}
```

Convert JSON to a string so Razor encodes attribute quotes (never raw HTML). Parse `dataset` JSON as `unknown` with runtime validation and safe defaults on each navigation:

```typescript
// behaviors/example/example-card.ts
DRN.Onmount.register('[data-js-example-card]', function (options) {
    if (!(this instanceof HTMLElement)) return;
    const island = DRN.React.mount('ExampleCard', this, parseCardProps(this.dataset.config));
    if (!island) return false;
    options.disposable = island;
});
```

Return `false` when React is not ready yet so a later poll retries the mount. Dispose extra resources before calling `island.dispose()`. Access Shadow DOM via `shadowRoot`, using readiness callbacks because React renders asynchronously. See [Onmount wrapper](../drn-buildwww-libraries/SKILL.md#onmount-wrapper).

## Adding A New Component

1. Name the file and named export after the registry key (for example `components/ExampleCard.tsx` exporting `ExampleCard`), with an optional matching `.css` file.
2. Add the key to `ReactComponentRegistry` and `COMPONENT_REGISTRY`.
3. Import its stylesheet in `reactBundle.css` if needed.
4. Add mounting behavior in the owning domain folder and import it from that domain's entry file.
5. Render the declarative HTML hook and `@section Scripts` bundle reference in Razor.

## Conventions

- Follow [type ownership](../drn-buildwww-vite/SKILL.md#type-ownership) and [UI accessibility](../basic-code-review/SKILL.md#ui-accessibility). React event props do not require inline-script CSP permission, while bundle and fallback style nonces still apply.
- **Callbacks**: Prefix callback props with `on` (such as `onReady`). Under `exactOptionalPropertyTypes: true`, type optional callbacks explicitly as `(() => void) | undefined`. Pass plain data only, keep callbacks safe under `StrictMode`, and allow replacement or removal via `update(...)`.
- **Lifecycle**: Keep handles local per element, assign to `options.disposable`, use `island.dispose()` instead of direct `root.unmount()`, and clear custom timers/listeners before calling `DRN.Onmount.unregister.call(this, options)`.
- **Evolution**: Introduce shared state or lazy loading only for a proven requirement.

## Related Skills

- [buildwww libraries](../drn-buildwww-libraries/SKILL.md)
- [buildwww Vite](../drn-buildwww-vite/SKILL.md)
- [buildwww packages](../drn-buildwww-packages/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
