# TeleVault MCP

## Set up one local connection

1. Sign in to TeleVault as the archive owner. Open **Configuration → MCP** and copy the **MCP endpoint** URL.
2. Under **API tokens**, choose **Issue API token** and copy the token while it is displayed.
3. Configure a local MCP 2026-07-28 client to use Streamable HTTP with the endpoint URL and the header `Authorization: Bearer <your API token>`. [Example client configuration](../../plugins/televault-archive/mcp.json)

The default endpoint is `http://televault.localhost:50905/mcp`. The Viewer and MCP use the same address across service restarts. If you change the address or enable HTTPS, copy the endpoint shown in **Configuration → MCP** into the client configuration. [Local address settings](dotnet11-development-build.md#configure-the-local-address)

**Replace API token** takes effect immediately and displays a new token. Update the client's Authorization header. **Revoke API token** blocks requests made with that token.

## Agreed design for one MCP connection

- **Default** starts disabled. Enabling it shares every chat listed in the user's authorized archive. It includes newly listed chats, every chat type and retained history after capture is paused or stopped.
- **Custom data sources** have stable IDs, editable names and explicit chat selections. The same chat can belong to Projects and Community. Removing it from Projects applies to the next Projects read. Community can continue to read it.

Call `archive_sources` to discover available names and IDs. Pass the chosen ID as `sourceId` to `archive_chats`, `archive_search`, `archive_history` and other archive tools. Account, chat, message, observation, media revision and byte offsets use quoted decimal IDs in MCP. Continue with the returned cursor and the same source and query. Results can include Viewer links and either `known_account_capture_gap` or `completeness_unverified`. If the worker origin changes, call `archive_citation` with the source and message IDs for a current link. The browser applies its own sign-in and permissions when opening Viewer links. [Named source decision](https://github.com/SapkaLabs/TeleVault/issues/263#issuecomment-7462077192)

`archive_brief_evidence` pages through observations in a selected data source, including older posts that were recently captured or corrected. [Tracked archive topics](archive-topics.md) store explicitly recorded comparison checkpoints.

### Post and media delivery

1. Use `archive_post` with the account, chat, message and observation from a search or history result. It returns the full captured text, links and attachment references for that revision. If it returns `next`, pass that value as `cursor` to see the remaining links or attachments. Use the link offsets and lengths to find their labels in the returned text. `archive_history` and `archive_message_revisions` return bounded previews to help you select an observation.
2. Follow an attachment's `reference` via `archive_read_media` with the same `sourceId`. Use `nextOffset` as `offset` to read the next part of a larger original. The tool returns up to 1 MiB of verified original bytes per call and reports `availability: "unavailable"` if it cannot open or verify the requested original. For a small original, a compatible client can also call `resources/read` with the reference.
3. Follow `metadataReference` through `archive_read_media` to see the attached worker outputs and their references. Follow those references with the same source or `resources/read`. Current archived outputs include transcripts and verified compressed copies. Outputs are optional, so the text and available original can be read before a worker has supplied anything.
4. Use `archive_original` with the exact post and media revision IDs for direct access. `delivery: "download"` also returns a Viewer link for the signed-in reader to save the file.

Media references bind the token, named source and exact attachment. Each original or worker-output read checks the current application user, workspace and source. Obtain new cursors and media references after a worker restart or token replacement. Editing a source invalidates its saved page cursors. A client may retain content it already received. [Post and media ticket](https://github.com/SapkaLabs/TeleVault/issues/260)

## Transport and verification

The loopback worker accepts authenticated MCP 2026-07-28 JSON-RPC POST requests at `/mcp`. Each request carries protocol metadata. Use `server/discover` to read the supported revision and capabilities. Discovery and tool lists include private, immediately stale cache hints. The worker validates the Host and any supplied Origin before authenticating the token. Each protected read resolves the current grant and checks it again before delivering content. [Streamable HTTP](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)

The synthetic checks cover HTTP authentication, named source discovery, overlapping chats, token revocation, retained originals and worker outputs. Run the [build and verification commands](dotnet11-development-build.md#build-and-verify) and `npm --prefix web run test:unit` for the configuration-panel checks.
