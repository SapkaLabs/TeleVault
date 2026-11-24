import { useEffect, useRef, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { changeKind, changePeriod, loadChangeFeed, writeChangeFeed, type ChangeFeedCursor, type ChangeFilters, type ChangeItem, type ChangePage } from "./reader-api";
import { changeFeedPath, observationPath, recordingPath, viewerPath, type ChatFolder } from "./reader-route";

const kinds: Record<ChangeFilters["kind"], string> = {
  all: "All changes", edit: "Edited", deletion: "Deleted at source",
  transcript: "Transcript available", reaction_withdrawal: "Reaction withdrawn",
};
const periods: Record<ChangeFilters["period"], string> = { all: "All time", week: "Last 7 days", month: "Last 30 days" };
const origins = { live: "Live capture", backfill: "Backfill", reconciliation: "Reconciliation", legacy: "Imported archive" };
const chatDefaults: ChangeFilters = { kind: "all", period: "all" };

function eventKey(item: ChangeItem) {
  const { commit, ordinal, kind } = item.cursor;
  return `${commit}:${ordinal}:${kind}`;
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

function ChangeList({ items, account, folder, navigate }: {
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
      const path = recording !== null ? recordingPath(account, chat, message, recording, folder)
        : history !== null ? observationPath(account, chat, message, history, folder)
          : viewerPath(account, chat, { kind: "messages", id: message }, folder);
      return <li className="change-event" key={eventKey(item)}>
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

export function ArchiveChanges({ grant, account, chat, folder, tick, lock, navigate }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; folder: ChatFolder;
  tick: number; lock: () => void; navigate: Navigate;
}) {
  const [query, setQuery] = useState<ChangeFilters | null>(null);
  const [before, setBefore] = useState<ChangeFeedCursor | null>(null);
  const [page, setPage] = useState<ChangePage | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [readError, setReadError] = useState("");
  const [saveError, setSaveError] = useState("");
  const [retry, setRetry] = useState(0);
  const write = useRef<AbortController | null>(null);
  const listingTick = before ? 0 : tick;
  const filters = page?.filters ?? query ?? chatDefaults;

  useEffect(() => () => write.current?.abort(), []);
  useEffect(() => {
    const operation = new AbortController();
    setReadError("");
    setLoading(true);
    void loadChangeFeed(grant, account, chat, query, before, operation.signal).then(data => {
      if (operation.signal.aborted) return;
      setPage(previous => {
        if (!before || !previous) return data;
        const keys = new Set(previous.items.map(eventKey));
        return { ...previous, next: data.next, items: [...previous.items, ...data.items.filter(item => !keys.has(eventKey(item)))] };
      });
    }).catch((failure: unknown) => {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setReadError(failure instanceof HttpError && failure.status === 404 ? "This archive is unavailable." : "Could not load changes.");
    }).finally(() => {
      if (!operation.signal.aborted) setLoading(false);
    });
    return () => operation.abort();
  }, [grant, account, chat, query, before, listingTick, retry, lock]);

  function reload() {
    setBefore(null);
    setRetry(value => value + 1);
  }

  async function save(command: Parameters<typeof writeChangeFeed>[2]) {
    const operation = new AbortController();
    write.current?.abort();
    write.current = operation;
    setSaving(true);
    setSaveError("");
    try {
      await writeChangeFeed(grant, account, command, operation.signal);
      if (operation.signal.aborted) return;
      if (command.kind === "filters") setPage(null);
      reload();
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
    setPage(null);
    setQuery(value);
    setBefore(null);
  }

  return <div className="search-panel archive-changes">
    <Follow to={viewerPath(account, chat, undefined, folder)} navigate={navigate} className="quiet">
      {chat === null ? "Back to chats" : "Back to messages"}
    </Follow>
    <h1 tabIndex={-1} data-page-heading>What changed</h1>
    {chat !== null && <div className="change-filters">
      {page?.chat_name && <strong>{page.chat_name}</strong>}
      <Follow to={changeFeedPath(account, null, folder)} navigate={navigate} className="quiet">Show all chats</Follow>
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
      {page && page.unseen !== null && <div className="change-unseen">
        <span role="status">{page.unseen > 100 ? "100+ unseen" : `${page.unseen} unseen`}</span>
        <button className="quiet" disabled={page.unseen === 0 || saving} onClick={() => void save({ kind: "seen", through: page.through_commit })}>
          Mark account changes seen
        </button>
      </div>}
    </div>
    {saveError && <p role="alert" className="error">{saveError}</p>}
    {readError && <p role="alert" className="error">{readError} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {loading && <p role="status" className="note">Loading changes…</p>}
    {page && !page.items.length && !loading && <p className="note">No changes in this range.</p>}
    {page && <ChangeList items={page.items} account={account} folder={folder} navigate={navigate} />}
    <div className="change-filters">
      {page?.next && <button className="quiet" disabled={loading || saving} onClick={() => setBefore(page.next)}>Load older changes</button>}
      {before && <button className="quiet" disabled={loading || saving} onClick={reload}>Refresh newest changes</button>}
    </div>
  </div>;
}
