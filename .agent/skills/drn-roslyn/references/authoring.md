# Authoring analyzers and generators

## Diagnostic contracts

Allocate the next three-digit ID in the owning prefix. Leave retired IDs reserved. Record new IDs in the owning project's `AnalyzerReleases.Unshipped.md`, diagnostic contract tests, and `CONVENTION-DIAGNOSTICS.md`. Keep IDs, severities, and code-fix behavior consistent across all three.

## Caching and invalidation

Resolve well-known symbols once per compilation. Keep symbol and semantic-model caches within the compilation or generation pass. Use symbol equality and preserve constructed type arguments when they affect the answer. Publish only completed, uncancelled results. Keep diagnostics and traversal-specific state outside shared caches.

Project incremental generator inputs into small value-equatable models. Keep source locations tied to the current compilation. Include references, configuration, and additional files in invalidation when they affect output.

## Regression fixtures

Pair positive examples with lookalike APIs, metadata-only references, and cancellation cases. Verify diagnostic IDs, locations, code fixes, and generated output. For an incremental generator, check an unrelated edit, a relevant edit, and a successful run after cancellation.

Reuse immutable references for fixed inputs. Use fresh compilations or drivers when testing isolation. Preserve emitted references in tests that depend on assembly identity or metadata. Keep fixture setup separate from cold and warm execution when measuring performance.
