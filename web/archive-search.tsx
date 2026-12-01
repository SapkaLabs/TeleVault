import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { resolveTelegramLink, searchArchive, type Hit, type SearchResult, type TelegramLinkTarget, type TranscriptHit } from "./reader-api";
import { useDisplayTime } from "./display-time";
import { isSearchTag, type TagScope, type TagSearch } from "./search-tag";
import { readerRequests } from "./reader-requests";
import { delayedSearch, mergeSearchPage, refreshSearchResults, searchReadFailure, type SearchPage } from "./search-results";
import { viewerKey } from "./viewer-keys";

const matchCount = (count: number) => count > 1000 ? "1,000+" : count.toLocaleString();
export const looksLikeTelegramMessageLink = (value: string) => /^(?:tg:|(?:https?:\/\/)?(?:t\.me|telegram\.(?:me|dog))\/)/i.test(value);
const tagScopes: ReadonlyArray<{ scope: TagScope; label: string }> = [
  { scope: "chat", label: "This chat" }, { scope: "mine", label: "My messages" }, { scope: "all", label: "All chats" },
];
type Query = { text: string; chat: ChatScope["chat"] | null };

export function handleSearchKeys(event: KeyboardEvent<HTMLElement>, entry: HTMLElement | null, dismiss: () => void) {
  if (!viewerKey(event)) return;
  if (event.key === "Escape") {
    event.preventDefault();
    event.stopPropagation();
    dismiss();
    return;
  }
  if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
  const buttons = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>("[data-search-result]:not(:disabled)"));
  const position = buttons.findIndex(button => button === event.target);
  if (!buttons.length || position < 0 && event.target !== entry) return;
  const down = event.key === "ArrowDown";
  const next = position < 0 ? (down ? buttons[0] : buttons.at(-1)) : buttons[position + (down ? 1 : -1)] ?? entry;
  if (!next) return;
  event.preventDefault();
  event.stopPropagation();
  next.focus();
}

export function ArchiveSearch({ grant, account, chat, initialScope, tick, active, lock, open, openChat, openAnchor, openRecording, back, tag, openTag, topic }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; initialScope: boolean;
  tick: number; active: boolean; lock: () => void; open: (hit: Hit, source: HTMLButtonElement) => void;
  openChat: (chat: ChatScope["chat"]) => void; back: () => void;
  openAnchor: (anchor: TelegramLinkTarget) => void;
  openRecording: (item: TranscriptHit) => void;
  tag?: TagSearch;
  topic?: number;
  openTag: (tag: TagSearch) => void;
}) {
  const { dateTime } = useDisplayTime();
  const [text, setText] = useState("");
  const [query, setQuery] = useState<Query | null>(() => tag
    ? { text: tag.token, chat: tag.scope === "chat" ? chat : null } : null);
  const [results, setResults] = useState<SearchResult | null>(null);
  const [linked, setLinked] = useState<TelegramLinkTarget | null>(null);
  const [error, setError] = useState<{ message: string; retry?: { page: SearchPage; refresh: boolean } } | null>(null);
  const [busy, setBusy] = useState(false);
  const [requests] = useState(readerRequests);
  const [completed, setCompleted] = useState(0);
  const observedTick = useRef(tick);
  const currentResults = useRef<SearchResult | null>(null);
  const action = useRef<((page: SearchPage, refresh?: boolean) => Promise<void>) | null>(null);
  const input = useRef<HTMLInputElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const [debounce] = useState(delayedSearch);
  const publish = useCallback((value: SearchResult | null) => {
    currentResults.current = value;
    setResults(value);
  }, []);

  function clearResults() {
    debounce.cancel();
    requests.close();
    action.current = null;
    publish(null);
    setLinked(null);
  }

  function dismiss() {
    clearResults();
    setText("");
    setQuery(null);
    setError(null);
    setBusy(false);
    back();
  }

  useEffect(() => {
    if (!active || tag) return;
    const term = text.trim();
    const scope = initialScope ? chat : null;
    if (!term) {
      setQuery(null);
      publish(null);
      setError(null);
      setBusy(false);
      return;
    }
    debounce.queue(() => {
      setQuery(current => current?.text === term && current.chat === scope
        ? current : { text: term, chat: scope });
    });
    return debounce.cancel;
  }, [active, chat, initialScope, text, tag, publish, debounce]);

  useEffect(() => {
    if (!query || !active) return;
    const { text: term, chat: filter } = query;
    const inTopic = filter === null ? undefined : topic;
    const link = looksLikeTelegramMessageLink(term);
    async function read(page: SearchPage, refresh = false) {
      const activeRead = requests.begin();
      const signal = AbortSignal.any([activeRead, AbortSignal.timeout(10_000)]);
      setBusy(true);
      setError(null);
      try {
        if (link) {
          const anchor = await resolveTelegramLink(grant, account, term, signal, filter ?? undefined, inTopic);
          signal.throwIfAborted();
          setLinked(anchor);
          return;
        }
        const previous = currentResults.current;
        const result = refresh ? await refreshSearchResults(load, previous) : mergeSearchPage(previous, await load(page), page);
        signal.throwIfAborted();
        publish(result);
      } catch (failure) {
        if (activeRead.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
        if (link) setLinked(null);
        const failed = searchReadFailure(failure, link);
        setError({ message: failed.message, retry: failed.retry ? { page, refresh } : undefined });
      } finally {
        if (requests.finish(activeRead)) {
          setBusy(false);
          setCompleted(value => value + 1);
        }
      }

      function load(request: SearchPage) {
        signal.throwIfAborted();
        return searchArchive(grant, account, term, filter,
          request.kind === "messages" ? request.after : null, request.kind === "chats" ? request.after : null, signal,
          tag?.scope, request.kind === "transcripts" ? request.after : undefined, inTopic);
      }
    }

    action.current = read;
    void read({ kind: "first" }, currentResults.current !== null);
    return () => { action.current = null; requests.close(); };
  }, [account, grant, lock, query, active, tag?.scope, topic, publish, requests]);

  useEffect(() => {
    if (observedTick.current !== tick) {
      observedTick.current = tick;
      if (active && query) requests.queueRefresh();
    }
    if (active && action.current && requests.takeRefresh()) void action.current({ kind: "first" }, true);
  }, [active, query, tick, completed, requests]);

  const retry = error?.retry;
  return <section className="search-panel" aria-label="Search results"
    onKeyDown={event => handleSearchKeys(event, input.current ?? heading.current, dismiss)}>
    <header className="page-heading">
      <h1 ref={heading} tabIndex={-1} data-page-heading data-route-focus={tag ? "search-entry" : undefined}>
        {tag?.token ?? (initialScope ? topic ? "Search this topic" : "Search this chat" : "Search archive")}</h1>
      <button className="quiet" onClick={dismiss}>Close search</button>
    </header>
    {tag ? <div className="tag-scope" role="group" aria-label="Tag search scope">{tagScopes.map(({ scope, label }) =>
      <button key={scope} className="quiet" disabled={scope === "chat" && chat === null} aria-pressed={scope === tag.scope}
        onClick={() => openTag({ token: tag.token, scope })}>{scope === "chat" && topic ? "This topic" : label}</button>
    )}</div> : <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      const term = text.trim();
      if (!term) return;
      clearResults();
      setQuery({ text: term, chat: initialScope ? chat : null });
    }}>
      <label>Search words or paste a Telegram link<input ref={input} data-route-focus="search-entry" value={text} maxLength={512} onChange={event => {
        setText(event.currentTarget.value);
        setQuery(null);
        clearResults();
        setError(null);
        setBusy(false);
      }} required /></label>
      <button className="primary" disabled={busy || !text.trim()}>Search now</button>
      {isSearchTag(text.trim()) && <button type="button" className="quiet"
        onClick={() => openTag({ token: text.trim(), scope: initialScope && chat !== null ? "chat" : "all" })}>Explore tag</button>}
    </form>}
    {busy && <p role="status">Searching…</p>}
    {error && <p role="alert" className="error">{error.message}{" "}{retry && <button type="button" className="quiet"
      onClick={() => void action.current?.(retry.page, retry.refresh)}>Retry search</button>}</p>}
    {linked && <button className="quiet" data-search-result onClick={() => openAnchor(linked)}>Open archived message</button>}
    {results && <>
      {!initialScope && !tag && <>
        <h2>Chat names <small>{matchCount(results.chat_count)}</small></h2>
        {results.chat_count === 0 && <p className="note">No matching chat names.</p>}
        <ul className="search-list">{results.chats.map(item => <li key={item.id}>
          <button className="quiet" data-search-result data-route-focus={`search-chat-${item.id}`}
            onClick={() => openChat(item.id)}>{item.name}</button>
        </li>)}</ul>
        {results.chat_next !== null && query && <button className="quiet" disabled={busy}
          onClick={() => { if (results.chat_next !== null) void action.current?.({ kind: "chats", after: results.chat_next }); }}>More chat names</button>}
      </>}
      <h2>Messages <small>{matchCount(results.message_count)}</small></h2>
      {results.message_count === 0 && <p className="note">No matching messages.</p>}
      <ul className="search-list">{results.messages.map(item => <li key={item.key}>
        <button className="search-hit" data-search-result data-route-focus={`search-message-${item.key}`}
          onClick={event => open(item, event.currentTarget)}>
          <strong>{item.chat_name}</strong> <small>{dateTime(item.sent_at)}</small>
          {item.deleted && <strong className="deleted-label">Deleted in Telegram</strong>}
          <span>{item.text}</span>
        </button>
      </li>)}</ul>
      {results.next !== null && query && <button className="quiet" disabled={busy}
        onClick={() => { if (results.next !== null) void action.current?.({ kind: "messages", after: results.next }); }}>More message results</button>}
      {!tag && <>
        <h2>Transcripts <small>{matchCount(results.transcript_count ?? 0)}</small></h2>
        {!results.transcript_count && <p className="note">No matching transcripts.</p>}
        <ul className="search-list">{results.transcripts?.map(item => <li key={item.key}>
          <button className="search-hit" data-search-result data-route-focus={`search-transcript-${item.key}`} onClick={() => openRecording(item)}>
            <strong>{item.chat_name}</strong> <small>Observed {dateTime(item.observed_at)} · {item.source}</small>
            <span>{item.excerpt}</span>
          </button>
        </li>)}</ul>
        {query && results.transcript_next != null && <button className="quiet" disabled={busy}
          onClick={() => { if (results.transcript_next != null) void action.current?.({ kind: "transcripts", after: results.transcript_next }); }}>More transcript results</button>}
      </>}
    </>}
  </section>;
}
