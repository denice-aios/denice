# Enforcement protection activation plan

The checked-in CODEOWNERS routes frontend, enforcement, CI, exclusion and native packaging review to @tistocks. The existing CI `gate` now requires the frontend job to succeed; skipped, cancelled and failed frontend jobs all fail that gate. These changes have not been committed, pushed or run on GitHub as part of setup.

Server-side protection is pending. The shared brief records an administrator identity and repository-admin bypass in existing rulesets, without required code-owner review. CODEOWNERS and local tests do not establish independent approval while an agent can approve or bypass their alteration.

Activation proposal for human review:

1. Give coding agents a separate non-administrator identity without ruleset-edit or bypass rights. Keep the human owner identity separate.
2. On each policy branch that accepts this workspace, require pull requests, code-owner review, dismissal of stale approvals, approval of the latest reviewable push by someone other than its author, and the existing CI `gate` check. Include merge queues in the same required check policy.
3. Remove administrator bypass for routine agent changes. If a human emergency bypass is retained, restrict it to an explicitly named human group and audit its use.
4. Protect this CODEOWNERS file, CI, the entire frontend policy/configuration/test surface and native build entry points under the same rules.
5. With the agent identity, attempt a PR changing an enforcement rule, a source exclusion, a test skip and the frontend CI job. Each must await independent owner approval; a failed or skipped frontend job must prevent merge. Verify ordinary frontend edits still run both app checks.

Do not activate or alter remote settings until the identity and activation plan are approved. Semantic ownership remains a review responsibility: lint does not decide whether two differently written shared components represent the same concept.
