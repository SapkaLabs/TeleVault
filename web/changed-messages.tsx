import { Fragment, useEffect, useRef, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { keyOf, loadChanged, loadHistoryCounts, type ChangedPage, type HistoryCounts } from "./reader-api";
import { changedMessagesPath, viewerPath, type ChatFolder } from "./reader-route";
import { ObservationHistory } from "./reader-context";
import { coalescedReaderRead, readerRequests } from "./reader-requests";
import { viewerKey } from "./viewer-keys";

type ResultOptions = {
  grant: BrowserGrant; folder: ChatFolder; sequence: number; mediaReady: boolean; lock: () => void; navigate: Navigate;
  kind: "edited" | "deleted";
};
type PageAction = "refresh" | "more";

export function historyFilterLabel(label: string, count: number | undefined) {
  return count === undefined ? label : `${label} (${count.toLocaleString()})`;
}

export function ChangedMessageMenuLinks({ scope, back, grant, navigate, lock, sequence }: {
  scope: ChatScope; back: string; grant: BrowserGrant; navigate: Navigate; lock: () => void; sequence: number;
}) {
  const [counts, setCounts] = useState<HistoryCounts | null>(null);
  const { account, chat } = scope;
  const refreshCounts = useRef<(() => void) | null>(null);
  useEffect(() => {
    setCounts(null);
    const read = coalescedReaderRead(signal => loadHistoryCounts(grant, { account, chat }, signal), setCounts, failure => {
      setCounts(null);
      if (failure instanceof HttpError && failure.status === 401) lock();
    });
    refreshCounts.current = read.refresh;
    return () => { refreshCounts.current = null; read.close(); };
  }, [grant, account, chat, lock]);
  useEffect(() => { refreshCounts.current?.(); }, [grant, account, chat, lock, sequence]);

  return <>
    <Follow to={changedMessagesPath(back, "edited")} navigate={navigate} menu>{historyFilterLabel("Edited messages", counts?.edited)}</Follow>
    <Follow to={changedMessagesPath(back, "deleted")} navigate={navigate} menu>{historyFilterLabel("Deleted messages", counts?.deleted)}</Follow>
  </>;
}

function appendChangedMessages(current: ChangedPage, received: ChangedPage): ChangedPage {
  const shown = new Set(current.messages.map(row => keyOf(row.anchor)));
  const repeatedCursor = current.next?.observation === received.next?.observation && current.next?.time === received.next?.time;
  return { ...received, next: repeatedCursor ? null : received.next,
    messages: [...current.messages, ...received.messages.filter(row => !shown.has(keyOf(row.anchor)))] };
}

export async function refreshChangedMessages(load: (after: ChangedPage["next"]) => Promise<ChangedPage>, depth: number) {
  let page = await load(null);
  while (page.next && page.messages.length < depth) {
    const count = page.messages.length;
    page = appendChangedMessages(page, await load(page.next));
    if (page.messages.length === count) break;
  }
  return page;
}

export function ChangedMessages({ scope, back, active, clear, ...options }: ResultOptions & {
  scope: ChatScope; back: string; active: boolean; clear: Navigate;
}) {
  const { grant, lock, navigate, sequence, kind } = options;
  const heading = kind === "edited" ? "Edited messages" : "Deleted messages";
  const [draft, setDraft] = useState("");
  const [term, setTerm] = useState("");
  const [result, setResult] = useState<{ term: string; page: ChangedPage } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<PageAction | null>(null);
  const [requests] = useState(readerRequests);
  const observedSequence = useRef(sequence);
  const loaded = useRef(result);
  const action = useRef<((kind: PageAction) => Promise<void>) | null>(null);
  const page = result?.term === term ? result.page : null;

  useEffect(() => {
    if (!active) return;
    async function read(mode: PageAction) {
      const previous = loaded.current?.term === term ? loaded.current.page : null;
      if (mode === "more" && !previous?.next) return;
      const signal = requests.tryBegin();
      if (!signal) return;
      const load = (after: ChangedPage["next"]) => {
        signal.throwIfAborted();
        return loadChanged(grant, scope, kind, term, after, signal);
      };
      setBusy(true);
      setError(null);
      try {
        const next = mode === "more" && previous?.next
          ? appendChangedMessages(previous, await load(previous.next))
          : await refreshChangedMessages(load, previous?.messages.length ?? 0);
        if (signal.aborted) return;
        loaded.current = { term, page: next };
        setResult(loaded.current);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError(mode);
      } finally {
        if (requests.finish(signal)) setBusy(false);
      }
    }

    action.current = read;
    void read("refresh");
    return () => { action.current = null; requests.close(); };
  }, [active, grant, scope.account, scope.chat, kind, term, lock, requests]);

  useEffect(() => {
    if (observedSequence.current !== sequence) {
      observedSequence.current = sequence;
      if (active) requests.queueRefresh();
    }
    if (action.current && requests.takeRefresh()) void action.current("refresh");
  }, [active, busy, sequence, requests]);

  return <section className="search-panel" onKeyDown={event => {
    if (event.key === "Escape" && viewerKey(event)) { event.preventDefault(); clear(back); }
  }} aria-label={heading}>
    <Follow to={back} navigate={clear} className="quiet">{kind === "edited" ? "Clear Edited only" : "Clear Deleted only"}</Follow>
    <h1 tabIndex={-1} data-page-heading>{heading}</h1>
    <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      setTerm(draft.trim());
    }}>
      <label>Filter {kind} messages<input value={draft} maxLength={128} onChange={event => setDraft(event.currentTarget.value)} /></label>
      <button className="quiet">Apply filter</button>
    </form>
    {error && <p className="error" role="alert">Could not load {kind} messages. <button className="quiet" type="button"
      onClick={() => void action.current?.(error)}>Retry</button></p>}
    {!page && !error && <p role="status">Loading {kind} messages…</p>}
    {page && <p className="note">{page.count.toLocaleString()} {kind} {page.count === 1 ? "message" : "messages"}</p>}
    {page && <ChangedMessageResults {...options} account={scope.account} rows={page.messages} active={active} />}
    {page?.next && <button className="quiet" type="button" aria-disabled={busy}
      onClick={() => void action.current?.("more")}>Load older results</button>}
  </section>;
}

export function ChangedMessageResults({ rows, account, grant, kind, folder, lock, navigate, sequence, mediaReady, active }: ResultOptions & {
  rows: ChangedPage["messages"]; account: ChatScope["account"]; active: boolean;
}) {
  const { dateTime, day, label } = useDisplayTime();
  const [opened, setOpened] = useState<ReadonlySet<string>>(() => new Set());
  return <ul className="search-list">{rows.map((row, index) => {
    const key = keyOf(row.anchor);
    const prior = rows[index - 1];
    const deleted = kind === "deleted";
    const expanded = deleted && opened.has(key);
    return <Fragment key={key}>
      {deleted && (!prior || day(prior.time) !== day(row.time)) && <li className="note">{label(row.time)}</li>}
      <li><article className="search-hit">
        <small>{deleted ? "Observed deleted" : "Edited"} {dateTime(row.time)}</small>
        <span>{row.text || "No retained text"}</span>
        <div className="peer-info-actions">
          {deleted && <button className="quiet" type="button" aria-expanded={expanded} onClick={() => setOpened(current => {
            const next = new Set(current);
            if (next.has(key)) next.delete(key);
            else next.add(key);
            return next;
          })}>{expanded ? "Hide retained content" : "Show retained content"}</button>}
          <Follow to={viewerPath(account, row.anchor.chat, { kind: "messages", id: row.anchor.message }, folder)}
            navigate={navigate} focusKey={`changed-${key}`}>Show in chat</Follow>
        </div>
        {expanded && active && <ObservationHistory grant={grant} account={account} anchor={row.anchor}
          latestContent mediaReady={mediaReady} lock={lock} sequence={sequence} />}
      </article></li>
    </Fragment>;
  })}</ul>;
}
