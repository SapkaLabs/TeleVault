# Named archive connections

In the Viewer, open **Configuration → Archive connections** as the owner. Create a named connection and select the exact chats the assistant may read. The credential and archive ID appear when the connection is created. Keep the credential private. Edits apply to subsequent reads. Revocation permanently disables the credential.

For ChatGPT Desktop, copy the entire [plugin folder](../../plugins/televault-archive) to a private folder on the archive PC. Set the plugin name and display name to identify the connection. Put the connection credential in a UTF-8 text file in your private Windows user folder outside the plugin package. In the [MCP configuration](../../plugins/televault-archive/mcp.json), enter the archive ID and absolute local credential-file path, escaped as JSON. Make the installed TeleVault executable available on the Windows user PATH, or place its installation files in the private package and set the command to a path starting with `./` within that package. Use a separate plugin copy and server name for each connection. Register the package through a personal marketplace and restart Desktop. In the Plugins Directory, install it from your personal marketplace and then select it in a private **Work → Local** conversation. Keep the TeleVault archive worker running on the same PC under the same Windows user. A compatible MCP client can launch the same executable with the same arguments and environment. [Local plugin installation](https://developers.openai.com/plugins/build/plugins#install-a-local-plugin-manually) · [Agent Plugins specification](https://agent-plugins.org/specification)

The stdio adapter implements per-request version metadata for MCP 2026-07-28 and the earlier handshake through 2025-11-25. Modern discovery and tool lists carry private, immediately stale cache hints. Each tool schema advertises the exact current name of its grant. Before testing an archive question in Windows ChatGPT Work, verify that the client lists the tools and can run archive_chats through the named plugin. Record the build, mode, revision, invoked tools and whether the answer's Viewer citation opens under the reader's own permissions. The tool response metadata provides the protocol revision. Record method names and outcomes without request arguments or archive content. [Stdio](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio) · [MCP versioning](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning) · [MCP caching](https://modelcontextprotocol.io/specification/2026-07-28/server/utilities/caching)

Use the Viewer’s installed origin for citations that must survive a worker restart. During a worker run, links open with the Viewer’s normal sign-in and current reader permissions. The archive_citation tool validates an older link handle against the connection’s current chat grant and returns the current Viewer URL. A client may retain previously received content.

The adapter connects to the owning worker through a current-user named pipe. The worker stores credential digests and checks the current grant again before handing a page to the adapter. Editing a grant invalidates its paging cursors and cancels an active worker response. After bytes enter the adapter's transport, the client may already have received them. Request payloads stay out of diagnostics. Only select chats whose content the owner can share with the selected client and model.

The worker waits ten seconds for the first byte of the first MCP request and fifteen minutes between requests. Once any bytes arrive, the client has five seconds to finish the frame. A compatible client can send an MCP ping to keep an active session open or launch the adapter again after it closes.

## Comparing connections

For a one-time brief, name each connection in the request, for example “Brief me on what changed in Projects and Community.” The [plugin skill](../../plugins/televault-archive/skills/archive-brief/SKILL.md) asks for a name when the request leaves a source ambiguous. A compatible assistant can call archive_brief_evidence on each selected server, passing the requested connection name. Each server rejects a name that differs from the one on its grant. If a source is missing or unavailable, identify it in the brief.

The evidence tool pages across the selected connection in archive observation order. This can surface an older Telegram message that was recently captured or corrected. Follow relevant message context, cite the sources, and give repeated announcements once. The assistant chooses worthwhile developments and provides the brief in the current conversation.

The synthetic Windows check uses Projects, Community and Personal. Projects contains a deadline corrected in a later observation. Community repeats the announcement and shares an unrelated useful guide. Personal has a distinct fixture marker. Ask for a Projects and Community brief and record its citations and actual tool calls. Ask an ambiguous comparison and verify the client asks for the missing connection name. Repeat with Community revoked. Verify that invocation stays within the named sources and the result identifies the revoked source.

To retain a comparison point across conversations, use [tracked archive topics](archive-topics.md).

## Retrieving an original attachment

Use `archive_message_revisions` to find the exact attachment. Pass the account, chat, message, observation and `mediaRevision` as quoted IDs to `archive_original` on the same named connection. With `delivery: inspect`, the tool sends a retained PNG as an inline image and a retained PDF as an embedded resource, with a separate citation. It sends at most 1 MiB of original bytes per response. For a PDF requested with `delivery: link`, pass the returned `resourceUri` value as the `uri` argument to `archive_read_pdf` on the same connection. Compatible MCP clients can also use `resources/read`.

For `delivery: download`, an unsupported representation or an original over the response limit, the tool returns a Viewer link. The link selects the exact attachment and uses the Viewer’s own access and verified download path. The tool reports when the original is unavailable.

Original reads recheck the current chat grant, even when the request uses an earlier resource reference or the bytes are shared by another chat. Storage paths and download credentials stay inside TeleVault. A focused TeleVault test verifies the original bytes, shared-file reuse and denial after chat removal. A packaged Windows check of the signed-in Viewer download and file hash is still pending. [Read-grant decision](https://github.com/SapkaLabs/TeleVault/issues/251)

## Agreed design for one MCP connection

The setup instructions above describe the current build. The agreed design uses one local MCP connection with one API token belonging to the TeleVault application user. MCP initially lists only that user's available named data sources in the authorized workspace. The user manages sources in TeleVault’s configuration panel.

- **Default** starts disabled. When enabled, it covers every chat listed in the user’s authorized archive, across all chat types. Newly listed chats join automatically. TeleVault manages its membership.
- **Custom sources** have user-chosen names and editable chat selections. A user can include Workshop in both Projects and Community, then remove it from Projects and continue to read it through Community.

A client can request the chats in a selected source and read their retained history, including when capture is paused or stopped. Each MCP read checks the user’s access and current source membership, including a read made with an earlier attachment reference. [Choose how one MCP connection exposes named archive sources](https://github.com/SapkaLabs/TeleVault/issues/263#issuecomment-7462077192)

The recommended interface returns a stable ID and display name per source. A paged chat list or search takes that ID. TeleVault can keep indexed membership rows for custom sources and resolve Default directly from the authorized archive listing. Discovery then reads one entry per source regardless of how many chats it contains.

Setup starts with a new user token and fresh MCP settings. The user registers the single connection and creates the desired sources. Existing source selections, tracked-topic checkpoints and old MCP references do not transfer. The archived posts and retained media stay in place and can be read through the new sources. [Choose how existing archive connections and tracked topics carry forward](https://github.com/SapkaLabs/TeleVault/issues/264#issuecomment-7462343627)

### Post and media delivery

Reading an archived post supplies its text and links and identifies the media attached to that captured revision. A client can retrieve the available original through the selected source. When a media worker has associated data with the file, the server also supplies that data or a scoped reference to it. For example, a PDF can have worker-produced OCR text. The post and its available media are readable both before and after that output exists. [Serve archived post text and linked media through a named source](https://github.com/SapkaLabs/TeleVault/issues/260)
