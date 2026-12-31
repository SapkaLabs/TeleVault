# Implementation goal for TeleVault’s archive MCP server

> Historical record. Use [OpenSpec](../../openspec/README.md) for current status and instructions.

Implement the single-connection MCP server in the current TeleVault checkout on **`integration/archive-assistant`**. Commit all implementation, tests, setup documentation and review fixes directly to this branch. Before the first edit, confirm the branch with `git branch --show-current` and record the starting commit from `git rev-parse HEAD` for the final review. Follow the [repository instructions](../../AGENTS.md) and the [agreed design](../implementation/archive-assistant.md#agreed-design-for-one-mcp-connection).

## Implement in dependency order

1. **One connection and named sources.** Configure one loopback Streamable HTTP endpoint at `/mcp` and an API token belonging to the TeleVault application user. Start MCP settings and topic checkpoints afresh while preserving archived posts and media. In TeleVault’s configuration panel, the user can enable Default, create and rename custom sources, and edit their chat lists. Default starts disabled and automatically covers every chat listed in the authorized archive, including newly listed chats and retained history after capture stops. Custom sources can overlap. Discovery returns only available named sources. Use a stable source ID to list its chats, search and page through history. Check the current user, workspace and source access on each protected read. [Named sources](../../openspec/history/issues/257.md) · [Local endpoint decision](../../openspec/history/issues/265.md)

2. **Posts and linked media.** Return the archived post text and links. Identify each attachment and its captured revision, provide the retained original or a scoped retrieval reference, and report an unavailable original. When a media worker has already attached data such as OCR text to a file, supply that data or an authorized reference to it. Posts and available originals must also be retrievable before any worker output exists. Server acceptance ends at delivery of the authorized archive data. [Serve archived post text and linked media through a named source](../../openspec/history/issues/260.md)

## Verify through the normal entry points

Support only MCP 2026-07-28 at the loopback endpoint. Preserve the agreed database upgrade path for retained archive contents.

Use synthetic archives and the actual configuration and MCP interfaces. Prove that a legacy token or reference has no access under the new settings. Put Workshop in both Projects and Community, obtain an attachment reference through Projects, then remove Workshop from Projects. The next Projects read using that reference must fail while Community can still retrieve the original. Cover credential revocation, workspace isolation, Default’s opt-in and automatic membership, and media with and without associated worker data. Run the relevant .NET tests, web build and configuration-panel tests. Check documentation links and pinned reference hashes. [Build and verification commands](../implementation/dotnet11-development-build.md#build-and-verify)

## Independent review and completion

After committing and verifying the implementation, **spawn one independent, read-only review agent**. Give the reviewer the starting SHA, the candidate SHA and both tickets. Have it review the complete commit range against repository standards and ticket acceptance criteria, trace access checks from discovery through original and worker-output retrieval, and identify regressions or missing test coverage. Ask for actionable findings with file and line references, or an explicit clean review.

Address substantiated findings, rerun affected checks and commit the fixes on `integration/archive-assistant`. For a fix that materially changes authorization or media delivery, request an independent recheck of that change. Finish by verifying that all changes for the goal are committed and reporting the branch, final SHA, test results, review outcome and any unresolved limitation.
