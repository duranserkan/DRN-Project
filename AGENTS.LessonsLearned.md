# Lessons Learned

Record only durable, generalizable lessons. Do not keep one-time findings, incident history, or case details that cannot change future decisions across cases. If a case produces a durable rule, move the rule into the owning source (`AGENTS.md`, `.agent/rules/DiSCOS.md`, a skill, workflow, package doc, or source comment) and remove the case-specific lesson during cleanup.

When a lesson is still needed, remove the empty-state placeholder and append `## N. Descriptive Title` with `### Case`, `### General Rule`, `### Decision Boundary`, and `### Source To Update` subsections. Keep the case specific enough to recognize the failure mode, but make the rule portable enough to apply beyond that case.

## 1. Recommend convention before configuration

### Case

A convention diagnostic recommended an alias mapping before explaining how to align the existing name or placement. This made an exception look like the normal fix and encouraged unnecessary configuration.

### General Rule

Recommend conventional fixes first. When a name and its namespace or folder disagree, show both valid alignments without assuming which represents the intended domain. Present explicit overrides last, only for intentional exceptions with a concrete reason.

### Decision Boundary

Preserve runtime behavior and persisted identities when choosing an alignment. A third-party contract or deliberate compatibility requirement may justify a narrow exception. Do not weaken the general rule or add an override merely to silence a diagnostic.

### Source To Update

Convention diagnostic messages and their contract tests own the actionable choices. The entity-framework skill owns the context-specific guidance. Keep both aligned when changing a convention.

## 2. Scope architecture rules before inferring ownership

### Case

A boundary analyzer treated navigation and utility namespaces as business ownership, forcing page models and helpers into unrelated source layouts.

### General Rule

Establish a type's architectural role before deriving ownership from its namespace. Navigation folders are not subdomains. Scope business boundaries to domain code and recognized repository, service, persistence and controller contracts. Test both included roles and nearby excluded types.

### Decision Boundary

Excluding presentation code from subdomain checks must not disable separate API exposure, dependency, authorization or data-classification rules. Nested implementation details retain the enclosing architectural boundary.

### Source To Update

The analyzer's shared scope predicate and convention reference own the scope. Framework skills should reference that contract rather than infer business roles from arbitrary folder names.

## 3. Check linked types before granting friend access

### Case

Granting a test assembly internal access exposed duplicate helper types compiled from linked sources in two referenced assemblies.

### General Rule

Before adding InternalsVisibleTo, inspect linked sources and overlapping type names across the test references. Use an assembly alias when tests must select one copy explicitly.

### Decision Boundary

Keep internal helpers internal. Preserve global reference access for unrelated callers. Do not remove test assertions to resolve type ambiguity.

### Source To Update

Project reference metadata and test imports own assembly disambiguation. Recheck both when changing friend access or linked sources.

## 4. Check failures on both sides of a database save

### Case

A save can update the database and clear tracked changes before a callback reports failure. Returning a failure result can still commit those writes.

### General Rule

Trace failed return values and exceptions through the transaction owner. Verify rollback from a fresh context. Test failures after saving and loss of commit acknowledgement separately.

### Decision Boundary

Retry setup when safe. Repeat a non-idempotent operation only when the previous outcome is known or the operation can detect duplicates.

### Source To Update

The transaction contract owns retry and rollback guarantees. Database tests should cover each failure boundary.

## 5. Delay conversion until the consuming branch

### Case

A redirect helper received the same fields as a tuple and an anonymous object. The URL path discarded the object created for page routing.

### General Rule

Pass one named struct or class and construct only the representation the selected branch consumes.

### Decision Boundary

A value tuple can already be allocation-free. Check whether a struct would be boxed or a class would add an allocation. Preserve field names and binding behavior at framework boundaries.

### Source To Update

The [allocation guidance](.agent/skills/basic-agentic-development/SKILL.md#allocations-and-stable-lookups) owns type selection and cost checks.
