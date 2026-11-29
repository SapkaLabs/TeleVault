import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { mediaUrl } from "./media";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadHistory, loadRetained, type Anchor, type EmojiAssets, type GalleryItem, type History, type HistoryPosition, type Media } from "./reader-api";
import { useDisplayTime } from "./display-time";
import { plainTextPreview, RichText, type TagLink } from "./rich-text";
import { GalleryThumbnail, InlineMedia, previewSize } from "./inline-media";
import { canOpenLightbox } from "./media-lightbox";
import { audioTrack, useArchiveAudio } from "./archive-audio";
import { useViewerAdministrator } from "./viewer-access";
import { StickerPreview } from "./sticker-preview";
import { MessageCard } from "./message-card";
import { TranscriptDisclosure, type TranscriptAccess } from "./transcripts";
import { readerRequests } from "./reader-requests";
import { VerifyOriginal, type OriginalVerificationAccess } from "./verify-original";
import { DesktopFileControls, type DesktopFileAccess } from "./desktop-file-controls";
import { compareRevisionText } from "./revision-diff";
import { RetainedThumbnail } from "./retained-thumbnail";

const mediaLabels: Record<Media["state"], string> = {
  pending: "Waiting to download",
  downloading: "Downloading",
  waiting: "Waiting for a condition",
  paused: "Paused",
  filtered: "Downloads excluded by chat selection",
  retry_scheduled: "Download retry scheduled",
  failed: "Download failed",
  repair: "Storage fault. The original needs repair.",
  unavailable: "Original was not captured",
  available: "Verified original",
};

const contentLabels: Record<NonNullable<Media["kind"]>, string> = {
  photo: "Photo", video: "Video", animation: "Animation", round_video: "Video message",
  sticker: "Sticker", voice: "Voice message", audio: "Audio", file: "File", other: "Attachment",
};

export function contentLabel(kind: Media["kind"]) {
  return kind ? contentLabels[kind] : "Retained attachment";
}
const conditionLabels: Record<NonNullable<Media["condition"]>, string> = {
  offline: "Waiting for connectivity", telegram: "Waiting for Telegram", storage_pressure: "Waiting for free disk space",
  storage_missing: "Archive volume unavailable", authorization: "Waiting for Telegram authorization",
  historical_bytes: "Earlier bytes unavailable from Telegram", integrity_repair: "Storage integrity needs attention",
  original_missing: "Original missing from the archive volume",
  source_size_limit: "Exceeds the Telegram web-file size limit",
  waiting_for_chat_access: "Waiting for chat access",
  source_revision_unavailable: "This attachment revision is unavailable from Telegram",
  automatic_retries_stopped: "Automatic retries stopped",
  legacy_media_reason_unknown: "Original unavailable. The reason is unknown.",
  ambiguous_media_failure: "Telegram could not confirm the attachment",
  chat_access_unconfirmed: "Checking chat access",
  staged_original_damaged: "The staged file failed verification",
};

export function MediaList({ items, account, ready, empty, inline, gallery, zoom, transcripts, playbackQueue, openRoundVideo, verify, desktop }: {
  items: Media[]; account: ChatScope["account"]; ready: boolean; empty?: string; inline?: boolean; gallery?: boolean;
  zoom?: (item: Media, trigger: HTMLButtonElement) => void; transcripts?: TranscriptAccess; playbackQueue?: Media[];
  openRoundVideo?: () => void; verify?: OriginalVerificationAccess; desktop?: DesktopFileAccess;
}) {
  const [preview, setPreview] = useState<Set<number>>(() => new Set());
  const player = useArchiveAudio();
  const administrator = useViewerAdministrator();
  const { dateTime } = useDisplayTime();
  if (!items.length) return empty ? <p className="note">{empty}</p> : null;
  return <div className="media-list">{items.map(item => {
    const available = item.state === "available" && ready && administrator;
    const retainedThumbnail = !administrator && item.has_thumbnail;
    const source = mediaUrl(account, item.id, true);
    const open = available && item.preview && preview.has(item.id);
    const sticker = item.kind === "sticker" && inline && !gallery;
    const audio = item.kind === "audio" || item.kind === "voice" || item.preview?.startsWith("audio/");
    const visual = Boolean(inline && !audio && (item.preview?.startsWith("image/") || item.preview?.startsWith("video/") ||
      item.kind && ["photo", "video", "animation", "round_video", "sticker"].includes(item.kind)));
    const playable = visual && available && Boolean(item.preview) && !gallery && !sticker;
    const openLightbox = canOpenLightbox(item) ? zoom : undefined;
    const round = item.kind === "round_video";
    const roundSource = gallery && round ? openRoundVideo : undefined;
    const kind = contentLabel(item.kind);
    const label = item.name ?? kind;
    return <div key={item.id} className="media-item" data-state={item.state}>
      {sticker && available && <StickerPreview item={item} label={label} source={source} />}
      {playable && <InlineMedia item={item} label={label} source={source} />}
      {roundSource ? <button type="button" className="quiet gallery-round-source" data-route-focus={`gallery-message-${item.id}`}
        aria-label={`Show ${label} in chat`} onClick={roundSource}>
        {available ? <GalleryThumbnail item={item} source={source} label={label} />
          : !retainedThumbnail && <span className="media-placeholder">{label}</span>}
        <span>Show in chat</span>
      </button> : !retainedThumbnail && visual && !playable && (!sticker || !available) && (gallery && available
        ? <GalleryThumbnail item={item} source={source} label={label} /> : <div className={gallery ? "media-placeholder" : "inline-media media-placeholder"}
          data-round={round} style={gallery ? undefined : { aspectRatio: round ? 1 : previewSize(item.width, item.height).ratio }}>
          <span>{label}</span>
        </div>)}
      {retainedThumbnail && <RetainedThumbnail account={account} media={item.id} label={label} />}
      {!playable && <span className="media-name">{label}</span>}
      <span className="note">{item.name && `${kind} · `}{item.condition ? conditionLabels[item.condition] : mediaLabels[item.state]}
        {item.condition && item.download_assessment_at != null && ` · Assessed ${dateTime(item.download_assessment_at)}`}
        {item.state === "available" && (!administrator ? " · Original downloads disabled" : !ready && " · Preview and download unavailable in this tab")}
        {item.length != null && ` · ${item.length.toLocaleString()} bytes`}
        {gallery && item.width != null && item.height != null && ` · ${item.width} × ${item.height}`}
        {gallery && item.duration_seconds != null && ` · ${Math.round(item.duration_seconds)} sec`}</span>
      {available && <a href={mediaUrl(account, item.id)}>Save original</a>}
      {administrator && audio && <button type="button" className="quiet" aria-label={`Play ${label}`}
        disabled={!available || !audioTrack(item) || player?.account !== account}
        onClick={() => player?.play(playbackQueue ?? items, item.id)}>Play audio</button>}
      {available && openLightbox && <button className="quiet" data-route-focus={gallery ? `gallery-preview-${item.id}` : undefined}
        onClick={event => openLightbox(item, event.currentTarget)}>Open full preview</button>}
      {!sticker && !audio && !roundSource && !openLightbox && !playable && available && item.preview && <button className="quiet" aria-expanded={Boolean(open)} onClick={() => {
        setPreview(current => {
          const next = new Set(current);
          if (next.has(item.id)) next.delete(item.id);
          else next.add(item.id);
          return next;
        });
      }}>{open ? "Hide preview" : "Preview original"}</button>}
      {open && item.preview?.startsWith("image/") && <img src={source} alt={item.name ?? "Retained original"} className="original-preview" />}
      {open && item.preview?.startsWith("video/") && <video src={source} controls preload="metadata" className="original-preview" />}
      {administrator && verify && item.has_retained_original && <VerifyOriginal key={`${verify.scope.account}:${verify.scope.chat}:${verify.message}`}
        access={verify} media={item.id} label={label} />}
      {administrator && desktop && item.state === "available" && <details className="local-file-actions">
        <summary aria-label={`Local file actions for ${label}`}>Local file actions</summary>
        <DesktopFileControls access={desktop} media={item} />
      </details>}
      {transcripts && item.transcript && <TranscriptDisclosure access={transcripts} account={account} recording={item.id} summary={item.transcript} />}
    </div>;
  })}</div>;
}
const provenance = {
  live: "Live capture",
  backfill: "Earlier history capture",
  reconciliation: "Coverage check",
  legacy: "Initial archive",
};

type Revision = History["revisions"][number];
type OpenRevisionPreview = (item: Revision, media: Media, trigger: HTMLButtonElement) => void;

export function retainedPreviewItems(anchor: Anchor, item: Revision, deletedAt: number | null): GalleryItem[] {
  return item.media.map(media => ({
    anchor, media, sender: item.sender, caption: item.text, entities: item.entities, sent_at: item.sent_at,
    deleted_at: item.deleted ? item.seen_at ?? deletedAt : deletedAt,
  }));
}

export function capturedChanges(earlier: Revision, later: Revision) {
  return {
    text: earlier.text !== later.text,
    formatting: earlier.text === later.text && JSON.stringify(earlier.entities ?? []) !== JSON.stringify(later.entities ?? []),
    media: earlier.media_signature !== later.media_signature,
  };
}

function RevisionBody({ item, account, mediaReady, tagLink, assets, preview, verify, desktop }: {
  item: Revision; account: ChatScope["account"]; mediaReady: boolean; tagLink?: TagLink; assets?: EmojiAssets | null;
  preview?: OpenRevisionPreview; verify?: OriginalVerificationAccess; desktop?: DesktopFileAccess;
}) {
  return <>
    {item.detail?.kind !== "service" && item.text && <RichText text={item.text} entities={item.entities} tagLink={tagLink}
      emoji={{ account, assets, ready: mediaReady, still: true }} />}
    {item.detail && <MessageCard detail={item.detail} observed={item.seen_at} media={item.media} account={account} ready={mediaReady} />}
    <MediaList items={item.media} account={account} ready={mediaReady} verify={verify} desktop={desktop}
      zoom={preview && ((media, trigger) => preview(item, media, trigger))} />
    {!item.text && !item.detail && !item.media.length && <p className="note">No content in this observation.</p>}
  </>;
}

export function RevisionComparison({ earlier, later, account, mediaReady, tagLink, assets, preview, verify, desktop }: {
  earlier: Revision; later: Revision; account: ChatScope["account"]; mediaReady: boolean; tagLink?: TagLink; assets?: EmojiAssets | null;
  preview?: OpenRevisionPreview; verify?: OriginalVerificationAccess; desktop?: DesktopFileAccess;
}) {
  const { dateTime } = useDisplayTime();
  const changes = capturedChanges(earlier, later);
  const diff = changes.text ? compareRevisionText(plainTextPreview(earlier.text ?? "", earlier.entities),
    plainTextPreview(later.text ?? "", later.entities)) : null;
  const Removed = diff?.exact ? "del" : "mark";
  const Added = diff?.exact ? "ins" : "mark";
  return <div className="revision-comparison">
    <section aria-label="Earlier captured version">
      <h3>Earlier capture</h3>
      <p className="note">{dateTime(earlier.seen_at)}</p>
      <RevisionBody item={earlier} account={account} mediaReady={mediaReady} tagLink={tagLink} assets={assets}
        preview={preview} verify={verify} desktop={desktop} />
      {diff?.earlier.some(part => part.changed) && <div className="revision-diff">
        <strong>{diff.exact ? "Removed text" : "Earlier text in changed region"}</strong>
        <p>{diff.earlier.map((part, index) => part.changed
          ? <Removed key={index}>{part.text}</Removed> : part.text)}</p></div>}
    </section>
    <section aria-label="Later captured version">
      <h3>Later capture</h3>
      <p className="note">{dateTime(later.seen_at)}</p>
      <RevisionBody item={later} account={account} mediaReady={mediaReady} tagLink={tagLink} assets={assets}
        preview={preview} verify={verify} desktop={desktop} />
      {diff?.later.some(part => part.changed) && <div className="revision-diff">
        <strong>{diff.exact ? "Added text" : "Later text in changed region"}</strong>
        <p>{diff.later.map((part, index) => part.changed
          ? <Added key={index}>{part.text}</Added> : part.text)}</p></div>}
    </section>
  </div>;
}

type HistoryAction = "refresh" | "more";

function appendObservationPage(current: History, page: History): History {
  const rows = new Map(current.revisions.map(item => [item.id, item]));
  for (const item of page.revisions) rows.set(item.id, item);
  return { ...page, has_earlier: current.has_earlier,
    next: page.next !== null && current.next !== null && page.next > current.next ? page.next : null,
    emoji: { ...current.emoji, ...page.emoji }, revisions: [...rows.values()] };
}

export async function refreshObservationHistory(load: (position: HistoryPosition) => Promise<History>, start: HistoryPosition, depth: number) {
  let page = await load(start);
  while (page.next !== null && page.revisions.length < depth) {
    const count = page.revisions.length;
    page = appendObservationPage(page, await load({ after: page.next }));
    if (page.revisions.length === count) break;
  }
  return page;
}

export function ObservationHistory({ grant, account, anchor, highlighted, latestContent, mediaReady, lock, sequence, tagLink,
  zoom, deletionObservedAt }: {
  grant: BrowserGrant; account: ChatScope["account"]; anchor: Anchor; highlighted?: number; latestContent?: boolean;
  mediaReady: boolean; lock: () => void; sequence?: number; tagLink?: TagLink;
  zoom?: (items: GalleryItem[], selected: number, trigger: HTMLButtonElement) => void;
  deletionObservedAt?: number | null;
}) {
  const { dateTime } = useDisplayTime();
  const [result, setResult] = useState<{ around: number | null; page: History } | null>(null);
  const [fromBeginning, setFromBeginning] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<HistoryAction | null>(null);
  const [comparison, setComparison] = useState<number | null>(null);
  const [requests] = useState(readerRequests);
  const observedSequence = useRef(sequence);
  const loaded = useRef(result);
  const action = useRef<((kind: HistoryAction) => Promise<void>) | null>(null);
  const list = useRef<HTMLOListElement>(null);
  const selected = useRef<HTMLLIElement>(null);
  const positioned = useRef<number | null>(null);
  const around = latestContent || fromBeginning ? null : highlighted ?? null;
  const history = result?.around === around ? result.page : null;

  useEffect(() => {
    async function read(kind: HistoryAction) {
      const previous = loaded.current?.around === around ? loaded.current.page : null;
      if (kind === "more" && previous?.next == null) return;
      const signal = requests.tryBegin();
      if (!signal) return;
      const load = (position: HistoryPosition) => {
        signal.throwIfAborted();
        return loadHistory(grant, account, anchor, position, signal);
      };
      setBusy(true);
      setError(null);
      try {
        const page = latestContent ? await loadRetained(grant, account, anchor, highlighted, signal)
          : kind === "more" && previous?.next != null ? appendObservationPage(previous, await load({ after: previous.next }))
            : await refreshObservationHistory(load, around === null ? null : { around }, previous?.revisions.length ?? 0);
        if (signal.aborted) return;
        loaded.current = { around, page };
        setResult(loaded.current);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError(kind);
      } finally {
        if (requests.finish(signal)) {
          if (requests.takeRefresh()) void read("refresh");
          else setBusy(false);
        }
      }
    }

    action.current = read;
    void read("refresh");
    return () => { action.current = null; requests.close(); };
  }, [grant, account, anchor.chat, anchor.message, around, highlighted, latestContent, lock, requests]);

  useEffect(() => {
    if (observedSequence.current !== sequence) {
      observedSequence.current = sequence;
      requests.queueRefresh();
    }
    if (action.current && requests.takeRefresh()) void action.current("refresh");
  }, [sequence, requests]);

  useLayoutEffect(() => {
    const row = selected.current;
    if (around === null || positioned.current === around || !row) return;
    positioned.current = around;
    if (row.closest(".reader-context")?.querySelector("h2") === document.activeElement) row.focus({ preventScroll: true });
    row.scrollIntoView({ block: "nearest" });
  }, [around, history]);

  const previous = new Map<number, Revision>();
  let preceding: Revision | undefined;
  for (const item of history?.revisions ?? []) {
    if (item.deleted || item.resolution !== "confirmed") continue;
    if (preceding) previous.set(item.id, preceding);
    preceding = item;
  }

  const deletedAt = deletionObservedAt === undefined
    ? history?.revisions.find(item => item.id === history.current_observation && item.deleted)?.seen_at ?? null
    : deletionObservedAt;
  const preview: OpenRevisionPreview | undefined = zoom && ((item, media, trigger) =>
    zoom(retainedPreviewItems(anchor, item, deletedAt), media.id, trigger));
  const verify: OriginalVerificationAccess | undefined = history?.can_verify_original ? {
    grant, scope: { account, chat: anchor.chat }, message: anchor.message, lock,
    onChecked() {
      requests.queueRefresh();
      if (action.current && requests.takeRefresh()) void action.current("refresh");
    },
  } : undefined;
  const desktop = history?.local_file_actions ? { grant, lock, scope: { account, chat: anchor.chat }, message: anchor.message } : undefined;

  return <>
    {error && <p className="error" role="alert">Could not load captured history. <button className="quiet" type="button"
      onClick={() => void action.current?.(error)}>Retry history</button></p>}
    {!history && !error && <p role="status">Loading captured history…</p>}
    {history?.revisions.length === 0 && <p className="note">No retained content is available.</p>}
    {history && !latestContent && <p className="note history-coverage">
      {history.first_seen_edited && "This message was already edited when first captured. "}
      Only captured observations appear here. Earlier or intermediate changes may be missing.
    </p>}
    {history?.has_earlier && <button className="quiet" type="button" onClick={() => {
      list.current?.focus();
      setComparison(null);
      setFromBeginning(true);
    }}>
      Show history from the beginning
    </button>}
    <ol ref={list} className="revision-list" tabIndex={-1} aria-busy={busy}
      aria-label={latestContent ? "Latest retained content" : "Captured observations"}>
      {history?.revisions.map(item => {
        const earlier = previous.get(item.id);
        const changes = earlier && capturedChanges(earlier, item);
        const comparing = comparison === item.id && earlier;
        const chosen = highlighted === item.id;
        return <li key={item.id} data-highlight={chosen} ref={chosen ? selected : undefined} tabIndex={chosen ? -1 : undefined}>
        <p><strong>{item.deleted ? "Deleted in Telegram" : provenance[item.provenance]}</strong>
          {history.current_observation === item.id && " · Current archived state"}
          {item.resolution === "unresolved" && " · Order uncertain"}
          {item.resolution === "historical" && " · Historical observation"}
          {highlighted === item.id && " · Selected observation"}</p>
        <p className="note">{item.sender ?? "Unknown sender"} · Source {dateTime(item.sent_at)}</p>
        {item.edited_at !== null && <p className="note">Edited {dateTime(item.edited_at)}</p>}
        <p className="note">Observed {dateTime(item.seen_at)}</p>
        {changes && (changes.text || changes.formatting || changes.media) && <p className="note">{[
          changes.text && "Text changed", changes.formatting && "Formatting changed", changes.media && "Attachments changed",
        ].filter(Boolean).join(" · ")}</p>}
        {earlier && <button className="quiet" aria-expanded={Boolean(comparing)}
          onClick={() => setComparison(value => value === item.id ? null : item.id)}>
          {comparing ? "Close comparison" : "Compare with earlier capture"}
        </button>}
        {comparing
          ? <RevisionComparison earlier={comparing} later={item} account={account} mediaReady={mediaReady} tagLink={tagLink}
            assets={history.emoji} preview={preview} verify={verify} desktop={desktop} />
          : <RevisionBody item={item} account={account} mediaReady={mediaReady} tagLink={tagLink} assets={history.emoji}
            preview={preview} verify={verify} desktop={desktop} />}
      </li>; })}
    </ol>
    {history?.next != null && <button className="quiet" type="button" aria-disabled={busy}
      onClick={() => void action.current?.("more")}>More observations</button>}
  </>;
}
