# TeleVault archive assistant

## Set up one local connection

1. Sign in to the TeleVault Viewer as the application user who owns the archive. Open **Configuration → Archive assistant** and choose **Issue API token**. Copy the archive ID and token while they are displayed.
2. Save the token in a UTF-8 text file in your private Windows user folder. Use a file outside any plugin package or shared folder.
3. Configure one stdio server in your MCP client. Set the command to the installed `TeleVault.exe` and the argument to `--archive-mcp`. Set `TELEVAULT_ARCHIVE_ID` to the archive ID and `TELEVAULT_MCP_TOKEN_FILE` to the absolute token-file path. Escape the path as JSON where applicable. Keep TeleVault running on the same PC under the same Windows user. [Example MCP configuration](../../plugins/televault-archive/mcp.json)
4. In ChatGPT Desktop, use one private copy of the [plugin folder](../../plugins/televault-archive). Set its MCP configuration, register it through your personal marketplace, install it in Desktop and select it in a private **Work → Local** conversation. Use an executable on your Windows user PATH or set the plugin command to a relative path starting with `./` within the package. [Local plugin installation](https://developers.openai.com/plugins/build/plugins#install-a-local-plugin-manually)

After upgrading a build with per-source connections, replace their client registrations with this single registration. The upgrade resets source selections and tracked topics, including their checkpoints. Existing per-source credentials, cursors and attachment references expire. Archived posts, originals and associated media-worker data remain available to share through a new source. [Fresh setup decision](https://github.com/SapkaLabs/TeleVault/issues/264#issuecomment-7462343627)

**Replace API token** takes effect immediately and displays a new token. Update the token file and reopen the client connection. **Revoke API token** closes the existing connection. Source selections stay in the Viewer when a token is replaced or revoked.

## Agreed design for one MCP connection

- **Default** starts disabled. Enabling it shares every chat listed in the user's authorized archive. It includes newly listed chats, every chat type and retained history after capture is paused or stopped.
- **Custom data sources** have stable IDs, editable names and explicit chat selections. The same chat can belong to Projects and Community. Removing it from Projects applies to the next Projects read. Community can continue to read it.

The assistant calls `archive_sources` to discover available names and IDs. Pass the chosen ID as `sourceId` to `archive_chats`, `archive_search`, `archive_history` and other archive tools. Account, chat, message, observation, media revision and byte offsets use quoted decimal IDs in MCP. Continue with the returned cursor and the same source and query. Cite the Viewer link supplied for a message and distinguish `known_account_capture_gap` from `completeness_unverified`. If the worker origin changes, call `archive_citation` with the source and message IDs for a current link. The browser applies its own sign-in and permissions when opening Viewer links. [Named source decision](https://github.com/SapkaLabs/TeleVault/issues/263#issuecomment-7462077192)

For a cross-source brief, name the sources in your request. The [archive brief skill](../../plugins/televault-archive/skills/archive-brief/SKILL.md) calls `archive_brief_evidence` for each selected ID. It pages across observations so it can surface older posts that were recently captured or corrected. For a comparison across conversations, use [tracked archive topics](archive-topics.md).

### Post and media delivery

1. Use `archive_post` with the account, chat, message and observation from a search or history result. It returns the full captured text, links and attachment references for that revision. If it returns `next`, pass that value as `cursor` to see the remaining links or attachments. Use the link offsets and lengths to find their labels in the returned text. `archive_history` and `archive_message_revisions` return bounded previews to help you select an observation.
2. Follow an attachment's `reference` via `archive_read_media` with the same `sourceId`. Use `nextOffset` as `offset` to read the next part of a larger original. The tool returns up to 1 MiB of verified original bytes per call and reports `availability: "unavailable"` if it cannot open or verify the requested original. For a small original, a compatible client can also call `resources/read` with the reference.
3. Follow `metadataReference` through `archive_read_media` to see the attached worker outputs and their references. Follow those references with the same source or `resources/read`. Current archived outputs include transcripts and verified compressed copies. Outputs are optional, so the text and available original can be read before a worker has supplied anything.
4. Use `archive_original` with the exact post and media revision IDs for direct access. `delivery: "download"` also returns a Viewer link for the signed-in reader to save the file.

Media references bind the token, named source and exact attachment. Each original or worker-output read checks the current application user, workspace and source. Obtain new cursors and media references after a worker restart or token replacement. Editing a source invalidates its saved page cursors. A client may retain content it already received. [Post and media ticket](https://github.com/SapkaLabs/TeleVault/issues/260)

## Transport and verification

The local adapter uses a current-user named pipe to the TeleVault worker. It supports MCP 2026-07-28 per-request metadata and the earlier initialization handshake. Discovery and tool lists include private, immediately stale cache hints where the protocol supports them. The worker gives the first request ten seconds to begin, subsequent requests fifteen minutes between frames, and any started frame five seconds to finish. Tool arguments, tokens and archived content stay out of diagnostics. [MCP stdio](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio) · [MCP versioning](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning)

The synthetic checks exercise the configuration API, stdio adapter and MCP protocol. They cover fresh setup, Default and source discovery, stable IDs, overlapping chats, capture coverage, legacy access, token revocation, retained originals and worker outputs. Run the [build and verification commands](dotnet11-development-build.md#build-and-verify) and `npm --prefix web run test:unit` for the configuration-panel checks.
