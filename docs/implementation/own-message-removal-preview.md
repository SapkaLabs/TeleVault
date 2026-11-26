# Count and remove your Telegram messages

In the Viewer, sign in as the local administrator and open a chat under its connected Telegram account. Choose **More actions → Delete messages from the chat**, choose a time scope, and select **Start**. Discovery pauses capture for the account. After discovery, choose **Yes, remove** to confirm the message count and any missing or incomplete backups. Removal progress shows how many of the confirmed messages Telegram reports absent.

For a chat with backup off, choose **Viewer menu → Find a chat to clean up**, or open **Configuration → Capture policy** and select the connected account. Find the chat and choose **Delete my messages**. **Find chats** also works while capture is paused. Cleanup keeps the chat’s backup selection as it was and shows how many messages lack a complete backup before confirmation.

For a read-only check, choose **Details → Count my messages**. The Viewer shows the number of matching messages. Message text, IDs, and attachment details stay off the result screen.

While discovery is running, the Viewer shows how many matching messages have been found. When Telegram asks discovery to wait up to 60 seconds for a page, TeleVault waits the stated interval and resumes at that page. The Viewer shows the retry time. A longer wait ends discovery and the Viewer shows when another count can start. A count can run for up to eight minutes. The Viewer labels incomplete counts as a minimum.

The owner expanded cleanup to any supported chat where the connected Telegram account can remove its own messages. The owner may proceed after reviewing the number of messages without a complete backup. Each cleanup stays scoped to one account and one chat. Archived messages, revisions, and media are retained when a message is removed in Telegram or when the account leaves the chat. [Owner clarification](https://github.com/SapkaLabs/TeleVault/issues/192#issuecomment-7189178583)

## Preview defaults for the target and time decision

- Use the single Telegram peer selected in the Viewer. The selection covers private chats, Saved Messages, basic groups, supergroups, and broadcast channels. Verify current group or channel membership and check channel posting or deletion rights. Visible forum topics are included in the selected supergroup. A linked discussion or migration predecessor is a separate peer. A migrated basic group is inactive for preview purposes.
- Require a message in the exact selected peer. Use the explicit sender when present. When Telegram omits the sender, use outgoing evidence for private messages and broadcast posts. Saved Messages can also use the account’s own peer. A broadcast post sent as the selected channel requires outgoing evidence. Skip anonymous group posts, forwarded messages, bot-assisted messages, and ambiguous authorship. Telegram makes the final permission decision on removal. [Telegram message fields](https://core.telegram.org/constructor/message) · [Channel deletion](https://core.telegram.org/method/channels.deleteMessages)
- Enter and display times in UTC. Match the original sending time. **From** includes that second. **To** excludes that second. An explicit end after the preview cutoff is capped at the cutoff.
- For **All** and **Now**, the cutoff is the start of the UTC second when the server accepts the preview. Messages in that second and later are outside this preview, even if they appear during the history walk. A fresh preview gets a new cutoff.
- Search basic groups and supergroups with a filter for the connected account. If Telegram rejects that filter, read the chat history directly. Direct chats and broadcast channels use history reads because Telegram can omit the sender. Both paths verify the peer, authorship, and time window locally and page from newest to oldest. A date range can complete once the read reaches before **From**. Discovery collects up to 10,000 matching messages. Known Telegram visibility limits and unverified forum-wide coverage are shown as incomplete. [Telegram sender search](https://core.telegram.org/method/messages.search) · [Telegram history](https://core.telegram.org/method/messages.getHistory) · [Pinned reference search threshold](https://github.com/TelegramPlayground/PyroTGFork/blob/40056f47c6a9c5b1be3640922332de5d30ff6462/pyrogram/methods/messages/search_messages.py#L40-L64)

The original group preview decisions are recorded in the issue tracker. [Target and time decision](https://github.com/SapkaLabs/TeleVault/issues/190) · [Preview issue](https://github.com/SapkaLabs/TeleVault/issues/197) · [Pinned Telegram research](https://github.com/SapkaLabs/TeleVault/blob/cfff8a82e43dce9dd7219342f734ba03f5c39002/docs/research/telegram-own-message-removal.md)

## Backup status

**Backed up** requires a retained observation matching the source fingerprint and an available, previously verified archive original for each attachment that requires one. Before enabling deletion confirmation, TeleVault counts these cases and checks that the managed files still open at the expected length. **Backup incomplete** covers a retained message with no matching revision or with an original that the preview cannot confirm. **No backup** means the selected account archive has no retained content observation for the message. The read never alters the archive.

## Confirmed authorization for removal

The owner approved limiting confirmation to a workspace owner with access to the connected Telegram account. Confirmation shows the account, chat, candidate count, and missing backups. It binds removal to the exact IDs counted on the server. Losing account access or required Telegram chat permissions stops further sending. [Authorization decision](https://github.com/SapkaLabs/TeleVault/issues/191)

## Capture and removal progress requirements

The owner requires cleanup to pause capture automatically at **Start**, before collecting message IDs, and restore it when cleanup finishes. TeleVault pauses the connected account and retains the current chat selections. Completion, cancellation or interruption restores the previous capture state, including any manual pause. An abandoned confirmation expires after ten minutes. The standalone preview runs without changing capture.

Show live progress and numeric counts for discovery and removal. During removal, use the confirmed candidate count as the total and distinguish confirmed absences, remaining messages, and outcomes Telegram could not verify.

## Recovery rules

The owner chose one confirmation after discovery. TeleVault records the submitted IDs before each batch and rechecks those IDs after Telegram replies, including when the send outcome is uncertain. If every submitted ID is verified absent, the current cleanup can continue. If any result is uncertain or Telegram rate-limits the account, the cleanup stops and reports the remaining work. **Stop cleanup** prevents the next batch and lets any submitted batch finish verification.

An interrupted worker restores the prior capture state on startup and checks a last submitted batch after reconnecting, when the original account and owner access still match. A stopped cleanup never sends another batch. To remove remaining messages, start a new cleanup with its own discovery and single confirmation. Existing messages, revisions, and originals continue to follow the account archive retention rules. [Recovery decision](https://github.com/SapkaLabs/TeleVault/issues/192)

## Run with a synthetic group

Build the Viewer assets, then start the existing browser fixture in preview mode from the repository root. The fixture prints a local launch URL and creates its own temporary archive. It supplies an account named **Preview fixture** with a group named **Sketchbook**, a backed-up match and a match without a backup. Enter `exit` in the fixture console to clean up.

```powershell
npm --prefix web ci
npm --prefix web run build
dotnet build dotnet/qualification/ReaderBrowserFixture -c Release
$fixture = Resolve-Path 'dotnet/qualification/ReaderBrowserFixture/bin/Release/net11.0-windows'
dotnet "$fixture/TeleVault.ReaderBrowserFixture.dll" own-message-preview "$fixture/reader"
```
