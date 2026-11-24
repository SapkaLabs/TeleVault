import { useEffect, useState } from "react";
import { mediaUrl } from "./media";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadHistory, loadRetained, loadSharedMedia, type Anchor, type History, type Media, type SharedMedia } from "./reader-api";
import { useDisplayTime } from "./display-time";
import { RichText, type TagLink } from "./rich-text";
import { InlineMedia } from "./inline-media";
import { MessageCard } from "./message-card";
import { TranscriptDisclosure, type TranscriptAccess } from "./transcripts";

const mediaLabels: Record<Media["state"], string> = {
  pending: "Waiting to download",
  downloading: "Downloading",
  waiting: "Waiting for a condition",
  paused: "Paused",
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
};

export function MediaList({ items, account, ready, empty, inline, transcripts }: {
  items: Media[]; account: ChatScope["account"]; ready: boolean; empty?: string; inline?: boolean; transcripts?: TranscriptAccess;
}) {
  const [preview, setPreview] = useState<Set<number>>(() => new Set());
  if (!items.length) return empty ? <p className="note">{empty}</p> : null;
  return <div className="media-list">{items.map(item => {
    const available = item.state === "available" && ready;
    const source = mediaUrl(account, item.id, true);
    const open = available && item.preview && preview.has(item.id);
    const visual = Boolean(inline && (item.preview?.startsWith("image/") || item.preview === "video/mp4" ||
      item.kind && ["photo", "video", "animation", "round_video", "sticker"].includes(item.kind)));
    const playable = visual && available && Boolean(item.preview);
    const label = item.name ?? contentLabel(item.kind);
    return <div key={item.id} className="media-item" data-state={item.state}>
      {playable && <InlineMedia item={item} label={label} source={source} />}
      {visual && !playable && <div className="media-placeholder"><span>{label}</span></div>}
      {!playable && <span className="media-name">{label}</span>}
      <span className="note">{item.condition ? conditionLabels[item.condition] : mediaLabels[item.state]}
        {item.length != null && ` · ${item.length.toLocaleString()} bytes`}</span>
      {available && <a href={mediaUrl(account, item.id)}>Save original</a>}
      {!playable && available && item.preview && <button className="quiet" aria-expanded={Boolean(open)} onClick={() => {
        setPreview(current => {
          const next = new Set(current);
          if (next.has(item.id)) next.delete(item.id);
          else next.add(item.id);
          return next;
        });
      }}>{open ? "Hide preview" : "Preview original"}</button>}
      {open && item.preview?.startsWith("image/") && <img src={source} alt={item.name ?? "Retained original"} className="original-preview" />}
      {open && item.preview?.startsWith("audio/") && <audio src={source} controls preload="metadata" className="original-preview" />}
      {open && item.preview === "video/mp4" && <video src={source} controls preload="metadata" className="original-preview" />}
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

export function capturedChanges(earlier: Revision, later: Revision) {
  return {
    text: earlier.text !== later.text,
    formatting: earlier.text === later.text && JSON.stringify(earlier.entities ?? []) !== JSON.stringify(later.entities ?? []),
    media: earlier.media_signature !== later.media_signature,
  };
}

function changedText(oldText: string, newText: string) {
  const earlier = oldText.split(/(\s+)/);
  const later = newText.split(/(\s+)/);
  const limit = Math.min(earlier.length, later.length);
  let prefix = 0;
  while (prefix < limit && earlier[prefix] === later[prefix]) prefix++;
  let suffix = 0;
  while (suffix < limit - prefix && earlier[earlier.length - suffix - 1] === later[later.length - suffix - 1]) suffix++;
  return {
    before: earlier.slice(0, prefix).join(""),
    removed: earlier.slice(prefix, earlier.length - suffix).join(""),
    added: later.slice(prefix, later.length - suffix).join(""),
    after: suffix === 0 ? "" : later.slice(-suffix).join(""),
  };
}

function RevisionBody({ item, account, mediaReady, tagLink }: {
  item: Revision; account: ChatScope["account"]; mediaReady: boolean; tagLink?: TagLink;
}) {
  return <>
    {item.detail?.kind !== "service" && item.text && <RichText text={item.text} entities={item.entities} tagLink={tagLink} />}
    {item.detail && <MessageCard detail={item.detail} observed={item.seen_at} media={item.media} account={account} ready={mediaReady} />}
    <MediaList items={item.media} account={account} ready={mediaReady} />
    {!item.text && !item.detail && !item.media.length && <p className="note">No content in this observation.</p>}
  </>;
}

export function RevisionComparison({ earlier, later, account, mediaReady, tagLink }: {
  earlier: Revision; later: Revision; account: ChatScope["account"]; mediaReady: boolean; tagLink?: TagLink;
}) {
  const { dateTime } = useDisplayTime();
  const changes = capturedChanges(earlier, later);
  const diff = changes.text ? changedText(earlier.text ?? "", later.text ?? "") : null;
  return <div className="revision-comparison">
    <section aria-label="Earlier captured version">
      <h3>Earlier capture</h3>
      <p className="note">{dateTime(earlier.seen_at)}</p>
      <RevisionBody item={earlier} account={account} mediaReady={mediaReady} tagLink={tagLink} />
      {diff?.removed && <div className="revision-diff"><strong>Removed text</strong>
        <p>{diff.before}<del>{diff.removed}</del>{diff.after}</p></div>}
    </section>
    <section aria-label="Later captured version">
      <h3>Later capture</h3>
      <p className="note">{dateTime(later.seen_at)}</p>
      <RevisionBody item={later} account={account} mediaReady={mediaReady} tagLink={tagLink} />
      {diff?.added && <div className="revision-diff"><strong>Added text</strong>
        <p>{diff.before}<ins>{diff.added}</ins>{diff.after}</p></div>}
    </section>
  </div>;
}

export function ObservationHistory({ grant, account, anchor, highlighted, startAt, latestContent, mediaReady, lock, sequence, tagLink }: {
  grant: BrowserGrant; account: ChatScope["account"]; anchor: Anchor; highlighted?: number; latestContent?: boolean;
  startAt?: number; mediaReady: boolean; lock: () => void; sequence?: number; tagLink?: TagLink;
}) {
  const { dateTime } = useDisplayTime();
  const [history, setHistory] = useState<History | null>(null);
  const [start, setStart] = useState(startAt !== undefined && startAt > 1 ? startAt - 1 : null);
  const [after, setAfter] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);
  const [comparison, setComparison] = useState<number | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      setError("");
      const page = latestContent
        ? await loadRetained(grant, account, anchor, highlighted, controller.signal)
        : await loadHistory(grant, account, anchor, after ?? start, controller.signal);
      if (!controller.signal.aborted) setHistory(current => current && after !== null
        ? { ...page, revisions: [...current.revisions.filter(row => !page.revisions.some(item => item.id === row.id)), ...page.revisions] }
        : page);
    })().catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not load captured history.");
    });
    return () => controller.abort();
  }, [grant, account, anchor.chat, anchor.message, highlighted, latestContent, lock, sequence, start, after, retry]);

  const previous = new Map<number, Revision>();
  let preceding: Revision | undefined;
  for (const item of history?.revisions ?? []) {
    if (item.deleted || item.resolution !== "confirmed") continue;
    if (preceding) previous.set(item.id, preceding);
    preceding = item;
  }

  return <>
    {error && <p className="error" role="alert">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry history</button></p>}
    {!history && !error && <p role="status">Loading captured history…</p>}
    {history?.revisions.length === 0 && <p className="note">No retained content is available.</p>}
    {history && !latestContent && <p className="note history-coverage">
      {history.first_seen_edited && "This message was already edited when first captured. "}
      Only captured observations appear here. Earlier or intermediate changes may be missing.
    </p>}
    {start !== null && <button className="quiet" type="button" onClick={() => { setStart(null); setAfter(null); }}>
      Show history from the beginning
    </button>}
    <ol className="revision-list" aria-label={latestContent ? "Latest retained content" : "Captured observations"}>
      {history?.revisions.map(item => {
        const earlier = previous.get(item.id);
        const changes = earlier && capturedChanges(earlier, item);
        const comparing = comparison === item.id && earlier;
        return <li key={item.id} data-highlight={highlighted === item.id}>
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
          ? <RevisionComparison earlier={comparing} later={item} account={account} mediaReady={mediaReady} tagLink={tagLink} />
          : <RevisionBody item={item} account={account} mediaReady={mediaReady} tagLink={tagLink} />}
      </li>; })}
    </ol>
    {history?.next != null && <button className="quiet" onClick={() => setAfter(history.next)}>More observations</button>}
  </>;
}

export function ChatMedia({ grant, scope, ready, sequence, lock, open, openRecording }: {
  grant: BrowserGrant; scope: ChatScope; ready: boolean; sequence?: number; lock: () => void; open: (key: Anchor) => void;
  openRecording: (key: Anchor, recording: number) => void;
}) {
  const [page, setPage] = useState<SharedMedia | null>(null);
  const [after, setAfter] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setError("");
    void loadSharedMedia(grant, scope, after, controller.signal).then(result => {
      if (!controller.signal.aborted) setPage(result);
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not load chat media.");
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, after, sequence, retry, lock]);

  return <>
    {error && <p role="alert" className="error">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry media</button></p>}
    {!page && !error && <p role="status">Loading chat media…</p>}
    {page?.groups.length === 0 && <p className="note">No media in this conversation.</p>}
    {page?.groups.map(group => <div key={group.observation} className="media-group">
      <button className="quiet" onClick={() => open(group.anchor)}>Go to message</button>
      <MediaList items={group.media} account={scope.account} ready={ready} transcripts={{
        grant, lock, anchor: group.anchor, openRecording: recording => openRecording(group.anchor, recording),
      }} />
    </div>)}
    {after !== null && <button className="quiet" onClick={() => setAfter(null)}>Newest media</button>}
    {page?.next != null && <button className="quiet" onClick={() => setAfter(page.next)}>Earlier media</button>}
  </>;
}
