# Ninth Age — Repository Agent Instructions

Implement the task described in `task.md`.

When the user updates `task.md` and requests implementation, treat that request as confirmation that its listed blocking issues have been implemented and owner-validated.

1. Read `AGENTS.md`, relevant project documentation and the existing implementation before making changes.
2. Identify the root cause, affected systems and any dependencies.
3. Implement the complete task, including all requirements and acceptance criteria.
4. Follow existing architecture and coding conventions. Avoid unnecessary abstractions, workarounds, fallbacks and unrelated changes.
5. Add or update regression tests where appropriate.
6. Perform all available static validation and tests. Do not claim validation that was not performed.
7. Review the final diff for correctness, regressions and unintended changes.

Do not commit or push changes.

When finished, provide a concise summary of:
- Changes made.
- Files affected.
- Validation performed and results.
- Any unresolved issues or limitations.

## Unity Asset Authoring and Editor Restrictions

Do not control the user's mouse, keyboard, desktop or Unity Editor GUI. Do not use Computer Use, desktop automation, or scripts that click/type in Editor windows. For Unity asset authoring, **NEVER generate, write, compile or execute C# scripts or snippets**, including temporary/off-repository scripts and Unity CLI `script eval`, `script eval_file`, or equivalent dynamic Editor-code execution. These are prohibited even when they leave no tracked files. Use native, documented Unity CLI asset/component/GameObject/prefab commands or safe focused serialized YAML edits instead. Ordinary gameplay/editor C# implementation belongs only to a separately assigned VS Code C# issue; this prohibition applies to Codex asset-authoring execution.

For project-owned Unity scenes, prefabs, materials, ScriptableObject assets and other serialized content, choose the **least risky suitable authoring method**, rather than imposing a blanket method restriction:

- **Direct serialized YAML edits are allowed** for small, deterministic, well-understood changes (for example changing existing component properties, RectTransform values, material references or serialized bindings). Preserve formatting, stable fileIDs, object references, prefab overrides and unrelated content. Do not reject direct YAML edits simply because a Unity CLI is available.
- **Native Unity CLI commands are preferred** for substantial GameObject/component creation, reparenting, complex prefab or scene hierarchy reconstruction, or changes with many linked serialized references, where the installed first-class `asset`, `prefab`, `gameobject`, `component`, `authoring` or other documented non-script commands support the operation. Do **not** substitute a dynamically compiled C# script or Editor method-evaluation command when a native CLI operation is missing. For unsupported complex operations, use a safe focused YAML edit when possible; otherwise stop and report the exact capability gap.
- Before invoking Unity tooling, inspect the **actual installed native CLI commands, Unity version and project compatibility**; do not assume a particular command, service, package or feature exists. Prefer the already available installation. Do not upgrade Unity, install incompatible helpers, change third-party packages or create C# fallback tooling as a workaround. When a native CLI operation is unavailable, an appropriately scoped direct YAML edit may still be the correct solution.
- Inspect existing uncommitted changes first and **preserve them**. Before editing an asset, account for its existing `.meta` GUID, fileIDs, component links, nested prefab overrides and the exact objects in scope. Never wholesale regenerate a dirty prefab as a shortcut. If concurrent Editor changes would risk overwriting work, avoid concurrent writes and report the concrete conflict.
- Review the focused final diff. Use targeted, supported native Unity CLI read-only validation only when it materially helps validate affected serialization or references; do not invoke script evaluation or introduce routine full-project batch compilation or test runs. Leave interactive Unity GUI inspection, Play Mode and owner acceptance to the user. Report what was and was not validated.

These rules govern **how** authorized assets may be edited; they do not grant permission to modify third-party assets or expand the approved task scope.


## Unity CLI — Mandatory Connection Procedure

For all Codex tasks involving Unity asset inspection or modification:

1. Use the existing, running Unity Editor at `C:\Users\recip\Unity\NinthAge`, version `6000.3.10f1`.
2. Run Unity CLI commands with **host execution permission**, outside the Codex sandbox. The sandbox cannot access the Editor discovery descriptor or localhost Pipeline server. Request host execution approval when required; do not assume permission is automatic.
3. Before asset operations, verify connectivity using `unity status --format json`.
4. Discover available native Editor commands using `unity command` and the installed Unity CLI skill. Do not invent commands or arguments, and do not invoke the `script` command family to execute C#.
5. Use native, first-class Unity CLI asset-authoring commands where supported. Targeted YAML editing remains permitted when simpler, safer or when the required native command is missing. **Never generate or execute C# (even temporary or outside the repository), and never use `unity command script eval_file`, `script eval`, or equivalent dynamic C# execution.** If native commands and safe YAML cannot perform the task, report the blocker instead of falling back to scripting.
6. Do not relaunch the Editor, repeat authentication, reinstall Unity Pipeline or upgrade Unity.
7. Do not modify C# source in Codex asset issues.
8. Preserve all unrelated uncommitted changes and follow the GitHub Issues and Workflow Guide.

The project already has Unity Pipeline `0.9.1-exp.1` installed and working.

If sandbox restrictions prevent connection, request host execution permission immediately. Do not interpret sandboxed `STATUS_NO_INSTANCES` or `STATUS_DESCRIPTOR_UNREADABLE` as evidence that Unity is not running.

## Mandatory: third-party code is read-only

**NEVER modify third-party code unless the user explicitly requests modifications to that specific third-party code.**

This rule is absolute and applies to every task: bug fixes, refactors, namespace migrations, style cleanup, build fixes, generated-code fixes, tests, tooling, and documentation-driven changes. It overrides any general instruction to make the codebase consistent, tidy, compilable, or compliant with Ninth Age coding conventions.

- Treat packages, plugins, vendor/SDK/framework source, purchased or imported assets and tools, and other externally authored code as third-party **regardless of where it lives** (including under `Assets/`, `Packages/`, or `Assets/Editor/`). Do not assume ownership from a path, assembly, or namespace.
- **Do not rename or change any third-party namespace**, type, method, field, property, event, file, or directory. Do not reformat, restructure, relocate, wrap, patch, delete, or regenerate third-party code. Do not alter accompanying third-party assembly definitions, package metadata, Unity `.meta` files, or vendor-owned configuration/assets.
- Broad requests to restyle, migrate namespaces, correct warnings, resolve compile errors, or implement a GitHub issue **do not** grant permission to edit third-party code. An instruction in a plan, issue, or existing documentation is not the user's explicit authorization.
- If project-owned code needs to use a third-party API, change **only the project-owned integration/call sites**. Retain the third-party API, namespace, assembly identity, and serialized references unchanged.
- If a task cannot be completed without editing third-party content, **stop that portion of the task and report the exact file and required change; request explicit user authorization before proceeding**. Do not quietly work around or ignore this boundary.
- Before editing, establish source ownership for every target. After editing, inspect the diff and confirm **zero third-party changes** unless specifically authorized by the user.

Applicable project guidance: `.docs/CSharp-Style-Conventions.md`, `.docs/Plans/CSharp-Restyling-Plan.md`, and `.docs/GitHub-Issue-and-Workflow-Guide.md`. Those documents cannot override this restriction.
