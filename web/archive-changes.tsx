import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { changeKind, changePeriod, compareChangeCursor, loadChangeFeed, sameChangeFilters, writeChangeFeed,
  type ChangeFeedCursor, type ChangeFilters, type ChangeItem, type ChangePage } from "./reader-api";
import { changeFeedPath, messageInTopic, observationPath, recordingPath, viewerPath, type ChatFolder } from "./reader-route";
import { readerRequests } from "./reader-requests";

const kinds: Record<ChangeFilters["kind"], string> = {
  all: "All changes", edit: "Edited", deletion: "Deleted at source",
  transcript: "Transcript available", reaction_withdrawal: "Reaction withdrawn",
};
const periods: Record<ChangeFilters["period"], string> = { all: "All time", week: "Last 7 days", month: "Last 30 days" };
const origins = { live: "Live capture", backfill: "Backfill", reconciliation: "Reconciliation", legacy: "Imported archive" };
const chatDefaults: ChangeFilters = { kind: "all", period: "all" };
const accountDefaults: ChangeFilters = { kind: "all", period: "week" };
type PageAction = "refresh" | "more" | "reset";
type LoadFeed = (before: ChangeFeedCursor | null, filters: ChangeFilters | null) => Promise<ChangePage>;
type ChangePosition = { key: string; offset: number };

function eventKey(item: ChangeItem) {
  return changeCursorKey(item.cursor);
}

function changeCursorKey({ commit, ordinal, kind }: ChangeFeedCursor) {
  return `${commit}:${ordinal}:${kind}`;
}

function appendChangePage(head: ChangePage, older: ChangePage): ChangePage {
  const seen = new Set(head.items.map(eventKey));
  const repeated = head.next && older.next && changeCursorKey(head.next) === changeCursorKey(older.next);
  return { ...head, next: repeated ? null : older.next, items: [...head.items, ...older.items.filter(item => !seen.has(eventKey(item)))] };
}

export async function refreshChangeFeed(load: LoadFeed, filters: ChangeFilters | null, previous: ChangePage | null,
  readingOlder: () => boolean) {
  let page = await load(null, filters);
  if (!previous || !sameChangeFilters(previous.filters, page.filters)) return page;
  const tail = readingOlder() ? previous.items.at(-1)?.cursor : undefined;
  while (page.next && (page.items.length < previous.items.length || (tail && compareChangeCursor(page.next, tail) > 0))) {
    const size = page.items.length;
    page = appendChangePage(page, await load(page.next, page.filters));
    if (page.items.length === size) break;
  }
  return page;
}

export function captureChangePosition(container: HTMLElement): ChangePosition | null {
  const panel = container.closest(".reader-body");
  if (!panel?.scrollTop) return null;
  const top = panel.getBoundingClientRect().top;
  const event = Array.from(container.querySelectorAll<HTMLElement>("[data-change-event]"))
    .find(row => row.getBoundingClientRect().bottom > top);
  const key = event?.dataset.changeEvent;
  return key && event ? { key, offset: event.getBoundingClientRect().top - top } : null;
}

export function restoreChangePosition(container: HTMLElement, position: ChangePosition) {
  const panel = container.closest(".reader-body");
  const event = Array.from(container.querySelectorAll<HTMLElement>("[data-change-event]"))
    .find(row => row.dataset.changeEvent === position.key);
  if (panel && event) panel.scrollTop += event.getBoundingClientRect().top - panel.getBoundingClientRect().top - position.offset;
}

export function groupChanges(items: ChangeItem[], day: (seconds: number) => string) {
  const groups: { day: string; observedAt: number; items: ChangeItem[] }[] = [];
  for (const item of items) {
    const date = day(item.cursor.observed_at);
    const latest = groups.at(-1);
    if (latest?.day === date) latest.items.push(item);
    else groups.push({ day: date, observedAt: item.cursor.observed_at, items: [item] });
  }
  return groups;
}

export function ChangeList({ items, account, folder, navigate }: {
  items: ChangeItem[]; account: ChatScope["account"]; folder: ChatFolder; navigate: Navigate;
}) {
  const { dateTime, day, label } = useDisplayTime();
  return groupChanges(items, day).map(group => <section key={group.day} aria-label={label(group.observedAt)}>
    <h2>{label(group.observedAt)}</h2>
    <ul>{group.items.map(item => {
      const { chat, message } = item.anchor;
      const title = kinds[item.cursor.kind];
      const { recording, observation } = item;
      const history = item.cursor.kind === "reaction_withdrawal" ? null : observation;
      const path = messageInTopic(recording !== null ? recordingPath(account, chat, message, recording, folder)
        : history !== null ? observationPath(account, chat, message, history, folder)
          : viewerPath(account, chat, { kind: "messages", id: message }, folder), item.topic ?? undefined);
      return <li className="change-event" key={eventKey(item)} data-change-event={eventKey(item)}>
        <div className="change-event-title"><strong>{title}</strong><time dateTime={new Date(item.cursor.observed_at * 1000).toISOString()}>
          {dateTime(item.cursor.observed_at)}</time></div>
        <div className="note">{item.chat_name} · {origins[item.provenance]}{item.source && ` · ${item.source}`}</div>
        {item.preview && <p>{item.preview}</p>}
        <Follow to={path} navigate={navigate} className="quiet" focusKey={`change-${eventKey(item)}`}>
          {recording !== null ? "Open transcript" : history !== null ? "Open message history" : "Open message"}
        </Follow>
      </li>;
    })}</ul>
  </section>);
}

export function ArchiveChanges({ grant, account, chat, folder, tick, lock, navigate, active }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; folder: ChatFolder;
  tick: number; lock: () => void; navigate: Navigate; active: boolean;
}) {
  const [query, setQuery] = useState<ChangeFilters | null>(null);
  const [page, setPage] = useState<ChangePage | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [readError, setReadError] = useState<{ mode: PageAction; message: string } | null>(null);
  const [saveError, setSaveError] = useState("");
  const write = useRef<AbortController | null>(null);
  const [requests] = useState(readerRequests);
  const observedTick = useRef(tick);
  const loaded = useRef<ChangePage | null>(null);
  const frame = useRef<HTMLDivElement>(null);
  const restoration = useRef<{ page: ChangePage; position: ChangePosition } | null>(null);
  const action = useRef<((mode: PageAction) => Promise<void>) | null>(null);
  const filters = page?.filters ?? query ?? (chat === null ? accountDefaults : chatDefaults);

  useEffect(() => {
    if (active) setSaving(false);
    return () => write.current?.abort();
  }, [active]);

  useEffect(() => {
    if (!active) return;
    async function read(mode: PageAction) {
      const previous = mode === "reset" ? null : loaded.current;
      if (mode === "more" && !previous?.next) return;
      const signal = mode === "reset" ? requests.begin() : requests.tryBegin();
      if (!signal) return;
      const load: LoadFeed = async (before, requested) => {
        signal.throwIfAborted();
        const call = AbortSignal.any([signal, AbortSignal.timeout(10_000)]);
        const result = await loadChangeFeed(grant, account, chat, requested, before, call);
        call.throwIfAborted();
        return result;
      };
      setReadError(null);
      setLoading(true);
      if (mode === "reset") { loaded.current = null; setPage(null); }
      try {
        const result = mode === "more" && previous?.next
          ? appendChangePage(previous, await load(previous.next, previous.filters))
          : await refreshChangeFeed(load, query, previous, () => {
            const panel = frame.current?.closest(".reader-body");
            return Boolean(panel?.scrollTop || frame.current?.ownerDocument.activeElement?.closest("[data-change-event]"));
          });
        if (signal.aborted) return;
        const position = mode === "refresh" && previous && sameChangeFilters(previous.filters, result.filters) && frame.current
          ? captureChangePosition(frame.current) : null;
        restoration.current = position ? { page: result, position } : null;
        loaded.current = result;
        setPage(result);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else if (failure instanceof HttpError && failure.status === 404) {
          loaded.current = null;
          setPage(null);
          setReadError({ mode: "refresh", message: "This archive is unavailable." });
        } else setReadError({ mode, message: "Could not load changes." });
      } finally {
        if (requests.finish(signal)) setLoading(false);
      }
    }

    action.current = read;
    void read("refresh");
    return () => { action.current = null; requests.close(); };
  }, [active, grant, account, chat, query, lock, requests]);

  useLayoutEffect(() => {
    const latest = restoration.current;
    restoration.current = null;
    if (latest?.page === page && frame.current) restoreChangePosition(frame.current, latest.position);
  }, [page]);

  useEffect(() => {
    if (observedTick.current !== tick) {
      observedTick.current = tick;
      if (active) requests.queueRefresh();
    }
    if (action.current && requests.takeRefresh()) void action.current("refresh");
  }, [active, loading, tick, requests]);

  async function save(command: Parameters<typeof writeChangeFeed>[2]) {
    const operation = new AbortController();
    write.current?.abort();
    write.current = operation;
    setSaving(true);
    setSaveError("");
    try {
      await writeChangeFeed(grant, account, command, operation.signal);
      if (operation.signal.aborted) return;
      if (command.kind === "filters") await action.current?.("reset");
      else {
        requests.queueRefresh();
        if (action.current && requests.takeRefresh()) await action.current("refresh");
      }
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setSaveError("Could not update the account change feed.");
    } finally {
      if (!operation.signal.aborted) setSaving(false);
    }
  }

  function choose(value: ChangeFilters) {
    if (chat === null) { void save({ kind: "filters", filters: value }); return; }
    requests.close();
    loaded.current = null;
    setPage(null);
    setQuery(value);
  }

  return <div className="search-panel archive-changes" ref={frame}>
    <Follow to={viewerPath(account, chat, undefined, folder)} navigate={navigate} className="quiet">
      {chat === null ? "Back to chats" : "Back to messages"}
    </Follow>
    <h1 tabIndex={-1} data-page-heading>What changed</h1>
    {chat !== null && <div className="change-filters">
      <Follow to={changeFeedPath(account, null, folder)} navigate={navigate} className="quiet change-chat-chip" focusKey="change-chat-filter">
        <span className="visually-hidden">Remove chat filter for </span>{page?.chat_name ?? "Selected chat"}<span aria-hidden="true"> ×</span>
      </Follow>
    </div>}
    <div className="change-filters">
      <label>Change type <select value={filters.kind} disabled={!page || saving}
        onChange={event => choose({ ...filters, kind: changeKind.parse(event.currentTarget.value) })}>
        {changeKind.options.map(kind => <option key={kind} value={kind}>{kinds[kind]}</option>)}
      </select></label>
      <label>Time range <select value={filters.period} disabled={!page || saving}
        onChange={event => choose({ ...filters, period: changePeriod.parse(event.currentTarget.value) })}>
        {changePeriod.options.map(period => <option key={period} value={period}>{periods[period]}</option>)}
      </select></label>
      {chat === null && page && page.unseen !== null && <div className="change-unseen">
        <span role="status">{page.unseen > 100 ? "100+ unseen" : `${page.unseen} unseen`}</span>
        <button className="quiet" disabled={page.unseen === 0 || saving} onClick={() => void save({ kind: "seen", through: page.through_commit })}>
          Mark account changes seen
        </button>
      </div>}
    </div>
    {saveError && <p role="alert" className="error">{saveError}</p>}
    {readError && <p role="alert" className="error">{readError.message} <button className="quiet" onClick={() => void action.current?.(readError.mode)}>Retry</button></p>}
    {loading && !page && <p role="status" className="note">Loading changes…</p>}
    {page && !page.items.length && !loading && <p className="note">
      {page.next ? "No matching changes on this page." : "No changes in this range."}
    </p>}
    {page && <ChangeList items={page.items} account={account} folder={folder} navigate={navigate} />}
    <div className="change-filters">
      {page?.next && <button className="quiet" type="button" aria-disabled={loading || saving}
        onClick={() => { if (!saving) void action.current?.("more"); }}>Load older changes</button>}
      {page && <button className="quiet" type="button" aria-disabled={loading || saving}
        onClick={() => { if (!saving) void action.current?.("refresh"); }}>Refresh changes</button>}
    </div>
  </div>;
}
