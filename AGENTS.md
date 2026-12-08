# Codex Repository Instructions

## Project Context

- Forever Pool contains a WoW Forever Lua addon, a Windows .NET companion, an ASP.NET Core API and dashboard, and a read-only MCP adapter.
- Start with README.md for the project map, setup, and feature boundaries. Use ForeverPool.toc to find the Lua files and their load order. The API and dashboard live in api/, the Windows app and uploader in companion/, and the MCP adapter in mcp/.
- Use the relevant code, tests, and observed client behavior to confirm what is implemented. Use deployment and planning notes for context.
- Keep character exports, personal tokens, private rosters, and game saves private. Use synthetic data for repository fixtures and public reports.

## Working Agreement

- Start with a file inventory in the likely directory and search narrowly for relevant symbols. Widen the search when the first results leave a concrete question.
- Prefer the project's CLI, supported MCP tools, or direct file inspection. Obtain explicit permission before using screen control or inspecting an image for evidence. Choose test entry points that match the subsystem under change.
- Preserve existing worktree changes and keep edits focused. Report overlap that prevents a safe edit.
- Follow nearby conventions and reuse existing contracts and entry points. Ask before adding or upgrading project dependencies. Keep generated builds, packages, and local game data out of source control.
- Keep capture and reporting read-only. Preserve the distinction between unknown, not shared, and known zero. Preserve observation time, sync time, market source, and the precision reported by the source.
- Preserve sharing and revocation boundaries. Check the Lua export, companion parser, API validation, and consumers before changing a shared snapshot field. Keep old snapshots usable when possible.

## Planning and Execution

- For multi-file features, architecture changes, or complex debugging, first outline the files, data flow, edge cases, and required checks. Review the plan before implementation when the user requests a planning checkpoint or a decision materially changes the agreed scope. Use existing authorization for routine implementation.
- Use one tracked goal for a coherent task when one was explicitly requested or authorized. Keep planning, implementation, validation, and small follow-ups under that goal when they serve the same objective.
- Use the smallest set of checks that answers the remaining questions. Combine independent read-only inspections when practical. Stop investigating artifacts once the current evidence suffices.
- Retry a blocked operation only after relevant circumstances change or a materially different safe approach is available. Attribute user-reported test results as user-confirmed unless a tool independently verifies them.
- If work needs to pause, record the pending checklist in Todo.md when the task uses that file. Keep completed steps and blockers accurate.

## GitHub Issues

- For work the user asks to track in Todo.md and GitHub, use one linked issue per independent deliverable in Loganphx/WowForeverDataExport. Keep implementation subtasks in the parent checklist.
- Use the GitHub CLI for authorized issue and board operations. Add project board items only when the user has identified the board for this repository.
- Use the bug label for broken existing behavior, enhancement for new or improved behavior, documentation for a documentation deliverable, and question for an open decision. Apply good first issue or help wanted only when requested.
- If GitHub access is unavailable, report which issue or board updates are pending.

## Implementation and Validation

- Use focused red-green-refactor for feature and bug-fix behavior. Establish a meaningful failing test first when feasible, confirm the expected failure, implement the smallest fix, then rerun the focused check. Explain a missing phase when the environment prevents it.
- Test observable results and relevant boundaries. Use Lua mocks for addon logic and targeted client checks for game API behavior that requires WoW. Use fixtures and loopback services for the API, companion, dashboard, and MCP. Use PostgreSQL when the change depends on its storage semantics.
- Prefer deterministic inputs and isolated, disposable state. Keep addon capture and polling paths free of unnecessary repeated work and unbounded growth.
- For code review, flag missing behavior or regression coverage, snapshot compatibility breaks, third-party or generated edits outside scope, and changes that weaken sharing or revocation.
- Summarize the result, relevant files, and checks performed. Distinguish fixture and mocked results from live WoW, hosted, and published verification.

## Daily Ledger

- Record resolved work in Ledger/YYYY-MM-DD.md using America/Phoenix time. Use one concise entry per resolved item with the actual completion time in ISO 8601, relevant files or issues, checks performed, and remaining limitations.
- Append to the ledger in chronological order. Record corrections as new entries and keep unfinished work out of resolved entries.
- When a tracked goal is active, record cumulative token checkpoints at the start and when changing phases. Use planning, implementation, debugging, rework, validation, and closure as appropriate. Derive exact phase totals from checkpoint differences and use the goal tracker for final utilization and elapsed time.
- Mark unavailable totals or phases as unavailable with the reason. Keep a concise utilization retrospective with an evidence-based improvement when one is supported. Ledger maintenance needs no separate entry.
