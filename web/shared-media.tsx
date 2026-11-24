import { useEffect, useState } from "react";
import { MediaList } from "./reader-context";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadSharedMedia, type Anchor, type GalleryItem, type MediaCategory, type SharedMedia } from "./reader-api";

const labels: Record<MediaCategory, string> = { visual: "Photos & videos", audio: "Voice & audio", files: "Documents" };

export function ChatMedia({ grant, scope, ready, sequence, lock, open, openRecording, zoom }: {
  grant: BrowserGrant; scope: ChatScope; ready: boolean; sequence?: number; lock: () => void;
  open: (key: Anchor) => void; openRecording: (key: Anchor, recording: number) => void;
  zoom: (items: GalleryItem[], selected: number, trigger: HTMLButtonElement) => void;
}) {
  const { dateTime } = useDisplayTime();
  const [page, setPage] = useState<SharedMedia | null>(null);
  const [category, setCategory] = useState<MediaCategory | null>(null);
  const [after, setAfter] = useState<number | null>(null);
  const [draft, setDraft] = useState("");
  const [filter, setFilter] = useState("");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);
  const refresh = after === null ? sequence : undefined;

  useEffect(() => {
    const controller = new AbortController();
    setError("");
    setLoading(true);
    void loadSharedMedia(grant, scope, category, filter, after, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setPage(previous => {
        if (!after || !previous || previous.category !== result.category) return result;
        const present = new Set(previous.items.map(item => item.media.id));
        return { ...result, items: [...previous.items, ...result.items.filter(item => !present.has(item.media.id))] };
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not load chat media.");
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false);
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, category, filter, after, refresh, lock, retry]);

  const selected = category ?? page?.category;
  const items = page && page.category === selected ? page.items : [];
  const playbackQueue = selected === "audio" ? items.map(item => item.media) : [];

  return <>
    {page && <nav className="media-categories" aria-label="Shared media categories">{page.categories.map(value =>
      <button key={value} className="quiet" type="button" aria-pressed={value === selected} onClick={() => {
        if (value === selected) return;
        setLoading(true);
        setCategory(value);
        setAfter(null);
        setDraft("");
        setFilter("");
      }}>{labels[value]}</button>)}</nav>}
    {selected === "audio" && <form className="media-filter" onSubmit={event => {
      event.preventDefault();
      setCategory("audio");
      setAfter(null);
      setFilter(draft.trim());
    }}>
      <label>File name or transcript <input type="search" value={draft} maxLength={128}
        onChange={event => setDraft(event.currentTarget.value)} /></label>
      <button type="submit" className="quiet">Filter audio</button>
    </form>}
    {error && <p role="alert" className="error">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry media</button></p>}
    {loading && <p role="status">Loading chat media…</p>}
    {page && !items.length && !loading && <p className="note">{filter ? "No audio matches this filter."
      : page.categories.length === 0 ? "No media in this conversation." : "No media in this category."}</p>}
    <ul className="shared-media-grid">{items.map(item => <li key={item.media.id} className="media-group">
      {item.deleted_at !== null && <p className="note">Observed deleted {dateTime(item.deleted_at)}</p>}
      <MediaList items={[item.media]} account={scope.account} ready={ready} inline={selected === "visual"} gallery playbackQueue={playbackQueue}
        zoom={(_, trigger) => zoom(items, item.media.id, trigger)} transcripts={{
          grant, lock, anchor: item.anchor, openRecording: recording => openRecording(item.anchor, recording),
        }} />
      <button className="quiet" type="button" onClick={() => open(item.anchor)}>Show in chat</button>
    </li>)}</ul>
    {page?.next != null && page.category === selected && <button className="quiet" disabled={loading} onClick={() => {
      if (page.category) setCategory(page.category);
      setAfter(page.next);
    }}>Load more</button>}
  </>;
}
