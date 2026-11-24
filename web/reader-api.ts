import { z } from "zod/mini";
import { accountId, auth, chatId, chatView, migrationView, request, type BrowserGrant, type ChatScope } from "./protocol";
import { type ChatFolder } from "./reader-route";

const accounts = z.array(z.object({ id: accountId, name: z.string() }));
const dashboardAccount = z.object({
  id: accountId, name: z.string(),
  connection: z.enum(["disconnected", "signing_in", "connected", "interrupted", "revoking"]),
  capture: z.enum(["off", "paused", "waiting", "receiving", "backfilling", "interrupted"]),
  selected_chats: z.int(), needs_attention: z.boolean(), backfill_batches: z.nullable(z.int()),
  last_capture_at: z.nullable(z.string()),
});
const dashboard = z.object({ accounts: z.array(dashboardAccount), sampled_at: z.string() });
const rosterChat = z.extend(chatView, { preview: z.nullable(z.string()), source_time: z.nullable(z.int()) });
const rosterCursor = z.object({ time: z.int(), chat: chatId });
const roster = z.object({ chats: z.array(rosterChat), next: z.nullable(rosterCursor) });
const chatGroups = z.object({
  folders: z.array(z.object({ id: z.int(), name: z.string(), emoji: z.nullable(z.string()), chat_count: z.int() })),
  archived_count: z.int(),
});
const anchor = z.object({ chat: chatId, message: z.int() });
const text = z.nullable(z.string());
const timestamp = z.nullable(z.int());
const textEntity = z.object({
  kind: z.enum(["bold", "italic", "underline", "strike", "code", "pre", "quote", "mention", "email",
    "url", "text_url", "spoiler", "hashtag", "cashtag"]),
  offset: z.int(), length: z.int(), value: text,
});
const archivedEntities = z.optional(z.nullable(z.array(textEntity)));
const media = z.object({
  id: z.int(), name: text,
  preview: z.nullable(z.enum(["image/jpeg", "image/png", "audio/wav", "audio/ogg", "video/mp4"])),
  state: z.enum(["pending", "downloading", "waiting", "paused", "repair", "unavailable", "available"]),
});
const row = z.object({
  anchor, observation: z.int(), text, sent_at: timestamp, edited_at: timestamp, observed_at: timestamp,
  sender: text, outgoing: z.nullable(z.boolean()), reply_to: z.nullable(z.int()),
  deleted: z.boolean(), revisions: z.int(), media: z.array(media),
  sender_key: z.optional(text),
  entities: archivedEntities,
  reply: z.optional(z.nullable(z.object({ anchor, sender: text, excerpt: text, deleted: z.boolean() }))),
});
const timeline = z.object({
  account: accountId, chat: chatId, summary: chatView, rows: z.array(row), older: z.boolean(),
  newer: z.boolean(), newest: z.nullable(anchor), migration: z.nullable(migrationView),
});
const sharedMedia = z.object({
  groups: z.array(z.object({ anchor, observation: z.int(), media: z.array(media) })),
  next: z.nullable(z.int()),
});
const revision = z.object({
  id: z.int(), text, sent_at: timestamp, edited_at: timestamp, seen_at: timestamp, sender: text,
  provenance: z.enum(["live", "backfill", "reconciliation", "legacy"]),
  resolution: z.enum(["confirmed", "historical", "unresolved"]), deleted: z.boolean(), media: z.array(media),
  entities: archivedEntities,
});
const history = z.object({
  account: accountId, anchor, revisions: z.array(revision), next: z.nullable(z.int()),
});
const editPreview = z.object({ previous: z.nullable(z.object({ text, observed_at: timestamp })) });
const editedCursor = z.object({ edited_at: z.int(), observation: z.int() });
const editedPage = z.object({
  count: z.int(),
  messages: z.array(z.object({ anchor, observation: z.int(), text, edited_at: z.int() })),
  next: z.nullable(editedCursor),
});
const hit = z.object({
  key: z.int(), anchor, observation: z.int(), chat_name: z.string(), text: z.string(), sent_at: timestamp, deleted: z.boolean(),
});
const searchResult = z.object({
  account: accountId, chats: z.array(z.object({ id: chatId, name: z.string() })),
  messages: z.array(hit), message_count: z.int(), chat_count: z.int(), chat_next: z.nullable(chatId), next: z.nullable(z.int()),
});
export const theme = z.enum(["system", "light", "dark"]);
const preferences = z.object({
  account: z.nullable(accountId), chat: z.nullable(chatId), missing_target: z.boolean(),
  theme, theme_revision: z.int(),
});
const storage = z.object({ folder: z.string(), free_bytes: z.nullable(z.number()), low_space: z.boolean(), version: z.string() });

const sqliteRuntime = z.object({
  version: z.string(),
  journal_mode: z.string(),
  synchronous: z.int(),
  foreign_keys: z.boolean(),
  fts5: z.boolean(),
  compile_options: z.array(z.string()),
});

export type SqliteRuntime = z.infer<typeof sqliteRuntime>;

export type ReaderAccount = z.infer<typeof accounts>[number];
export type DashboardAccount = z.infer<typeof dashboardAccount>;
export type DashboardSample = z.infer<typeof dashboard>;
export type ReaderChat = z.infer<typeof rosterChat>;
export type Roster = z.infer<typeof roster>;
export type RosterCursor = z.infer<typeof rosterCursor>;
export type ChatGroups = z.infer<typeof chatGroups>;
export type Anchor = z.infer<typeof anchor>;
export type Timeline = z.infer<typeof timeline>;
export type TimelinePage = { page: "latest" } | { page: "before" | "after" | "around"; anchor: Anchor };
export type Message = z.infer<typeof row>;
export type Media = z.infer<typeof media>;
export type TextEntity = z.infer<typeof textEntity>;
export type EditedPage = z.infer<typeof editedPage>;
export type SharedMedia = z.infer<typeof sharedMedia>;
export type History = z.infer<typeof history>;
export type Hit = z.infer<typeof hit>;
export type SearchResult = z.infer<typeof searchResult>;
export type Preferences = z.infer<typeof preferences>;
export type Theme = z.infer<typeof theme>;
export type Storage = z.infer<typeof storage>;
type PreferenceChange =
  | { kind: "location"; account: ChatScope["account"]; chat: ChatScope["chat"] | null }
  | { kind: "theme"; theme: Theme; expected_revision: number };

const base = "/api/v1/reader";
function accountPath(account: ChatScope["account"]) { return `${base}/accounts/${account}`; }
function chatPath(scope: ChatScope) { return `${accountPath(scope.account)}/chats/${scope.chat}`; }

async function load<T extends z.ZodMiniType>(
  schema: T, grant: BrowserGrant, path: string, signal?: AbortSignal,
  command?: { method: "POST" | "PUT"; data: unknown },
): Promise<z.output<T>> {
  const response = await request(path, {
    method: command?.method, signal,
    headers: command ? { ...auth(grant), "Content-Type": "application/json" } : auth(grant),
    body: command ? JSON.stringify(command.data) : undefined,
  });
  return schema.parse(await response.json());
}

export const loadAccounts = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(accounts, grant, `${base}/accounts`, signal);

export const loadDashboard = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(dashboard, grant, `${base}/dashboard`, signal);

export function loadRoster(grant: BrowserGrant, account: ChatScope["account"], after: RosterCursor | null, signal: AbortSignal, folder: ChatFolder = null) {
  const params = new URLSearchParams();
  if (after) {
    params.set("time", String(after.time));
    params.set("chat", String(after.chat));
  }
  if (folder === "archived") params.set("archived", "true");
  else if (folder !== null) params.set("folder", String(folder));
  return load(roster, grant, `${accountPath(account)}/chats?${params}`, signal);
}

export const loadChatGroups = (grant: BrowserGrant, account: ChatScope["account"], signal: AbortSignal) =>
  load(chatGroups, grant, `${accountPath(account)}/chat-groups`, signal);

export const resolveTelegramLink = (grant: BrowserGrant, account: ChatScope["account"], link: string, signal: AbortSignal) =>
  load(anchor, grant, `${accountPath(account)}/telegram-message-link`, signal, { method: "POST", data: { link } });

export const loadTimeline = (grant: BrowserGrant, scope: ChatScope, page: TimelinePage, signal: AbortSignal) =>
  load(timeline, grant, chatPath(scope), signal, { method: "POST", data: page });

export const loadSharedMedia = (grant: BrowserGrant, scope: ChatScope, after: number | null, signal: AbortSignal) =>
  load(sharedMedia, grant, `${chatPath(scope)}/media${after === null ? "" : `?after=${after}`}`, signal);

export const loadHistory = (grant: BrowserGrant, account: ChatScope["account"], key: Anchor, after: number | null, signal: AbortSignal) =>
  load(history, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/history${after === null ? "" : `?after=${after}`}`, signal);

export const loadRetained = (grant: BrowserGrant, account: ChatScope["account"], key: Anchor, observation: number | undefined, signal: AbortSignal) =>
  load(history, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/retained${observation === undefined ? "" : `?observation=${observation}`}`, signal);

export const loadPreviousEdit = (grant: BrowserGrant, account: ChatScope["account"], key: Anchor, current: number, signal: AbortSignal) =>
  load(editPreview, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/previous-edit?current=${current}`, signal);

export function loadEdited(grant: BrowserGrant, scope: ChatScope, text: string, after: EditedPage["next"], signal: AbortSignal) {
  const params = new URLSearchParams({ text });
  if (after) {
    params.set("time", String(after.edited_at));
    params.set("after", String(after.observation));
  }
  return load(editedPage, grant, `${chatPath(scope)}/edited?${params}`, signal);
}

export const searchArchive = (
  grant: BrowserGrant, account: ChatScope["account"], text: string, chat: ChatScope["chat"] | null,
  after: number | null, chatAfter: ChatScope["chat"] | null, signal: AbortSignal,
) => load(searchResult, grant, `${accountPath(account)}/search`, signal, { method: "POST", data: { text, chat, after, chat_after: chatAfter } });

export const loadPreferences = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(preferences, grant, `${base}/preferences`, signal);

export const savePreference = (grant: BrowserGrant, data: PreferenceChange, signal?: AbortSignal) =>
  load(preferences, grant, `${base}/preferences`, signal, { method: "PUT", data });

export const loadStorage = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(storage, grant, `${base}/storage`, signal);

export function keyOf(value: Anchor) { return `${value.chat}:${value.message}`; }

export const loadSqliteRuntime = (grant: BrowserGrant, signal: AbortSignal) =>
  load(sqliteRuntime, grant, `${base}/storage/runtime`, signal);
