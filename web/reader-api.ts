import { z } from "zod/mini";
import { accountId, auth, chatId, chatView, messageLinkHandle, migrationView, request,
  type BrowserGrant, type ChatScope, type MessageLinkHandle } from "./protocol";
import { type ChatFolder } from "./reader-route";
import { type TagScope } from "./search-tag";

const accounts = z.array(z.object({ id: accountId, name: z.string() }));
const dashboardAccount = z.object({
  id: accountId, name: z.string(),
  connection: z.enum(["disconnected", "signing_in", "connected", "interrupted", "revoking"]),
  capture: z.enum(["off", "paused", "waiting", "receiving", "backfilling", "interrupted", "stale"]),
  selected_chats: z.int(), needs_attention: z.boolean(), backfill_batches: z.nullable(z.int()),
  last_capture_at: z.nullable(z.string()),
  last_capture_check_at: z.optional(z.nullable(z.string())),
  last_capture_kind: z.optional(z.nullable(z.enum(["legacy", "live", "backfill", "reconciliation"]))),
  last_capture_coverage: z.optional(z.nullable(z.enum(["unverified", "interrupted", "ambiguous"]))),
  last_statistics_at: z.optional(z.nullable(z.string())),
  processing: z.optional(z.nullable(z.object({ revision: z.int(), reported_at: z.string(),
    kind: z.enum(["transcription", "compression"]),
    state: z.enum(["processing", "complete", "no_savings", "superseded", "canceled", "failed"]),
  }))),
  media: z.optional(z.nullable(z.object({ queued: z.int(), running: z.int(), verified: z.int(),
    source_unavailable: z.int(), attention: z.int(), bytes_per_second: z.optional(z.int().check(z.nonnegative())),
    sampled_at: z.optional(z.nullable(z.string())), reports_stale: z.optional(z.boolean()),
    uncommitted_bytes: z.optional(z.int().check(z.nonnegative())),
    activity: z.optional(z.nullable(z.object({
      phase: z.enum(["receiving", "verifying", "retry_wait", "queued", "paused", "idle"]),
      received: z.int().check(z.nonnegative()), expected: z.optional(z.nullable(z.int().check(z.nonnegative()))),
      receiving_files: z.optional(z.int().check(z.nonnegative())),
      last_data_at: z.optional(z.nullable(z.string())), retry_at: z.optional(z.nullable(z.string())),
    }))),
  }))),
});
const dashboard = z.object({ accounts: z.array(dashboardAccount), sampled_at: z.string(), transcript_connector_ready: z.optional(z.boolean()) });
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
const telegramLinkTarget = z.extend(anchor, { topic: z.optional(timestamp) });
const pollDetail = z.object({
  kind: z.literal("poll"), question: text, quiz: z.nullable(z.boolean()), closed: z.nullable(z.boolean()),
  choices: z.array(z.object({ key: z.string(), text: z.string() })),
  results: z.nullable(z.object({
    total: timestamp,
    votes: z.array(z.object({ key: z.string(), count: timestamp, correct: z.nullable(z.boolean()) })),
  })),
});
const archiveDetail = z.discriminatedUnion("kind", [
  pollDetail,
  z.object({ kind: z.literal("location"), live: z.boolean(), latitude: z.nullable(z.number()), longitude: z.nullable(z.number()),
    accuracy_meters: timestamp, expires_at: timestamp, venue: text, address: text,
    map_position: z.optional(timestamp), map_position_at: z.optional(timestamp) }),
  z.object({ kind: z.literal("contact"), first: text, last: text, phone: text, vcard: text }),
  z.object({ kind: z.literal("web_preview"), site: text, title: text, description: text, url: text, image_position: timestamp }),
  z.object({ kind: z.literal("special"), media: z.enum(["dice", "invoice", "story", "giveaway", "giveaway_results", "game", "unknown"]),
    title: text, description: text, amount: timestamp, unit: text, ends_at: timestamp }),
  z.object({ kind: z.literal("service"), event: z.enum(["created", "title_changed", "joined", "left", "photo_changed", "photo_removed", "pinned", "migration", "other"]),
    title: text, related_id: z.optional(text) }),
]);
const pollCursor = z.object({ batch: z.int(), ordinal: z.int() });
const pollHistory = z.object({
  observations: z.array(z.object({ cursor: pollCursor, observed_at: z.int(), detail: pollDetail })),
  next: z.nullable(pollCursor),
});
const reactionCursor = z.object({ batch: z.int(), ordinal: z.int() });
const reactionCount = z.object({ kind: z.enum(["emoji", "custom_emoji", "paid"]), value: z.string(), count: z.int() });
const reactionSnapshot = z.object({
  cursor: reactionCursor, observed_at: z.int(), provenance: z.enum(["live", "backfill", "reconciliation", "legacy"]),
  counts: z.array(reactionCount), earlier: z.boolean(),
});
const emojiAsset = z.object({ media: z.int(), format: z.enum(["image", "video", "tgs"]), fallback: text });
const emojiAssets = z.optional(z.nullable(z.record(z.string(), emojiAsset)));
export type EmojiAsset = z.infer<typeof emojiAsset>;
export type EmojiAssets = Readonly<Record<string, EmojiAsset>>;
const reactionHistory = z.object({ observations: z.array(reactionSnapshot), next: z.nullable(reactionCursor), emoji: emojiAssets });
const textEntity = z.object({
  kind: z.enum(["bold", "italic", "underline", "strike", "code", "pre", "quote", "mention", "email",
    "url", "text_url", "spoiler", "hashtag", "cashtag", "custom_emoji"]),
  offset: z.int(), length: z.int(), value: text,
});
const archivedEntities = z.optional(z.nullable(z.array(textEntity)));
const mediaKind = z.enum(["photo", "video", "animation", "round_video", "sticker", "voice", "audio", "file", "other"]);
const sourceTopic = z.optional(z.nullable(z.int().check(z.positive())));
const pinned = z.object({ id: z.int(), anchor, observed_at: z.int(), active: z.boolean(), available: z.boolean(),
  deleted: z.boolean(), preview: text, media_kind: z.nullable(mediaKind), topic: sourceTopic });
const pins = z.object({ total: z.int(), current: z.int(), pins: z.array(pinned), next: z.nullable(z.int()) });
const transcriptSummary = z.object({
  id: z.int(), state: z.enum(["processing", "available", "unavailable"]), source: z.string(), observed_at: z.int(), language: text,
});
export const mediaPreview = z.enum(["image/jpeg", "image/png", "image/gif", "image/webp",
  "audio/wav", "audio/ogg", "audio/mpeg", "audio/mp4", "video/mp4", "video/webm"]);
const media = z.object({
  id: z.int(), name: text, position: z.optional(z.int().check(z.nonnegative())),
  preview: z.nullable(mediaPreview),
  state: z.enum(["pending", "downloading", "waiting", "paused", "repair", "unavailable", "available", "filtered", "retry_scheduled", "failed"]),
  kind: z.optional(z.nullable(mediaKind)),
  length: z.optional(timestamp), width: z.optional(timestamp), height: z.optional(timestamp),
  duration_seconds: z.optional(z.nullable(z.number())),
  condition: z.optional(z.nullable(z.enum(["offline", "telegram", "storage_pressure", "storage_missing",
    "authorization", "historical_bytes", "integrity_repair", "original_missing", "source_size_limit"]))),
  transcript: z.optional(z.nullable(transcriptSummary)),
  mime: z.optional(text),
  has_retained_original: z.optional(z.boolean()),
  has_thumbnail: z.optional(z.boolean()),
});
const transcriptRevision = z.object({ summary: transcriptSummary, text });
const transcriptPage = z.object({ recording: media, revisions: z.array(transcriptRevision), next: z.nullable(z.int()) });
const archivedLinkTarget = z.extend(anchor, { account: accountId, topic: sourceTopic });
const issuedMessageLink = z.object({ handle: messageLinkHandle });
const replySource = z.object({ anchor: z.nullable(anchor), sender: text, excerpt: text, deleted: z.boolean(), topic: sourceTopic });
const forwardSource = z.object({ source_name: text, anchor: z.nullable(anchor), topic: sourceTopic });
const earlierLocationMap = z.object({ media: z.int().check(z.positive()), latitude: z.number().check(z.gte(-90), z.lte(90)),
  longitude: z.number().check(z.gte(-180), z.lte(180)), position_at: timestamp, observed_at: z.int(), width: timestamp, height: timestamp });
export type EarlierLocationMap = z.infer<typeof earlierLocationMap>;
const row = z.object({
  anchor, observation: z.int(), text, sent_at: timestamp, edited_at: timestamp, observed_at: timestamp,
  sender: text, outgoing: z.nullable(z.boolean()), reply_to: z.nullable(z.int()),
  deleted: z.boolean(), revisions: z.int(), media: z.array(media),
  sender_key: z.optional(text),
  entities: archivedEntities,
  reply: z.optional(z.nullable(replySource)),
  album: z.optional(text),
  forward: z.optional(z.nullable(forwardSource)),
  deleted_media_kind: z.optional(z.nullable(mediaKind)),
  detail: z.optional(z.nullable(archiveDetail)),
  detail_changed: z.optional(z.boolean()),
  detail_observed_at: z.optional(timestamp),
  detail_recovered: z.optional(z.boolean()),
  detail_recovered_at: z.optional(timestamp),
  poll_history_available: z.optional(z.boolean()),
  reactions: z.optional(z.nullable(reactionSnapshot)),
  connected_author: z.optional(z.nullable(z.object({ id: accountId, name: z.string() }))),
  earlier_map: z.optional(earlierLocationMap),
});
const timeline = z.object({
  account: accountId, chat: chatId, summary: chatView, rows: z.array(row), older: z.boolean(),
  newer: z.boolean(), newest: z.nullable(anchor), oldest: z.optional(z.nullable(anchor)), migration: z.nullable(migrationView),
  arrivals: z.optional(z.int()),
  topic: z.optional(z.nullable(z.int())),
  emoji: emojiAssets,
});
const forum = z.object({ forum: z.boolean(), topics: z.array(z.object({ id: z.int(), title: z.string(), icon_color: timestamp,
  icon_emoji: text, pinned: z.boolean(), closed: z.boolean(), messages: z.int() })), emoji: emojiAssets });
export const mediaCategory = z.enum(["visual", "audio", "files"]);
const galleryItem = z.object({ anchor, sender: text, sent_at: timestamp, deleted_at: timestamp, caption: text,
  entities: archivedEntities, media, topic: sourceTopic });
const sharedMedia = z.object({
  categories: z.array(mediaCategory), category: z.nullable(mediaCategory), items: z.array(galleryItem),
  next: z.nullable(z.int()), local_file_actions: z.optional(z.boolean()),
});
const revision = z.object({
  id: z.int(), text, sent_at: timestamp, edited_at: timestamp, seen_at: timestamp, sender: text,
  provenance: z.enum(["live", "backfill", "reconciliation", "legacy"]),
  resolution: z.enum(["confirmed", "historical", "unresolved"]), deleted: z.boolean(), media: z.array(media),
  entities: archivedEntities,
  detail: z.optional(z.nullable(archiveDetail)),
  media_signature: z.optional(z.nullable(z.string())),
});
const history = z.object({
  account: accountId, anchor, revisions: z.array(revision), next: z.nullable(z.int()),
  current_observation: z.optional(z.nullable(z.int())), first_seen_edited: z.optional(z.boolean()),
  emoji: emojiAssets, has_earlier: z.optional(z.boolean()),
  can_verify_original: z.optional(z.boolean()),
  local_file_actions: z.optional(z.boolean()),
});
const editPreview = z.object({ previous: z.nullable(z.object({ text, observed_at: timestamp })) });
const historyCounts = z.object({ edited: z.int().check(z.gte(0)), deleted: z.int().check(z.gte(0)) });
const editedCursor = z.object({ edited_at: z.int(), observation: z.int() });
const editedPage = z.object({
  count: z.int(),
  messages: z.array(z.object({ anchor, observation: z.int(), text, edited_at: z.int(), topic: sourceTopic })),
  next: z.nullable(editedCursor),
});
const deletedCursor = z.object({ observed_at: z.int(), observation: z.int() });
const deletedPage = z.object({
  count: z.int(),
  messages: z.array(z.object({ anchor, observation: z.int(), text, observed_at: z.int(), topic: sourceTopic })),
  next: z.nullable(deletedCursor),
});
const hit = z.object({
  key: z.int(), anchor, observation: z.int(), chat_name: z.string(), text: z.string(), sent_at: timestamp, deleted: z.boolean(), topic: sourceTopic,
});
const transcriptHit = z.object({
  key: z.int(), anchor, recording: z.int(), chat_name: z.string(), excerpt: z.string(), source: z.string(), observed_at: z.int(), topic: sourceTopic,
});
const searchResult = z.object({
  account: accountId, chats: z.array(z.object({ id: chatId, name: z.string() })),
  messages: z.array(hit), message_count: z.int(), chat_count: z.int(), chat_next: z.nullable(chatId), next: z.nullable(z.int()),
  transcripts: z.optional(z.nullable(z.array(transcriptHit))), transcript_count: z.optional(z.int()), transcript_next: z.optional(timestamp),
});
export const theme = z.enum(["system", "light", "dark"]);
const preferences = z.object({
  account: z.nullable(accountId), chat: z.nullable(chatId), missing_target: z.boolean(),
  theme, theme_revision: z.int(),
});
const storage = z.object({
  folder: text, free_bytes: z.nullable(z.number()), low_space: z.boolean(), version: z.string(),
  process_bytes: z.optional(z.int()),
  sampled_at: z.optional(z.string()),
  database_bytes: z.optional(timestamp), verified_media_bytes: z.optional(timestamp),
  details_sampled_at: z.optional(text),
});
const archiveCounts = z.object({ chats: z.int(), messages: z.int(), media: z.int(), originals: z.int(), original_bytes: z.int(), oldest_sent_at: timestamp });
const statistics = z.object({
  counts: archiveCounts,
  sampled_at: z.string(),
  can_view_storage: z.optional(z.boolean()),
});
const imageBytes = z.nullable(z.base64());
const peerInformation = z.object({
  account: z.string(), oldest: z.nullable(anchor), topic: timestamp, topic_title: text, counts: z.nullable(archiveCounts),
  history_counts: z.nullable(historyCounts),
  peer: z.object({ name: z.string(), kind: z.nullable(z.enum(["person", "group", "channel"])),
    telegram_id: text, username: text, bio: text, participants: timestamp, avatar: imageBytes, has_photos: z.boolean() }),
});
const profilePhoto = z.object({ id: z.int(), observed_at: z.int(), thumbnail: imageBytes, current: z.boolean() });
const profilePhotos = z.object({ total: z.int(), photos: z.array(profilePhoto), next: timestamp, snapshot: timestamp });
const telegramUserKey = z.string().check(z.regex(/^[1-9][0-9]{0,18}$/));
const groupMembership = z.enum(["unknown", "current", "former"]);
const groupRosterCoverage = z.enum(["complete", "partial", "hidden", "unavailable"]);
const groupProfiles = z.object({
  profiles: z.array(z.object({
    telegram_id: telegramUserKey, name: z.nullable(z.string()), username: z.nullable(z.string()),
    bio: z.nullable(z.string()), avatar: imageBytes, seen_in_messages: z.boolean(), seen_in_membership: z.boolean(),
    membership: groupMembership, last_known_membership: groupMembership,
  })),
  next: z.nullable(telegramUserKey), coverage: z.nullable(groupRosterCoverage),
});
const groupProfileProgress = z.object({
  captured_profiles: z.int().check(z.nonnegative()), selected: z.boolean(),
  coverage: z.nullable(groupRosterCoverage), roster_checked_at: timestamp,
  backfill: z.nullable(z.object({
    status: z.enum(["ready", "running", "retry_scheduled", "waiting", "needs_attention",
      "source_unavailable", "complete", "cancelled", "paused"]),
    batches: z.int().check(z.nonnegative()),
  })),
});
const groupProfileHistory = z.object({
  changes: z.array(z.object({
    id: z.int(), observed_at: z.string(), source_at: z.nullable(z.string()),
    evidence: z.enum(["message", "roster", "membership_event"]), membership: z.nullable(groupMembership),
    name: z.nullable(z.string()), username: z.nullable(z.string()), bio: z.nullable(z.string()), avatar: imageBytes,
  })),
  next: z.nullable(z.int()),
});
const messageInformation = z.object({
  anchor, account: z.string(), chat: z.string(), sender: text, source_chat: z.string(), source_sender: text,
  sent_at: timestamp, edited_at: timestamp, deleted_at: timestamp, observed_at: z.int(),
  provenance: z.enum(["live", "backfill", "reconciliation", "legacy"]),
  observation: z.int(), content_observation: z.int(), topic: timestamp,
  pin: z.enum(["none", "current", "earlier"]), reply_to: timestamp,
  reply: z.nullable(replySource), forward: z.nullable(forwardSource), media: z.array(media),
  local_file_actions: z.optional(z.boolean()),
  can_verify_original: z.optional(z.boolean()),
  can_save_compressed_copy: z.optional(z.boolean()),
  compressed_copies: z.optional(z.nullable(z.array(z.object({
    revision: z.int(), input_bytes: z.int(), output_bytes: z.int(), saved_bytes: z.int(), verified_at: z.int(), source: z.string(),
  })))),
  connected_author: z.optional(z.nullable(z.object({ id: accountId, name: z.string() }))),
});
export type DesktopFileAction = "copy_path" | "open" | "reveal";
const desktopFileResult = z.object({ path: text });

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
export type TelegramLinkTarget = z.infer<typeof telegramLinkTarget>;
export type Timeline = z.infer<typeof timeline>;
export type Forum = z.infer<typeof forum>;
export type TimelinePage = { page: "latest" } | { page: "before" | "after" | "around"; anchor: Anchor };
export type Message = z.infer<typeof row>;
export type Media = z.infer<typeof media>;
export type TextEntity = z.infer<typeof textEntity>;
export type ArchivedDetail = z.infer<typeof archiveDetail>;
export type PollDetail = z.infer<typeof pollDetail>;
export type PollHistoryPage = z.infer<typeof pollHistory>;
type ChangeCursor = { time: number; observation: number };
export type ChangedPage = {
  count: number;
  messages: { anchor: Anchor; observation: number; text: string | null; time: number; topic?: number | null }[];
  next: ChangeCursor | null;
};
export type SharedMedia = z.infer<typeof sharedMedia>;
export type Pin = z.infer<typeof pinned>;
export type PinPage = z.infer<typeof pins>;
export type GalleryItem = z.infer<typeof galleryItem>;
export type MediaCategory = z.infer<typeof mediaCategory>;
export type History = z.infer<typeof history>;
export type Hit = z.infer<typeof hit>;
export type SearchResult = z.infer<typeof searchResult>;
export type Preferences = z.infer<typeof preferences>;
export type Theme = z.infer<typeof theme>;
export type Storage = z.infer<typeof storage>;
export type Statistics = z.infer<typeof statistics>;
export type PeerInformation = z.infer<typeof peerInformation>;
export type HistoryCounts = z.infer<typeof historyCounts>;
export type ProfilePhoto = z.infer<typeof profilePhoto>;
export type ProfilePhotos = z.infer<typeof profilePhotos>;
export type ProfilePhotoContinuation = { before: number; snapshot: number };
export type GroupProfiles = z.infer<typeof groupProfiles>;
export type GroupProfileProgress = z.infer<typeof groupProfileProgress>;
export type GroupProfileHistory = z.infer<typeof groupProfileHistory>;
export type MessageInformation = z.infer<typeof messageInformation>;
type PreferenceChange =
  | { kind: "location"; account: ChatScope["account"]; chat: ChatScope["chat"] | null }
  | { kind: "theme"; theme: Theme; expected_revision: number };

const base = "/api/v1/reader";
function accountPath(account: ChatScope["account"]) { return `${base}/accounts/${account}`; }
function chatPath(scope: ChatScope) { return `${accountPath(scope.account)}/chats/${scope.chat}`; }

export async function loadThumbnail(grant: BrowserGrant, account: ChatScope["account"], media: number, signal: AbortSignal) {
  const response = await request(`${accountPath(account)}/media/${media}/thumbnail`, { headers: auth(grant), signal });
  const image = await response.blob();
  if (image.type !== "image/jpeg" || image.size === 0 || image.size > 16 * 1024)
    throw new Error("Unexpected attachment thumbnail.");
  return image;
}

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

const wallpaper = z.discriminatedUnion("kind", [
  z.object({ kind: z.enum(["plain", "grid", "dots"]), mime: z.null(), image: z.null() }),
  z.object({ kind: z.literal("custom"), mime: z.enum(["image/jpeg", "image/png", "image/webp"]),
    image: z.base64() }),
]);
const notificationPreference = z.object({ enabled: z.boolean() });
export type Wallpaper = z.infer<typeof wallpaper>;
export type NotificationPreference = z.infer<typeof notificationPreference>;

export const loadWallpaper = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(wallpaper, grant, `${base}/wallpaper`, signal);
export const loadNotifications = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(notificationPreference, grant, `${base}/notifications`, signal);

export const statisticsRefreshMinutes = z.union([z.literal(0), z.literal(5), z.literal(15), z.literal(30)]);
export type StatisticsRefreshMinutes = z.infer<typeof statisticsRefreshMinutes>;
const statisticsPreference = z.object({ hide_menu: z.boolean(), refresh_minutes: z.optional(statisticsRefreshMinutes) });
export type StatisticsPreference = Required<z.infer<typeof statisticsPreference>>;

export async function loadStatisticsPreference(grant: BrowserGrant, signal: AbortSignal): Promise<StatisticsPreference> {
  const preference = await load(statisticsPreference, grant, `${base}/statistics-preference`, signal);
  return { ...preference, refresh_minutes: preference.refresh_minutes ?? 0 };
}

export function writeReaderPersonalSetting(grant: BrowserGrant,
  change: { kind: "wallpaper"; value: Wallpaper } | { kind: "notifications"; value: NotificationPreference } |
    { kind: "statistics-preference"; value: Partial<StatisticsPreference> }) {
  return request(`${base}/${change.kind}`, {
    method: "PUT", headers: { ...auth(grant), "Content-Type": "application/json" }, body: JSON.stringify(change.value),
  });
}

// This order matches the archive's ReaderChangeKind values used in the keyset cursor.
const changeEvents = ["edit", "deletion", "transcript", "reaction_withdrawal"] as const;
export const changeKind = z.enum(["all", ...changeEvents]);
export const changePeriod = z.enum(["all", "week", "month"]);
const changeFilters = z.object({ kind: changeKind, period: changePeriod });
const changeCursor = z.object({ observed_at: z.int(), commit: z.int(), ordinal: z.int(), kind: z.enum(changeEvents) });
const changeItem = z.object({
  cursor: changeCursor, anchor, chat_name: z.string(), preview: z.nullable(z.string()),
  observation: z.nullable(z.int()), recording: z.nullable(z.int()), source: z.nullable(z.string()),
  provenance: z.enum(["live", "backfill", "reconciliation", "legacy"]), topic: sourceTopic,
});
const changePage = z.object({
  account: accountId, chat: z.nullable(chatId), chat_name: z.nullable(z.string()),
  filters: changeFilters, items: z.array(changeItem), next: z.nullable(changeCursor),
  through_commit: z.int(), unseen: z.nullable(z.int()),
});
export type ChangeFilters = z.infer<typeof changeFilters>;
export type ChangeItem = z.infer<typeof changeItem>;
export type ChangeFeedCursor = z.infer<typeof changeCursor>;
export type ChangePage = z.infer<typeof changePage>;

export function compareChangeCursor(left: ChangeFeedCursor, right: ChangeFeedCursor) {
  return left.observed_at - right.observed_at || left.commit - right.commit || left.ordinal - right.ordinal ||
    changeEvents.indexOf(left.kind) - changeEvents.indexOf(right.kind);
}

export function sameChangeFilters(left: ChangeFilters, right: ChangeFilters) {
  return left.kind === right.kind && left.period === right.period;
}

export async function loadChangeFeed(grant: BrowserGrant, account: ChatScope["account"], chat: ChatScope["chat"] | null,
  filters: ChangeFilters | null, before: ChangeFeedCursor | null, signal: AbortSignal) {
  const params = new URLSearchParams();
  if (chat !== null) params.set("chat", String(chat));
  if (filters) {
    params.set("kind", filters.kind);
    params.set("period", filters.period);
  }
  if (before) {
    params.set("at", String(before.observed_at));
    params.set("before", String(before.commit));
    params.set("ordinal", String(before.ordinal));
    params.set("beforeKind", before.kind);
  }
  const page = await load(changePage, grant, `${accountPath(account)}/changes?${params}`, signal);
  if (page.account !== account || page.chat !== chat ||
      (chat !== null && (page.unseen !== null || page.through_commit !== 0 || page.items.some(item => item.anchor.chat !== chat))))
    throw new Error("Unexpected change feed scope.");
  if (filters && !sameChangeFilters(page.filters, filters)) throw new Error("Unexpected change feed filters.");
  if (before && ((page.next && compareChangeCursor(page.next, before) >= 0) ||
      page.items.some(item => compareChangeCursor(item.cursor, before) >= 0))) throw new Error("Unexpected change feed position.");
  return page;
}

export function writeChangeFeed(grant: BrowserGrant, account: ChatScope["account"],
  command: { kind: "filters"; filters: ChangeFilters } | { kind: "seen"; through: number }, signal: AbortSignal) {
  return request(`${accountPath(account)}/changes/${command.kind}`, {
    method: "PUT", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify(command.kind === "filters" ? command.filters : { through_commit: command.through }),
  });
}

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

export async function resolveTelegramLink(grant: BrowserGrant, account: ChatScope["account"], link: string, signal: AbortSignal,
  chat?: ChatScope["chat"], topic?: number) {
  const target = await load(telegramLinkTarget, grant, `${accountPath(account)}/telegram-message-link`, signal,
    { method: "POST", data: { link, chat, topic } });
  if (chat !== undefined && target.chat !== chat) throw new Error("Unexpected Telegram link scope.");
  return target;
}

export const loadTimeline = (grant: BrowserGrant, scope: ChatScope, page: TimelinePage, signal: AbortSignal, seen?: Anchor, topic?: number) =>
  load(timeline, grant, chatPath(scope), signal, { method: "POST", data: { ...page, seen_through: seen, topic } });

export const loadForum = (grant: BrowserGrant, scope: ChatScope, signal: AbortSignal) =>
  load(forum, grant, `${chatPath(scope)}/topics`, signal);

export const loadHistoryCounts = (grant: BrowserGrant, scope: ChatScope, signal: AbortSignal) =>
  load(historyCounts, grant, `${chatPath(scope)}/history-counts`, signal);

export function loadPeerInformation(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal, message?: number, topic?: number) {
  const query = new URLSearchParams();
  if (message !== undefined) query.set("message", String(message));
  if (topic !== undefined) query.set("topic", String(topic));
  return load(peerInformation, grant, `${chatPath(scope)}/information?${query}`, signal);
}

export function loadGroupProfiles(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal, after: string | null) {
  const query = after === null ? "" : `?after=${encodeURIComponent(after)}`;
  return load(groupProfiles, grant, `${chatPath(scope)}/group-profiles${query}`, signal);
}

export function loadGroupProfileProgress(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal) {
  return load(groupProfileProgress, grant, `${chatPath(scope)}/group-profiles/progress`, signal);
}

export function loadGroupProfileHistory(grant: BrowserGrant, scope: ChatScope, user: string, signal: AbortSignal, before: number | null) {
  const query = before === null ? "" : `?before=${before}`;
  return load(groupProfileHistory, grant, `${chatPath(scope)}/group-profiles/${telegramUserKey.parse(user)}/history${query}`, signal);
}

export async function loadProfilePhotos(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal, message: number | undefined,
  continuation: ProfilePhotoContinuation | null) {
  const query = new URLSearchParams();
  if (message !== undefined) query.set("message", String(message));
  if (continuation) {
    query.set("before", String(continuation.before));
    query.set("snapshot", String(continuation.snapshot));
  }
  const page = await load(profilePhotos, grant, `${chatPath(scope)}/profile-photos?${query}`, signal);
  const descending = page.photos.every((photo, index) => {
    const previous = page.photos[index - 1]?.id ?? continuation?.before;
    return photo.id > 0 && page.snapshot !== null && photo.id <= page.snapshot &&
      (previous === undefined || photo.id < previous) && photo.current === (photo.id === page.snapshot);
  });
  const validCount = page.total >= page.photos.length &&
    (continuation !== null || page.next !== null || page.total === page.photos.length);
  const validNext = page.next === null || (page.next === page.photos.at(-1)?.id && page.total > page.photos.length);
  if (!descending || !validCount || !validNext || (continuation && page.snapshot !== continuation.snapshot))
    throw new Error("Unexpected profile photo page.");
  return page;
}

export async function loadCompressedCopy(grant: BrowserGrant, scope: ChatScope, message: number, revision: number) {
  const response = await request(`${chatPath(scope)}/messages/${message}/media/${revision}/compressed-copy`, { headers: auth(grant) });
  return response.blob();
}

export async function loadMessageInformation(grant: BrowserGrant, scope: ChatScope, message: number, signal: AbortSignal) {
  const details = await load(messageInformation, grant, `${chatPath(scope)}/messages/${message}/information`, signal);
  if (details.anchor.chat !== scope.chat || details.anchor.message !== message) throw new Error("Unexpected message details scope.");
  return details;
}

export const issueArchivedMessageLink = (grant: BrowserGrant, scope: ChatScope, message: number, signal: AbortSignal) =>
  load(issuedMessageLink, grant, `${chatPath(scope)}/messages/${message}/link`, signal, { method: "POST", data: {} });

export const resolveArchivedMessageLink = (grant: BrowserGrant, handle: MessageLinkHandle, signal: AbortSignal) =>
  load(archivedLinkTarget, grant, `${base}/message-links/${handle}`, signal);

export const requestDesktopFileAction = (grant: BrowserGrant, scope: ChatScope, message: number, media: number,
  action: DesktopFileAction, signal: AbortSignal) =>
  load(desktopFileResult, grant, `${chatPath(scope)}/messages/${message}/media/${media}/desktop`, signal,
    { method: "POST", data: { action } });

const originalCheck = z.object({
  state: z.enum(["verified", "missing_object", "volume_unavailable", "integrity_failed", "changed", "unreadable"]),
  length: z.nullable(z.number()), width: z.nullable(z.number()), height: z.nullable(z.number()),
  preview: z.nullable(z.string()),
});
export type OriginalCheck = z.infer<typeof originalCheck>;
export const verifyOriginal = (grant: BrowserGrant, scope: ChatScope, message: number, media: number, signal: AbortSignal) =>
  load(originalCheck, grant, `${chatPath(scope)}/messages/${message}/media/${media}/verify`, signal, { method: "POST", data: {} });

const recoveryOutcome = z.enum(["recovered", "no_additional_details", "unavailable", "source_changed", "edit_unverified"]);
const recoveryReport = z.object({
  job: z.int(),
  status: z.enum(["ready", "running", "retry_scheduled", "waiting", "paused", "needs_attention", "source_unavailable", "complete", "cancelled"]),
  requested: z.int(),
  next_before: z.nullable(z.int()),
  items: z.array(z.object({ message: z.int(), outcome: recoveryOutcome })),
});
const recoveryStatus = z.object({ can_run: z.boolean(), report: z.nullable(recoveryReport) });
export type RecoveryReport = z.infer<typeof recoveryReport>;
export const loadDetailRecovery = (grant: BrowserGrant, scope: ChatScope, signal: AbortSignal) =>
  load(recoveryStatus, grant, `${chatPath(scope)}/detail-recovery`, signal);
export const queueDetailRecovery = (grant: BrowserGrant, scope: ChatScope, before: number | null, signal: AbortSignal) =>
  load(recoveryReport, grant, `${chatPath(scope)}/detail-recovery`, signal, { method: "POST", data: { before } });

export type ReactionCount = z.infer<typeof reactionCount>;
export type ReactionSnapshot = z.infer<typeof reactionSnapshot>;
export type ReactionHistory = z.infer<typeof reactionHistory>;

export function loadReactionHistory(grant: BrowserGrant, account: ChatScope["account"], key: Anchor,
  after: ReactionSnapshot["cursor"] | null, signal: AbortSignal) {
  const search = after ? `?${new URLSearchParams({ batch: String(after.batch), ordinal: String(after.ordinal) })}` : "";
  return load(reactionHistory, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/reaction-history${search}`, signal);
}

const calendar = z.object({ active_days: z.array(z.int()) });
const calendarJump = z.discriminatedUnion("following_day", [
  z.object({ anchor, sent_at: z.int(), following_day: z.literal(true) }),
  z.object({ anchor: z.nullable(anchor), sent_at: z.nullable(z.int()), following_day: z.literal(false) }),
]);
export type CalendarJump = z.infer<typeof calendarJump>;

export function loadCalendar(grant: BrowserGrant, scope: ChatScope, month: string, zone: string, signal: AbortSignal, topic?: number) {
  const query = new URLSearchParams({ month, zone });
  if (topic !== undefined) query.set("topic", String(topic));
  return load(calendar, grant, `${chatPath(scope)}/calendar?${query}`, signal);
}

export function jumpInCalendar(grant: BrowserGrant, scope: ChatScope, day: string | null, zone: string, signal: AbortSignal, topic?: number) {
  const query = new URLSearchParams({ zone });
  if (day !== null) query.set("day", day);
  if (topic !== undefined) query.set("topic", String(topic));
  return load(calendarJump, grant, `${chatPath(scope)}/calendar/jump?${query}`, signal);
}

export function loadSharedMedia(grant: BrowserGrant, scope: ChatScope, category: MediaCategory | null, filter: string,
  after: number | null, signal: AbortSignal, topic?: number) {
  const params = new URLSearchParams();
  if (after !== null) params.set("after", String(after));
  if (category) params.set("category", category);
  if (filter) params.set("filter", filter);
  if (topic !== undefined) params.set("topic", String(topic));
  return load(sharedMedia, grant, `${chatPath(scope)}/media?${params}`, signal);
}

export function loadPins(grant: BrowserGrant, scope: ChatScope, current: boolean, before: number | null, signal: AbortSignal, topic?: number) {
  const query = new URLSearchParams({ current: String(current) });
  if (before !== null) query.set("before", String(before));
  if (topic !== undefined) query.set("topic", String(topic));
  return load(pins, grant, `${chatPath(scope)}/pins?${query}`, signal);
}

export type TranscriptSummary = z.infer<typeof transcriptSummary>;
export type TranscriptRevision = z.infer<typeof transcriptRevision>;
export type TranscriptPage = z.infer<typeof transcriptPage>;
export type TranscriptHit = z.infer<typeof transcriptHit>;

export const loadTranscript = (grant: BrowserGrant, account: ChatScope["account"], key: Anchor, recording: number,
  after: number | null, signal: AbortSignal) => load(transcriptPage, grant,
    `${chatPath({ account, chat: key.chat })}/messages/${key.message}/recordings/${recording}/transcript${after === null ? "" : `?after=${after}`}`,
    signal);

export type HistoryPosition = { after: number } | { around: number } | null;

export function loadHistory(grant: BrowserGrant, account: ChatScope["account"], key: Anchor, position: HistoryPosition, signal: AbortSignal) {
  const query = position === null ? "" : "around" in position ? `?around=${position.around}` : `?after=${position.after}`;
  return loadObservationPage(grant, account, key, `/history${query}`, signal);
}

export function loadRetained(grant: BrowserGrant, account: ChatScope["account"], key: Anchor, observation: number | undefined, signal: AbortSignal) {
  const query = observation === undefined ? "" : `?observation=${observation}`;
  return loadObservationPage(grant, account, key, `/retained${query}`, signal);
}

async function loadObservationPage(grant: BrowserGrant, account: ChatScope["account"], key: Anchor, path: string, signal: AbortSignal) {
  const page = await load(history, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}${path}`, signal);
  if (page.account !== account || keyOf(page.anchor) !== keyOf(key)) throw new Error("Unexpected history scope.");
  return page;
}

export function loadPollHistory(grant: BrowserGrant, account: ChatScope["account"], key: Anchor, cursor: PollHistoryPage["next"], signal: AbortSignal) {
  const search = cursor ? `?batch=${cursor.batch}&ordinal=${cursor.ordinal}` : "";
  return load(pollHistory, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/poll-history${search}`, signal);
}

export const loadPreviousEdit = (grant: BrowserGrant, account: ChatScope["account"], key: Anchor, current: number, signal: AbortSignal) =>
  load(editPreview, grant, `${chatPath({ account, chat: key.chat })}/messages/${key.message}/previous-edit?current=${current}`, signal);

export async function loadChanged(grant: BrowserGrant, scope: ChatScope, kind: "edited" | "deleted", text: string,
  after: ChangeCursor | null, signal: AbortSignal): Promise<ChangedPage> {
  const params = new URLSearchParams({ text });
  if (after) {
    params.set("time", String(after.time));
    params.set("after", String(after.observation));
  }
  const path = `${chatPath(scope)}/${kind}?${params}`;
  if (kind === "edited") {
    const page = await load(editedPage, grant, path, signal);
    return { count: page.count, messages: page.messages.map(row => ({ ...row, time: row.edited_at })),
      next: page.next && { observation: page.next.observation, time: page.next.edited_at } };
  }
  const page = await load(deletedPage, grant, path, signal);
  return { count: page.count, messages: page.messages.map(row => ({ ...row, time: row.observed_at })),
    next: page.next && { observation: page.next.observation, time: page.next.observed_at } };
}

export async function searchArchive(
  grant: BrowserGrant, account: ChatScope["account"], text: string, chat: ChatScope["chat"] | null,
  after: number | null, chatAfter: ChatScope["chat"] | null, signal: AbortSignal, tagScope?: TagScope, transcriptAfter?: number | null,
  topic?: number,
) {
  const result = await load(searchResult, grant, `${accountPath(account)}/search`, signal, {
    method: "POST", data: { text, chat, after, chat_after: chatAfter, tag_scope: tagScope, transcript_after: transcriptAfter, topic },
  });
  if (result.account !== account || chat !== null && (
    result.chats.some(item => item.id !== chat) || result.messages.some(item => item.anchor.chat !== chat) ||
    result.transcripts?.some(item => item.anchor.chat !== chat)))
    throw new Error("Unexpected archive search scope.");
  return result;
}

export const loadPreferences = (grant: BrowserGrant, signal?: AbortSignal) =>
  load(preferences, grant, `${base}/preferences`, signal);

export const savePreference = (grant: BrowserGrant, data: PreferenceChange, signal?: AbortSignal) =>
  load(preferences, grant, `${base}/preferences`, signal, { method: "PUT", data });

export const loadStorage = (grant: BrowserGrant, signal?: AbortSignal, details = false) =>
  load(storage, grant, `${base}/storage${details ? "?details=true" : ""}`, signal);

export function loadStatistics(grant: BrowserGrant, account: ChatScope["account"], chat: ChatScope["chat"] | null,
  refresh: boolean, signal: AbortSignal) {
  const query = new URLSearchParams();
  if (chat !== null) query.set("chat", String(chat));
  if (refresh) query.set("refresh", "true");
  return load(statistics, grant, `${accountPath(account)}/statistics?${query}`, signal);
}

export function keyOf(value: Anchor) { return `${value.chat}:${value.message}`; }

export const loadSqliteRuntime = (grant: BrowserGrant, signal: AbortSignal) =>
  load(sqliteRuntime, grant, `${base}/storage/runtime`, signal);
