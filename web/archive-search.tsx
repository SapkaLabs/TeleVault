import { useEffect, useRef, useState } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { resolveTelegramLink, searchArchive, type Anchor, type Hit, type SearchResult, type TranscriptHit } from "./reader-api";
import { useDisplayTime } from "./display-time";
import { isSearchTag, type TagScope, type TagSearch } from "./search-tag";

const matchCount = (count: number) => count > 1000 ? "1,000+" : count.toLocaleString();
const looksLikeLink = (value: string) => /^(?:https?:\/\/)?(?:t\.me|telegram\.me)\//i.test(value);
const tagScopes: ReadonlyArray<{ scope: TagScope; label: string }> = [
  { scope: "chat", label: "This chat" }, { scope: "mine", label: "My messages" }, { scope: "all", label: "All chats" },
];
type Query = { text: string; chat: ChatScope["chat"] | null; after: number | null; chatAfter: ChatScope["chat"] | null; transcriptAfter?: number };

export function ArchiveSearch({ grant, account, chat, initialScope, tick, active, lock, open, openChat, openAnchor, openRecording, back, tag, openTag, topic }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; initialScope: boolean;
  tick: number; active: boolean; lock: () => void; open: (hit: Hit, source: HTMLButtonElement) => void;
  openChat: (chat: ChatScope["chat"]) => void; back: () => void;
  openAnchor: (anchor: Anchor) => void;
  openRecording: (item: TranscriptHit) => void;
  tag?: TagSearch;
  topic?: number;
  openTag: (tag: TagSearch) => void;
}) {
  const { dateTime } = useDisplayTime();
  const [text, setText] = useState("");
  const [query, setQuery] = useState<Query | null>(() => tag
    ? { text: tag.token, chat: tag.scope === "chat" ? chat : null, after: null, chatAfter: null } : null);
  const [results, setResults] = useState<SearchResult | null>(null);
  const [linked, setLinked] = useState<Anchor | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const resultsPanel = useRef<HTMLElement>(null);
  const debounce = useRef<number | undefined>(undefined);
  useEffect(() => { if (active) (input.current ?? heading.current)?.focus({ preventScroll: true }); }, [active]);

  useEffect(() => {
    if (!active || tag) return;
    const term = text.trim();
    const scope = initialScope ? chat : null;
    if (!term) {
      setQuery(null);
      setResults(null);
      setError("");
      setBusy(false);
      return;
    }
    debounce.current = window.setTimeout(() => {
      setQuery(current => current?.text === term && current.chat === scope
        ? current : { text: term, chat: scope, after: null, chatAfter: null });
    }, 250);
    return () => window.clearTimeout(debounce.current);
  }, [active, chat, initialScope, text, tag]);

  useEffect(() => {
    if (!query || !active) return;
    const controller = new AbortController();
    setBusy(true);
    setError("");
    setLinked(null);
    if (looksLikeLink(query.text)) {
      void resolveTelegramLink(grant, account, query.text, controller.signal, query.chat ?? undefined,
        query.chat === null ? undefined : topic).then(anchor => {
        if (controller.signal.aborted) return;
        setLinked(anchor);
      }).catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else if (failure instanceof HttpError && failure.status === 400) setError("Enter a valid Telegram message link.");
        else if (failure instanceof HttpError && failure.status === 404) setError("This message is unavailable in the current archive.");
        else setError("Could not look up this Telegram link.");
      }).finally(() => { if (!controller.signal.aborted) setBusy(false); });
      return () => controller.abort();
    }
    void searchArchive(grant, account, query.text, query.chat, query.after, query.chatAfter, controller.signal, tag?.scope,
      query.transcriptAfter, query.chat === null ? undefined : topic).then(result => {
      if (controller.signal.aborted || result.account !== account) return;
      setResults(current => {
        if (!current) return result;
        if (query.after !== null) return {
          ...result, chats: current.chats, chat_next: current.chat_next,
          transcripts: current.transcripts, transcript_next: current.transcript_next,
          messages: [...current.messages.filter(hit => !result.messages.some(item => item.key === hit.key)), ...result.messages],
        };
        if (query.chatAfter !== null) return {
          ...result, messages: current.messages, next: current.next,
          transcripts: current.transcripts, transcript_next: current.transcript_next,
          chats: [...current.chats.filter(chat => !result.chats.some(item => item.id === chat.id)), ...result.chats],
        };
        if (query.transcriptAfter !== undefined) {
          const next = result.transcripts ?? [];
          const keys = new Set(next.map(item => item.key));
          return {
            ...result, messages: current.messages, next: current.next, chats: current.chats, chat_next: current.chat_next,
            transcripts: [...(current.transcripts ?? []).filter(item => !keys.has(item.key)), ...next],
          };
        }
        return result;
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 503) setError("Archive search is currently unavailable.");
      else setError("Search failed. Try again.");
    }).finally(() => { if (!controller.signal.aborted) setBusy(false); });
    return () => controller.abort();
  }, [account, grant, lock, query, tick, active, tag?.scope, topic]);

  return <section className="search-panel" aria-label="Search results" ref={resultsPanel} onKeyDown={event => {
    if (event.key === "Escape") {
      event.preventDefault();
      back();
    } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      const buttons = Array.from(resultsPanel.current?.querySelectorAll<HTMLButtonElement>("[data-search-result]") ?? []);
      if (!buttons.length || !(event.target instanceof HTMLElement)) return;
      if (event.target !== input.current && !event.target.hasAttribute("data-search-result")) return;
      const index = buttons.findIndex(button => button === event.target);
      const next = index === -1 ? event.key === "ArrowDown" ? buttons[0] : buttons.at(-1)
        : buttons[index + (event.key === "ArrowDown" ? 1 : -1)] ?? input.current;
      next?.focus();
      event.preventDefault();
    }
  }}>
    <button className="quiet" onClick={back}>Close search</button>
    <h1 ref={heading} tabIndex={-1} data-page-heading>{tag?.token ?? (initialScope ? topic ? "Search this topic" : "Search this chat" : "Search archive")}</h1>
    {tag ? <div className="tag-scope" role="group" aria-label="Tag search scope">{tagScopes.map(({ scope, label }) =>
      <button key={scope} className="quiet" disabled={scope === "chat" && chat === null} aria-pressed={scope === tag.scope}
        onClick={() => openTag({ token: tag.token, scope })}>{scope === "chat" && topic ? "This topic" : label}</button>
    )}</div> : <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      const term = text.trim();
      if (!term) return;
      window.clearTimeout(debounce.current);
      setResults(null);
      setQuery({ text: term, chat: initialScope ? chat : null, after: null, chatAfter: null });
    }}>
      <label>Search words or paste a Telegram link<input ref={input} value={text} maxLength={512} onChange={event => {
        setText(event.currentTarget.value);
        setQuery(null);
        setResults(null);
        setLinked(null);
        setError("");
        setBusy(false);
      }} required /></label>
      <button className="primary" disabled={busy || !text.trim()}>Search now</button>
      {isSearchTag(text.trim()) && <button type="button" className="quiet"
        onClick={() => openTag({ token: text.trim(), scope: initialScope && chat !== null ? "chat" : "all" })}>Explore tag</button>}
    </form>}
    {busy && <p role="status">Searching…</p>}
    {error && <p role="alert" className="error">{error}</p>}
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
          onClick={() => setQuery({ text: query.text, chat: query.chat, after: null, chatAfter: results.chat_next })}>More chat names</button>}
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
        onClick={() => setQuery({ text: query.text, chat: query.chat, after: results.next, chatAfter: null })}>More message results</button>}
      {!tag && <>
        <h2>Transcripts <small>{matchCount(results.transcript_count ?? 0)}</small></h2>
        {!results.transcript_count && <p className="note">No matching transcripts.</p>}
        <ul className="search-list">{results.transcripts?.map(item => <li key={item.key}>
          <button className="search-hit" data-search-result data-route-focus={`search-transcript-${item.key}`} onClick={() => openRecording(item)}>
            <strong>{item.chat_name}</strong> <small>Observed {dateTime(item.observed_at)} · {item.source}</small>
            <span>{item.excerpt}</span>
          </button>
        </li>)}</ul>
        {query && results.transcript_next != null && <button className="quiet" disabled={busy} onClick={() => setQuery({
          text: query.text, chat: query.chat, after: null, chatAfter: null, transcriptAfter: results.transcript_next ?? undefined,
        })}>More transcript results</button>}
      </>}
    </>}
  </section>;
}
