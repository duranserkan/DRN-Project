---
name: frontend-razor
description: "Configure Razor Pages layouts, HTMX shells, page scripts, sidebar/tab navigation collections, and request-safe route/policy accessors."
last-updated: 2027-01-01
difficulty: intermediate
---

# Razor Pages Frontend Conventions

Portable guidance for ASP.NET Core Razor Pages layouts, HTMX partial shells, navigation collections, and centralized route/policy accessors. Read the repository profile first and confirm the application's actual layout, collection, and accessor types before adapting examples (type names below are illustrative application-owned patterns, not built-in ASP.NET Core APIs).

Never use an HTML Helper when an equivalent Razor Tag Helper is available.

In Bootstrap 5 forms, default to `.form-floating` for supported fields. Put the control before its label and include a placeholder on text inputs and textareas. Keep standard labels for checkboxes, radio buttons and file inputs.

Follow [UI accessibility rules](../basic-code-review/SKILL.md#ui-accessibility) for all controls.

Apply the [frontend synchronization check](../../workflows/load-skills-frontend.md#keep-browser-checks-in-sync). Use [server integration tests](../test-integration/SKILL.md#server-rendered-pages) for `@page`, PageModel permissions, handlers, ModelState and rendered Tag Helpers. Use the profile's ASP.NET Core test client. Exercise partials in a consuming view. Raw Razor text and hand-built HTML cannot verify their output. In the browser, correct the field and check that its error clears and the accessible hint survives.

## Shared UI Patterns

- Start with the nearest layout, partial and rendered example. Keep one owner for repeated markup and styles. Share a partial when semantics and behavior match. Keep page-specific wording and actions near their handlers.
- Provide one main landmark and primary heading. Keep the skip target unique and focusable. Preserve standalone layouts and their script restrictions. Check full loads and partial navigation for duplicate IDs, stale titles and lost focus.
- Preserve field prefixes, generated IDs, autocomplete, validation summaries and error associations when extracting controls. Check server errors and client correction. Keep submitted values and secrets within the existing disclosure boundaries.
- Use the same terms for the same destination. Check active, disabled, collapsed and expanded states. Keep the text alternative available at every breakpoint. Put changing counts in descriptions when the action name stays fixed.
- Keep behavior hooks independent of style classes. Resolve request state once per render where safe. Keep business rules out of templates and test them at their owner.

## Layout Hierarchy And HTMX Shells

Let links and forms inherit `hx-boost` from the layout. Override it only when the specific request needs different behavior. For example, check how the application handles successful verification. If it signs the user out and requires a full page load, set `hx-boost="false"` on the verification form.

Typical `Pages/Shared/` layout structure:

- `_LayoutBase.cshtml`: Full HTML shell (`head`, global styles, runtime scripts, `PathBase` meta).
- `_LayoutBaseHtmx.cshtml`: Minimal shell for partial HTMX swaps. Treat HTMX request headers strictly as a rendering preference, never as authorization.
- `_Layout.cshtml`: Shared chrome (navigation, responsive wrappers, auth visibility, `TempData`/problem regions) rendering page content via `@RenderBody()` inside `<main>`.
- Shared partials (such as `_Sidebar.cshtml`, `_SubNavigation.cshtml`, `_Footer.cshtml`) and application-owned `Models/` (`MainContentLayoutOptions`, navigation collections, `ViewDataKeys`).

### Layout Options

An application-owned `MainContentLayoutOptions` model typically configures title, centering, card style, grid column sizing, text alignment, and sub-navigation tabs. Confirm defaults and helper properties (such as `HasTitle`, `UsesCard`, `ShouldExpandCard`, `CssColumnSize()`, `CssTextAlignment()`) in the target project.

```csharp
ViewData[Get.ViewDataKeys.MainContentLayoutOptions] = new MainContentLayoutOptions
{
    Title = "Sign In",
    Type = MainContentType.Card,
    CenterHorizontally = true,
    ColumnSize = BootstrapColumnSize.Six,
    GridTier = BootstrapGridTier.Md
};
```

Reuse local option factories (such as `Get.LayoutOptions.Centered("Sign In")`) when defined, verifying their defaults first.

## Page-Specific Scripts

- Load shared runtime and layout behaviors in the global shell. Reference page- or area-specific behavior bundles only from the owning page's `@section Scripts`.
- Forward `@section Scripts` through every intermediate layout, and render it in both full-page and HTMX base layouts. Scripts required after partial swaps belong in the swapped body, not only in `<head>`.
- Preserve CSP nonces, SRI integrity, `PathBase`, and asset manifest resolution. Never bypass them with a custom script loader.
- Keep component logic in external modules and pass server data via encoded `data-*` attributes. Convert serialized JSON to a string before attribute rendering so Razor encodes quotes. Keep only explicit nonce-test fixtures or early bootstrap config inline.
- When extracting scripts from `.cshtml`, keep `@using` imports still required by markup or `_ViewImports.cshtml`.
- Registrations must tolerate repeated execution and late load after HTMX swap events. Scope state and cleanup to each mounted element.

## Navigation Collections

Drive sidebar menus, action panels, and tabs via DI-registered or `ViewData`-supplied collections:

- Use `ForPage(pageName, title, ...)` for Razor Page identifiers (rendered via `asp-page`, active state by page identity) and `ForUrl(href, title, ...)` for URLs (retaining external URLs/fragments and resolving `~/` with `PathBase`). Keep accessors independent of deployment prefixes. Empty page names are invalid.
- **Main sidebar** (`SidebarNavigationCollection`): supports `ordered: true` (preserve input order) or `ordered: false` (sort by `Order`).
- **Action panels** (`SidebarActionCollection`): renders from `Items`. An item can supply `TriggerPartialViewName` for a custom trigger and `RenderCanvas = false` when the layout owns its panel. Keep browser-owned badge counts and visibility in JavaScript rather than server-only `BadgeContentGenerator`.
- **Bottom settings** (`SidebarSettingsCollection`): fixed footer actions (profile, settings, logout).
- **Sub-navigation tabs** (`SubNavigationCollection` on `MainContentLayoutOptions.SubNavigation`): preserves item order and supports centered tabs (`justifyContentCenter: true`). Reuse shared tab collections via local accessors (such as `Get.SubNavigation`) and keep page-specific overrides on the PageModel.
- Preserve slim-mode spacing and active-state indicators. Tooltips supplement accessible names.

```csharp
var navigation = new SidebarNavigationCollection([
    SidebarNavigationItem.ForPage(Get.Page.Root.Home, "Home", "bi-house-door"),
    SidebarNavigationItem.ForUrl("~/Reports", "Reports", "bi-graph-up", order: 10)
], ordered: false);
```

## Centralized Accessors And Presentation Decisions

Group repeated identifiers (page paths, endpoint names, authorization policy names, `ViewData`/`TempData` keys) in local accessors without ever retaining request-specific URLs or authorization results statically. Centralized strings are not compiler-checked routes.

```razor
@using Microsoft.AspNetCore.Authorization
@inject IAuthorizationService Authorization
@{
    ViewData[Get.ViewDataKeys.Title] = "Orders";
    var canDelete = (await Authorization.AuthorizeAsync(
        User, resource: null, policyName: Get.Policy.DeleteOrders)).Succeeded;
}
<a asp-page="@Get.Page.User.Login">Sign In</a>
<a asp-route="@Get.Endpoint.OrderDetails" asp-route-id="42">Order 42</a>
@if (canDelete)
{
    <button type="button" data-action="delete-order">Delete</button>
}
```

- Resolve URLs through Tag Helpers, MVC URL generation, request-aware `LinkGenerator`, a profile-declared endpoint helper, or explicit `~/` paths.
- In `@page` files, use `Request` or `HttpContext`. Layouts and partial views expose `Context.Request`.
- Match UI visibility checks to endpoint authorization (including resource-based policies). UI visibility never replaces server-side authorization.
- Place named presentation decisions on the view model or a request-scoped service (properties for cheap state checks, methods for arguments or generated content):

```csharp
public record OrderActions(bool Authorized, bool Locked)
{
    public bool CanDelete => Authorized && !Locked;
}
```

## Related Skills

- [UI accessibility and code review](../basic-code-review/SKILL.md#ui-accessibility)
