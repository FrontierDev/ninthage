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

**Production validation must be minimal and owned.** Do not add defensive checks merely because a value could theoretically be invalid. Establish stable invariants once at their authoritative owner, preferably during configuration, definition loading, initialization, registration or admission where appropriate. Downstream trusted internal operations must rely on those guarantees, particularly repeated ticks, per-actor work, recurring checkpoints and projection/mapping helpers. Before proposing any additional check, identify the concrete failure that can still occur at that call site, why an existing owner does not already prevent it, and why the check must run there. If there is no distinct failure, omit the check; do not move it to another helper or replace it with an assertion. Revalidate only genuinely new untrusted input or state that can change between proof and use (including authorization, lease/revision, async completion and mutable lifecycle facts). Apply the owner's specified normalization policy rather than rejecting recoverable values; for example, clamp finite negative resource current values to zero at their owning mutation/restore boundary, while rejecting nonfinite values at the appropriate input boundary. Do not remove existing security, transactional integrity or necessary dynamic checks by implication. This is a rule for new/revised work, not permission for unrelated cleanup.

Do not commit or push changes.

When finished, provide a concise summary of:
- Changes made.
- Files affected.
- Validation performed and results.
- Any unresolved issues or limitations.

## Mandatory separation: C# source, shader source and Unity assets

Each implementation assignment must modify **only one** of these categories, even when both use **VS Code** as the execution environment:

- **C# implementation issue:** `**Execution environment:** VS Code`; modify only approved `.cs` files and the necessary companion `.cs.meta` of new/moved/renamed scripts. **Do not modify Unity content assets.**
- **Shader-source issue:** `**Execution environment:** VS Code`; directly create or edit explicitly approved project-owned `.shader` (ShaderLab), `.compute`, `.hlsl` and `.cginc` textual source files and their necessary importer `.meta` files. Shader source is not serialized Unity YAML. **Do not modify C# source, `.cs.meta`, or unrelated serialized Unity content assets.**
- **Unity-asset authoring issue:** `**Execution environment:** VS Code`; **directly edit project-owned serialized Unity YAML text** (`.prefab`, `.unity`, `.asset`, `.mat`, serialized material and other YAML assets and necessary asset `.meta`) using the VS Code text-editing workflow. **Do not add/edit/remove C# source or `.cs.meta`** in this assignment. Binary and other non-YAML content, excluding the explicitly permitted shader-source category above, may only be imported or referenced where independently approved; do not pretend binary files can be safely authored as YAML.

Features requiring multiple categories must have **separate, dependent GitHub issues with separate owner validation**, ordered by their actual contracts. Normally validate the C# contract before dependent asset YAML; a self-contained shader source contract may precede its C# consumer. Sharing an editor does not permit combining the changes.

## Shader source authoring — VS Code direct text only

Edit only the project-owned shader source paths explicitly approved in the issue, using normal VS Code text editing; preserve existing importer GUIDs and author necessary new importer `.meta` files directly as YAML. Inspect the working-tree diff and relevant existing shader/include/importer contracts first. Do not mix shader source with C# or serialized content changes. The owner performs Unity import, shader compilation, GPU/visual validation and final acceptance. The prohibitions on Unity CLI/Editor API asset writes, dynamic C# and other script-based asset authoring or validation, GUI automation, unapproved binary assets and third-party changes remain in force.

## Serialized Unity asset authoring — VS Code direct YAML only

**Author serialized Unity content assets by editing their YAML directly in VS Code, as used for World Selection issues #500 and #506.** This is the required approach for small property changes **and** substantial prefab/scene hierarchy construction, when the serialized structure can be changed safely. This YAML rule does not apply to the separately scoped shader-source category above. Do not write/compile/execute a C# program, Unity Editor script, dynamic snippet, temporary/off-repository `.cs` file, or other script to create or validate Unity assets. In particular, **NEVER call** `unity command script eval_file`, `unity command script eval`, or equivalent dynamic Editor-code evaluation. This ban applies even if the script produces no tracked files and is intended to be deleted immediately.

**Do not use Unity CLI commands or Unity Editor APIs to write, build, regenerate, import, or modify Unity assets** as a substitute for direct YAML editing. No GUI/desktop/mouse/keyboard automation. Do not start a second Editor, install/upgrade Unity or Pipeline, change third-party packages, or generate fallback Editor tooling.

Before making a YAML edit:

1. Read the **actual current target asset and its references** from the working tree; inspect pre-existing dirty changes before editing.
2. Restrict changes to approved assets and hierarchy members. Preserve existing fileIDs, object/component identities, `.meta` GUIDs, prefab overrides, nested links, referenced script GUIDs, skins and unrelated work.
3. For each new GameObject/component, author complete, valid Unity YAML records with unique fileIDs, correct `m_GameObject`, `m_Component`, `m_Father` and `m_Children` references, and correct serialized bindings. For new assets, create their required `.meta` with a unique GUID and retain external references.
4. Review the focused YAML diff and inspect linked references. Use proportionate **read-only, non-script** static checks only where they materially establish integrity. Do not routinely run full-project compilation, Unity batch mode or broad test suites.
5. The **owner** performs Unity import, visual Editor inspection, Play Mode and final acceptance. Never switch to a CLI asset-writing or C# scripting workaround.

## Unity CLI — optional read-only inspection, never authoring

Unity CLI access is **not required before starting YAML edits**. If an issue explicitly calls for targeted read-only inspection and the installed CLI supports it, use the existing Unity 6000.3.10f1 Editor at `C:\Users\recip\Unity\NinthAge` with appropriate host permission; discover actual documented read-only commands rather than guessing syntax. The Codex sandbox may not access the Editor discovery descriptor or localhost Pipeline service; do not treat sandbox-only connection failure as proof the Editor is stopped.

**Never use Unity CLI / Pipeline for asset writes or arbitrary code execution.** No obligatory `unity status`/command-discovery roundtrip for routine prefab editing, no Editor relaunch, authentication, package installation or change to the running Unity version. If optional inspection is unavailable, perform safe static reference checks and leave Unity validation to the owner.

These rules govern **how** authorized assets may be edited; they never grant permission to modify third-party assets or expand an issue's approved scope.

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
