import { useEffect, useRef, useState } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadPins, type Anchor, type Pin, type PinPage } from "./reader-api";
import { contentLabel } from "./reader-context";
import { ReaderSettingsDialog } from "./reader-settings";

type Props = {
  grant: BrowserGrant; scope: ChatScope; revision?: number; lock: () => void; jump: (anchor: Anchor) => void;
};

function usePinPages({ grant, scope, revision, lock }: Props, current: boolean) {
  const [page, setPage] = useState<PinPage | null>(null);
  const [before, setBefore] = useState<number | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(false);
  const [retry, setRetry] = useState(0);
  const fresh = before === null ? revision : undefined;
  useEffect(() => {
    const operation = new AbortController();
    setLoading(true);
    setError(false);
    void loadPins(grant, scope, current, before, operation.signal).then(result => {
      if (operation.signal.aborted) return;
      setPage(previous => {
        if (!previous || before === null) return result;
        const existing = new Set(previous.pins.map(pin => pin.id));
        return { ...result, pins: [...previous.pins, ...result.pins.filter(pin => !existing.has(pin.id))] };
      });
    }).catch((failure: unknown) => {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(true);
    }).finally(() => {
      if (!operation.signal.aborted) setLoading(false);
    });
    return () => operation.abort();
  }, [grant, scope.account, scope.chat, lock, current, before, fresh, retry]);
  return { page, loading, error, retry: () => setRetry(value => value + 1), more: () => setBefore(page?.next ?? null) };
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

export function PinStrip(props: Props) {
  const { page, error, retry, loading, more } = usePinPages(props, true);
  const [selected, setSelected] = useState(0);
  const [open, setOpen] = useState(false);
  const listTrigger = useRef<HTMLButtonElement>(null);
  if (!page?.total && !error) return null;
  const index = Math.min(selected, Math.max(0, (page?.pins.length ?? 1) - 1));
  const pin = page?.pins[index];
  const current = page?.current ?? 0;
  function move(by: -1 | 1) {
    if (!page) return;
    const next = movePin(index, by, page.pins.length, page.next !== null);
    setSelected(next.index);
    if (next.load) more();
  }
  return <section className="pin-strip" aria-label="Captured pins">
    {pin && <button type="button" className="pin-preview" disabled={!pin.available} onClick={() => props.jump(pin.anchor)}>
      <strong>{current > 1 ? `Pinned message ${index + 1} of ${current}` : "Pinned message"}</strong>
      <span>{pinLabel(pin)}</span>
    </button>}
    {!pin && Boolean(page?.total) && <span className="note">Previously pinned messages</span>}
    {current > 1 && <>
      <button type="button" className="quiet" disabled={loading} aria-label="Previous pinned message" onClick={() => move(-1)}>‹</button>
      <button type="button" className="quiet" disabled={loading} aria-label="Next pinned message" onClick={() => move(1)}>›</button>
    </>}
    {Boolean(page?.total) && <button type="button" className="quiet" ref={listTrigger} onClick={() => setOpen(true)}>
      All pins
    </button>}
    {error && <button className="quiet" onClick={retry}>Retry pins</button>}
    {open && <ReaderSettingsDialog title="Pinned messages" trigger={listTrigger.current} close={() => setOpen(false)}>
      <PinnedMessages {...props} jump={anchor => { setOpen(false); props.jump(anchor); }} />
    </ReaderSettingsDialog>}
  </section>;
}

function PinnedMessages(props: Props) {
  const { page, loading, error, retry, more } = usePinPages(props, false);
  return <>
    {loading && <p role="status">Loading pins…</p>}
    {error && <p role="alert" className="error">Could not load this chat’s pins. <button className="quiet" onClick={retry}>Retry</button></p>}
    {page && <PinnedList page={page} jump={props.jump} />}
    {page?.next !== null && page?.next !== undefined && <button type="button" className="quiet" disabled={loading} onClick={more}>
      Load older pins
    </button>}
  </>;
}

export function PinnedList({ page, jump }: { page: PinPage; jump: (anchor: Anchor) => void }) {
  const { dateTime } = useDisplayTime();
  return <>
    <p className="note">{page.current} current · {page.total} captured</p>
    <ol className="pinned-list">{page.pins.map(pin => <li key={pin.id}>
      <strong>{pinLabel(pin)}</strong>
      <p className="note">{pin.deleted ? "Deleted in Telegram" : pin.active ? "Currently pinned" : "Previously pinned"}
        {pin.available ? "" : " · Content unavailable"} · {dateTime(pin.observed_at)}</p>
      {pin.available && <button type="button" className="quiet" onClick={() => jump(pin.anchor)}>Show in chat</button>}
    </li>)}</ol>
  </>;
}
