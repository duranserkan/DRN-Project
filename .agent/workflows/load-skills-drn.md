---
description: Load DRN framework and DRN buildwww specific skills
---

For project layout changes, identify the organization alias, DDD layer and optional module before choosing target projects. Recognize the whole name segments `Application`, `Domain`, `Contract`, `Utils`, `Hosted`, `Infra` and `SharedKernel` case-insensitively. Retain all alias segments before the layer and check the exact root namespace of participating projects. Skip this naming check for projects without a recognized layer. Consult the DRN framework overview for exclusions and layer guidance.

For exception changes, follow [DRN exception selection](../skills/drn-sharedkernel/SKILL.md#choosing-an-exception). Trace where the request scope starts before using `ScopeContext.Problem`. Check both scoped and standalone callers, including startup. Verify the exception type, diagnostics and [HTTP response](../skills/drn-hosting/SKILL.md#error-responses) independently.

Read the skills:
   - Read file: `.agent/skills/overview-drn-framework/SKILL.md`
   - Read file: `.agent/skills/drn-roslyn/SKILL.md`
   - Read file: `.agent/skills/drn-sharedkernel/SKILL.md`
   - Read file: `.agent/skills/drn-entityframework/SKILL.md`
   - Read file: `.agent/skills/drn-domain-design/SKILL.md`
   - Read file: `.agent/skills/drn-utils/SKILL.md`
   - Read file: `.agent/skills/drn-hosting/SKILL.md`
   - Read file: `.agent/skills/drn-testing/SKILL.md`
   - Read file: `.agent/skills/drn-buildwww-libraries/SKILL.md`
   - Read file: `.agent/skills/drn-buildwww-packages/SKILL.md`
   - Read file: `.agent/skills/drn-buildwww-vite/SKILL.md`
   - Read file: `.agent/skills/drn-buildwww-react/SKILL.md`
