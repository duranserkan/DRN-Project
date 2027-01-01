---
name: test-integration
description: Use when writing or reviewing integration tests for API pipelines, endpoints, auth, outbound HTTP, databases, repositories, migrations, or concurrency.
last-updated: 2027-01-01
difficulty: intermediate
---

# Integration Testing

> Portable integration-testing guidance for API pipelines and database components. Load repository-profile and framework testing skills first when present.

## Choose The Narrowest Honest Integration

| Need | Integration boundary |
|---|---|
| Controllers, endpoints, auth, middleware, serialization, route bindings | API test via the repository's web test host |
| Repositories, ORM mapping, SQL, interceptors, transactions, concurrency | Database-backed component test without full web stack |
| Outbound HTTP behavior | Transport-boundary HTTP test double with real app pipeline |
| Message bus, queue, cache, object storage | Real container or approved local emulator |

- Use parameterized tests when setup and assertions match across rows. Do not merge structurally different behaviors solely to reduce test count.
- Request containers or full hosts only when needed.
- Run integration tests only after unit tests pass and with explicit execution permission.

## API Integration Testing

### Test Client And Pipeline

- Exercise the real request pipeline through the local test-host abstraction (such as `WebApplicationFactory<TProgram>` in ASP.NET Core).
- Assert exact status codes, response shapes, and relevant headers. A 2xx status alone does not prove the contract.
- Prefer the repository's authenticated-client helper over hand-crafting cookies, claims, or tokens in each test.

### Server-rendered pages

Use the application's real request pipeline. Keep cookies, disable automatic redirects and submit the rendered form's antiforgery token. Verify the selected form, handler, hidden fields, validation messages, response headers and persisted effects here. Scope assertions to the relevant element so shared navigation cannot satisfy them. Keep credentials, raw responses and token URLs out of failures.

Check route and access metadata separately from successful renders. Exercise handler-only results through their producers. Keep browser-specific effects and critical journeys in the [frontend suite](../../workflows/load-skills-frontend.md#keep-browser-checks-in-sync).

### Outbound HTTP Dependencies

- Mock downstream services at the transport boundary while keeping the application pipeline real.
- Assert the application's documented failure response rather than assuming every downstream error maps to HTTP 502.

### Route Validation

- Validate route metadata without a full host only when metadata itself is under test. Otherwise send real requests so middleware, filters, serialization, and auth run.
- API discovery can mix controller and minimal endpoints. Type-check action descriptors before reading controller-specific metadata.

## Isolation

- Follow the profile's testing guidance. Prefer an existing shared container for default or compatible custom settings. Group tests by configuration when settings differ. Keep the number of groups bounded.
- Scope data, queries and cleanup to each case. For database-wide changes, prefer a private database on a shared server. Use a dedicated container when server state, lifecycle or incompatible settings require it.
- Check parallel callers and repeated runs. Verify the target before destructive setup. Never reset state another test may use.
- Use test-specific configuration for connection strings, secrets, external URLs, and feature flags.
- Prevent tests from launching local development dependencies that collide with test containers.
- Isolate or reset queues, caches and files deterministically. Wait on observable conditions instead of fixed sleeps.

## Database Component Testing

- Start or bind the database through the repository's approved test fixture and apply migrations or schema setup explicitly when the full host is not used.
- Register only the infrastructure and application services required by the component under test.
- Create an entity through its public contract, persist it, and read it back through a separate context or scope. Reading the same tracked instance does not prove persistence.
- Test optimistic concurrency using separate scopes, contexts, sessions, or connections. Assert the exact conflict contract exposed by the repository, not merely an ORM exception type unless that exception is the public contract.
- Clean up test-owned data deterministically using the [isolation rules](#isolation).

## Composed Decisions

Apply [MC/DC fixture rules](../test-unit/SKILL.md#composed-decisions) to composed authorization, tenant isolation, soft-delete, query-predicate, validation, middleware, and feature-gate decisions. Validate fixture truth tables before invoking the boundary, assert exact status or result membership, and add interaction cases only when independent condition pairs cannot cover distinct pipeline or SQL-translation behavior.

## Related Skills

- [test-unit](../test-unit/SKILL.md)
- [test-performance](../test-performance/SKILL.md)
- [basic-code-review](../basic-code-review/SKILL.md)
