import { useEffect, useRef, useState } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadPins, type Anchor, type Pin, type PinPage } from "./reader-api";
import { contentLabel } from "./reader-context";
import { ReaderSettingsDialog } from "./reader-settings";
import { readerRequests } from "./reader-requests";

type Props = {
  grant: BrowserGrant; scope: ChatScope; topic?: number; revision?: number; lock: () => void;
  jump: (anchor: Anchor, sourceTopic?: number) => void;
};
type PageAction = "refresh" | "more";

function appendPinPage(previous: PinPage, page: PinPage): PinPage {
  const existing = new Set(previous.pins.map(pin => pin.id));
  return {
    ...page, next: page.next === previous.next ? null : page.next,
    pins: [...previous.pins, ...page.pins.filter(pin => !existing.has(pin.id))],
  };
}

export async function refreshPinPages(load: (before: number | null) => Promise<PinPage>, depth: number) {
  let page = await load(null);
  while (page.next !== null && page.pins.length < depth) {
    const count = page.pins.length;
    page = appendPinPage(page, await load(page.next));
    if (page.pins.length === count) break;
  }
  return page;
}

function usePinPages({ grant, scope, topic, revision, lock }: Props, current: boolean) {
  const [page, setPage] = useState<PinPage | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<PageAction | null>(null);
  const [requests] = useState(readerRequests);
  const observedRevision = useRef(revision);
  const loaded = useRef<PinPage | null>(null);
  const action = useRef<((kind: PageAction) => Promise<PinPage | undefined>) | null>(null);

  useEffect(() => {
    async function read(kind: PageAction) {
      const previous = loaded.current;
      if (kind === "more" && previous?.next == null) return;
      const signal = requests.tryBegin();
      if (!signal) return;
      const load = (before: number | null) => {
        signal.throwIfAborted();
        return loadPins(grant, scope, current, before, signal, topic);
      };
      setLoading(true);
      setError(null);
      try {
        const result = kind === "more" && previous && previous.next !== null
          ? appendPinPage(previous, await load(previous.next))
          : await refreshPinPages(load, previous?.pins.length ?? 0);
        if (signal.aborted) return;
        loaded.current = result;
        setPage(result);
        return result;
      } catch (failure: unknown) {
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
  }, [grant, scope.account, scope.chat, topic, lock, current, requests]);

  useEffect(() => {
    if (observedRevision.current !== revision) {
      observedRevision.current = revision;
      requests.queueRefresh();
    }
    if (action.current && requests.takeRefresh()) void action.current("refresh");
  }, [revision, loading, requests]);

  return { page, loading, error, retry: () => { if (error) void action.current?.(error); }, more: () => action.current?.("more") };
}

export function pinLabel(pin: Pin) {
  return pin.preview?.trim() || (pin.media_kind ? contentLabel(pin.media_kind)
    : pin.available ? "Pinned message" : "Message not captured");
}

export function movePin(current: number, by: -1 | 1, loaded: number, hasNext: boolean) {
  if (loaded === 0) return { index: 0, load: false };
  const next = current + by;
  return hasNext && next === loaded ? { index: next, load: true }
    : { index: (next + loaded) % loaded, load: false };
}

export function selectedPinIndex(pins: readonly Pick<Pin, "id">[], selected: number | null) {
  return selected === null ? 0 : Math.max(0, pins.findIndex(pin => pin.id === selected));
}

export function PinStrip(props: Props) {
  const { page, error, retry, loading, more } = usePinPages(props, true);
  const [selected, setSelected] = useState<number | null>(null);
  const [open, setOpen] = useState(false);
  const listTrigger = useRef<HTMLButtonElement>(null);
  if (!page?.total && !error && !open) return null;
  const index = selectedPinIndex(page?.pins ?? [], selected);
  const pin = page?.pins[index];
  const current = page?.current ?? 0;
  function move(by: -1 | 1) {
    if (loading || !page || !pin) return;
    const next = movePin(index, by, page.pins.length, page.next !== null);
    if (!next.load) { setSelected(page.pins[next.index]?.id ?? null); return; }
    void more()?.then(updated => {
      const previous = updated?.pins.findIndex(item => item.id === pin.id) ?? -1;
      const older = previous < 0 ? undefined : updated?.pins[previous + 1];
      if (older) setSelected(older.id);
    });
  }
  return <section className="pin-strip" aria-label="Captured pins">
    {pin && <button type="button" className="pin-preview" disabled={!pin.available}
      data-route-focus="pinned-message" onClick={() => props.jump(pin.anchor, pin.topic ?? undefined)}>
      <strong>{current > 1 ? `Pinned message ${index + 1} of ${current}` : "Pinned message"}</strong>
      <span>{pinLabel(pin)}</span>
    </button>}
    {!pin && Boolean(page?.total) && <span className="note">Previously pinned messages</span>}
    {current > 1 && <>
      <button type="button" className="quiet" aria-disabled={loading} aria-label="Previous pinned message" onClick={() => move(-1)}>‹</button>
      <button type="button" className="quiet" aria-disabled={loading} aria-label="Next pinned message" onClick={() => move(1)}>›</button>
    </>}
    {Boolean(page?.total) && <button type="button" className="quiet" data-route-focus="all-pins" ref={listTrigger} onClick={() => setOpen(true)}>
      All pins
    </button>}
    {error && <button className="quiet" onClick={retry}>Retry pins</button>}
    {open && <ReaderSettingsDialog title="Pinned messages" trigger={listTrigger.current} close={() => setOpen(false)}>
      <PinnedMessages {...props} jump={(anchor, sourceTopic) => { setOpen(false); props.jump(anchor, sourceTopic); }} />
    </ReaderSettingsDialog>}
  </section>;
}

function PinnedMessages(props: Props) {
  const { page, loading, error, retry, more } = usePinPages(props, false);
  return <>
    {loading && <p role="status">Loading pins…</p>}
    {error && <p role="alert" className="error">Could not load this chat’s pins. <button className="quiet" onClick={retry}>Retry</button></p>}
    {page && <PinnedList page={page} jump={props.jump} />}
    {page?.next != null && <button type="button" className="quiet" aria-disabled={loading} onClick={() => { if (!loading) void more(); }}>
      Load older pins
    </button>}
  </>;
}

export function PinnedList({ page, jump }: { page: PinPage; jump: Props["jump"] }) {
  const { dateTime } = useDisplayTime();
  return <>
    <p className="note">{page.current} current · {page.total} captured</p>
    <ol className="pinned-list">{page.pins.map(pin => <li key={pin.id}>
      <strong>{pinLabel(pin)}</strong>
      <p className="note">{pin.deleted ? "Deleted in Telegram" : pin.active ? "Currently pinned" : "Previously pinned"}
        {pin.available ? "" : " · Content unavailable"} · {dateTime(pin.observed_at)}</p>
      {pin.available && <button type="button" className="quiet" data-route-focus="all-pins"
        onClick={() => jump(pin.anchor, pin.topic ?? undefined)}>Show in chat</button>}
    </li>)}</ol>
  </>;
}
