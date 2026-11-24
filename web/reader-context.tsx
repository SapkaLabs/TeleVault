import { useEffect, useState } from "react";
import { mediaUrl } from "./media";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadHistory, loadRetained, loadSharedMedia, type Anchor, type History, type Media, type SharedMedia } from "./reader-api";
import { useDisplayTime } from "./display-time";
import { RichText } from "./rich-text";

const mediaLabels: Record<Media["state"], string> = {
  pending: "Waiting to download",
  downloading: "Downloading",
  waiting: "Waiting for a condition",
  paused: "Paused",
  repair: "Needs attention",
  unavailable: "Original unavailable",
  available: "Verified original",
};

export function MediaList({ items, account, ready, empty }: {
  items: Media[]; account: ChatScope["account"]; ready: boolean; empty?: string;
}) {
  const [preview, setPreview] = useState<Set<number>>(() => new Set());
  if (!items.length) return empty ? <p className="note">{empty}</p> : null;
  return <div className="media-list">{items.map(item => {
    const available = item.state === "available" && ready;
    const source = mediaUrl(account, item.id, true);
    const open = available && item.preview && preview.has(item.id);
    return <div key={item.id} className="media-item">
      <span className="media-name">{item.name ?? "Retained attachment"}</span>
      <span className="note">{mediaLabels[item.state]}</span>
      {available && <a href={mediaUrl(account, item.id)}>Save original</a>}
      {available && item.preview && <button className="quiet" aria-expanded={Boolean(open)} onClick={() => {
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
    </div>;
  })}</div>;
}

const provenance = {
  live: "Live capture",
  backfill: "Earlier history capture",
  reconciliation: "Coverage check",
  legacy: "Initial archive",
};

export function ObservationHistory({ grant, account, anchor, highlighted, latestContent, mediaReady, lock, sequence }: {
  grant: BrowserGrant; account: ChatScope["account"]; anchor: Anchor; highlighted?: number; latestContent?: boolean;
  mediaReady: boolean; lock: () => void; sequence?: number;
}) {
  const { dateTime } = useDisplayTime();
  const [history, setHistory] = useState<History | null>(null);
  const [after, setAfter] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      setError("");
      const page = latestContent
        ? await loadRetained(grant, account, anchor, highlighted, controller.signal)
        : await loadHistory(grant, account, anchor, after, controller.signal);
      if (!controller.signal.aborted) setHistory(current => current && after !== null
        ? { ...page, revisions: [...current.revisions.filter(row => !page.revisions.some(item => item.id === row.id)), ...page.revisions] }
        : page);
    })().catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not load captured history.");
    });
    return () => controller.abort();
  }, [grant, account, anchor.chat, anchor.message, highlighted, latestContent, lock, sequence, after, retry]);

  return <>
    {error && <p className="error" role="alert">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry history</button></p>}
    {!history && !error && <p role="status">Loading captured history…</p>}
    {history?.revisions.length === 0 && <p className="note">No retained content is available.</p>}
    <ol className="revision-list" aria-label={latestContent ? "Latest retained content" : "Captured observations"}>
      {history?.revisions.map(item => <li key={item.id} data-highlight={highlighted === item.id}>
        <p><strong>{item.deleted ? "Deleted in Telegram" : provenance[item.provenance]}</strong>
          {item.resolution === "unresolved" && " · Order uncertain"}
          {item.resolution === "historical" && " · Historical observation"}
          {highlighted === item.id && " · Search match"}</p>
        <p className="note">{item.sender ?? "Unknown sender"} · Source {dateTime(item.sent_at)}</p>
        {item.edited_at !== null && <p className="note">Edited {dateTime(item.edited_at)}</p>}
        <p className="note">Observed {dateTime(item.seen_at)}</p>
        {item.text && <RichText text={item.text} entities={item.entities} />}
        <MediaList items={item.media} account={account} ready={mediaReady} />
      </li>)}
    </ol>
    {history?.next != null && <button className="quiet" onClick={() => setAfter(history.next)}>More observations</button>}
  </>;
}

export function ChatMedia({ grant, scope, ready, sequence, lock, open }: {
  grant: BrowserGrant; scope: ChatScope; ready: boolean; sequence?: number; lock: () => void; open: (key: Anchor) => void;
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
      <MediaList items={group.media} account={scope.account} ready={ready} />
    </div>)}
    {after !== null && <button className="quiet" onClick={() => setAfter(null)}>Newest media</button>}
    {page?.next != null && <button className="quiet" onClick={() => setAfter(page.next)}>Earlier media</button>}
  </>;
}
