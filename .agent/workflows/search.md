---
description: Gather structured codebase, knowledge, skill, and web context before /clarify enrichment
---

> **Standalone or embedded**
> See also: [Operating Model](./_shared/workflow-operating-model.md)

## 1. Mandate

Run shared Startup once. Use the shared research budget. Reuse current evidence and search only gaps.

## 2. Intent

Before searching, state one sentence:
> *"I am looking for [topic] to inform [decision/question]."*

## 3. Sources

Search in order. Stop when context is sufficient.

1. **Profile and skills**: read `.agent/repository-profile.md` when present. Read `.agent/skills/overview-skill-index/SKILL.md` only to map tasks to skills.
2. **Codebase**: find paths, search identifiers/literals/regex, inspect outlines before large files, and stop reading when the answer is clear.
3. **Knowledge items**: list resources, then read only relevant ones.
4. **External references**: use only when internal sources are insufficient or the user asks for external/current facts. Default max 2 web queries. Escalate beyond 2 only when security/currentness depends on it, sources conflict, a primary source is not found, or the user requested external/current facts. Prefer primary sources. Record URL, retrieval date, and any budget-extension reason.

## 4. Output

Return structured context only. Never edit artifacts. Tag bullets with `(by: /search)`.

```markdown
### Relevant Skills
- Relevant: [skill names + why]
- Loaded: [skill names actually read]

### Codebase Findings
- (by: /search) [file:line or pattern] - [key insight, 1 line]

### Knowledge Items
- (by: /search) [KI title] - [key insight, 1 line]

### External References
- (by: /search) [URL, retrieved YYYY-MM-DD] - [key insight, 1 line]

### Initial Observations
- (by: /search) [observation or assumption candidate]

### Not Searched
- [source type] - [reason: budget / not relevant]
```

Compression:
- Max 5 bullets per source section.
- Use one line per bullet. Give the key insight only.
- Include file:line citations for local files when available.
- If empty, write `[source] - no relevant findings`.

## 5. Handoff

- Return to the caller. In `/clarify` append once to `## Enrichment Context` and resume §4.
- Standalone: present search context and stop.
