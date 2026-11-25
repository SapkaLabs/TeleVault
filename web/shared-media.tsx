import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { MediaList } from "./reader-context";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadSharedMedia, type Anchor, type GalleryItem, type MediaCategory, type SharedMedia } from "./reader-api";
import { readerRequests } from "./reader-requests";

const labels: Record<MediaCategory, string> = { visual: "Photos & videos", audio: "Voice & audio", files: "Documents" };
type GalleryQuery = { category: MediaCategory | null; filter: string };
export type GalleryPosition = GalleryQuery & { depth: number; scroll: number };
type PageAction = "refresh" | "more";
type LoadMedia = (category: MediaCategory | null, after: number | null) => Promise<SharedMedia>;

function appendMediaPage(first: SharedMedia, received: SharedMedia): SharedMedia {
  if (first.category !== received.category) return received;
  const seen = new Set(first.items.map(item => item.media.id));
  return { ...received, next: first.next === received.next ? null : received.next,
    items: [...first.items, ...received.items.filter(item => !seen.has(item.media.id))] };
}

export async function refreshSharedMedia(load: LoadMedia, category: MediaCategory | null, depth: number, allowFallback: boolean) {
  let page = await load(category, null);
  if (allowFallback && category !== null && !page.categories.includes(category)) return load(null, null);
  while (page.next !== null && page.items.length < depth) {
    const size = page.items.length;
    page = appendMediaPage(page, await load(page.category, page.next));
    if (page.items.length === size) break;
  }
  return page;
}

export function ChatMedia({ grant, scope, topic, ready, sequence, lock, open, openRecording, zoom, restore }: {
  grant: BrowserGrant; scope: ChatScope; topic?: number; ready: boolean; sequence?: number; lock: () => void;
  open: (key: Anchor, sourceTopic?: number) => void; openRecording: (key: Anchor, recording: number, sourceTopic?: number) => void;
  zoom: (items: GalleryItem[], selected: number, trigger: HTMLButtonElement) => void;
  restore?: GalleryPosition;
}) {
  const { dateTime } = useDisplayTime();
  const [initial] = useState<GalleryQuery>(() => ({ category: restore?.category ?? null, filter: restore?.filter ?? "" }));
  const [query, setQuery] = useState(initial);
  const [draft, setDraft] = useState(initial.filter);
  const [result, setResult] = useState<{ query: GalleryQuery; page: SharedMedia } | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<PageAction | null>(null);
  const frame = useRef<HTMLDivElement>(null);
  const restored = useRef(false);
  const [requests] = useState(readerRequests);
  const observedSequence = useRef(sequence);
  const loaded = useRef(result);
  const action = useRef<((kind: PageAction) => Promise<void>) | null>(null);
  const page = result?.query === query ? result.page : null;

  useEffect(() => {
    async function read(kind: PageAction) {
      const previous = loaded.current?.query === query ? loaded.current.page : null;
      if (kind === "more" && previous?.next == null) return;
      const signal = requests.tryBegin();
      if (!signal) return;
      const load: LoadMedia = (category, after) => {
        signal.throwIfAborted();
        return loadSharedMedia(grant, scope, category, query.filter, after, signal, topic);
      };
      setLoading(true);
      setError(null);
      try {
        const depth = previous?.items.length ?? (query === initial ? restore?.depth ?? 0 : 0);
        const received = kind === "more" && previous && previous.next !== null
          ? appendMediaPage(previous, await load(previous.category, previous.next))
          : await refreshSharedMedia(load, previous?.category ?? query.category, depth, !query.filter);
        if (signal.aborted) return;
        loaded.current = { query, page: received };
        setResult(loaded.current);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError(kind);
      } finally {
        if (requests.finish(signal)) setLoading(false);
      }
    }

    action.current = read;
    void read("refresh");
    return () => { action.current = null; requests.close(); };
  }, [grant, scope.account, scope.chat, topic, query, initial, restore, lock, requests]);

  useEffect(() => {
    if (observedSequence.current !== sequence) {
      observedSequence.current = sequence;
      requests.queueRefresh();
    }
    if (action.current && requests.takeRefresh()) void action.current("refresh");
  }, [loading, sequence, requests]);

  useLayoutEffect(() => {
    if (!page || !restore || restored.current) return;
    restored.current = true;
    const panel = frame.current?.closest(".reader-context");
    if (panel && query === initial && page.category === restore.category) panel.scrollTop = restore.scroll;
  }, [page, query, initial, restore]);

  const selected = page?.category ?? query.category;
  const items = page?.items ?? [];
  const playbackQueue = selected === "audio" ? items.map(item => item.media) : [];

  return <div ref={frame} data-gallery="true" data-gallery-category={selected ?? undefined} data-gallery-filter={query.filter} data-gallery-depth={items.length}>
    {result && <nav className="media-categories" aria-label="Shared media categories">{result.page.categories.map(value =>
      <button key={value} className="quiet" type="button" aria-pressed={value === selected} onClick={() => {
        if (value === selected) return;
        setDraft("");
        setQuery({ category: value, filter: "" });
      }}>{labels[value]}</button>)}</nav>}
    {selected === "audio" && <form className="media-filter" onSubmit={event => {
      event.preventDefault();
      const filter = draft.trim();
      if (filter !== query.filter) setQuery({ category: "audio", filter });
    }}>
      <label>File name or transcript <input type="search" value={draft} maxLength={128}
        onChange={event => setDraft(event.currentTarget.value)} /></label>
      <button type="submit" className="quiet">Filter audio</button>
    </form>}
    {error && <p role="alert" className="error">Could not load chat media. <button className="quiet" onClick={() => void action.current?.(error)}>Retry media</button></p>}
    {!page && !error && <p role="status">Loading chat media…</p>}
    {page && !items.length && !loading && <p className="note">{query.filter ? "No audio matches this filter."
      : page.categories.length === 0 ? "No media in this conversation." : "No media in this category."}</p>}
    <ul className="shared-media-grid">{items.map(item => <li key={item.media.id} className="media-group">
      {item.deleted_at !== null && <p className="note">Observed deleted {dateTime(item.deleted_at)}</p>}
      <MediaList items={[item.media]} account={scope.account} ready={ready} inline={selected === "visual"} gallery playbackQueue={playbackQueue}
        desktop={page?.local_file_actions ? { grant, lock, scope: { account: scope.account, chat: item.anchor.chat }, message: item.anchor.message } : undefined}
        zoom={(_, trigger) => zoom(items, item.media.id, trigger)} openRoundVideo={() => open(item.anchor, item.topic ?? undefined)} transcripts={{
          grant, lock, anchor: item.anchor, openRecording: recording => openRecording(item.anchor, recording, item.topic ?? undefined),
        }} />
      {item.media.kind !== "round_video" && <button className="quiet" type="button"
        data-route-focus={`gallery-message-${item.media.id}`} onClick={() => open(item.anchor, item.topic ?? undefined)}>Show in chat</button>}
    </li>)}</ul>
    {page?.next != null && <button className="quiet" type="button" aria-disabled={loading} onClick={() => void action.current?.("more")}>Load more</button>}
  </div>;
}
