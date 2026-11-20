import { useEffect, useRef, useState } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { dateTime, searchArchive, type Hit, type SearchResult } from "./reader-api";

export function ArchiveSearch({ grant, account, chat, initialScope, tick, active, lock, open, openChat, back }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; initialScope: boolean;
  tick: number; active: boolean; lock: () => void; open: (hit: Hit, source: HTMLButtonElement) => void;
  openChat: (chat: ChatScope["chat"]) => void; back: () => void;
}) {
  const [text, setText] = useState("");
  const [withinChat, setWithinChat] = useState(initialScope);
  useEffect(() => { setWithinChat(initialScope); }, [initialScope]);
  const [query, setQuery] = useState<{ text: string; chat: ChatScope["chat"] | null; after: number | null; chatAfter: ChatScope["chat"] | null } | null>(null);
  const [results, setResults] = useState<SearchResult | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => { if (active) input.current?.focus({ preventScroll: true }); }, [active]);

  useEffect(() => {
    if (!query || !active) return;
    const controller = new AbortController();
    setBusy(true);
    setError("");
    void searchArchive(grant, account, query.text, query.chat, query.after, query.chatAfter, controller.signal).then(result => {
      if (controller.signal.aborted || result.account !== account) return;
      setResults(current => {
        if (!current) return result;
        if (query.after !== null) return {
          ...result, chats: current.chats, chat_next: current.chat_next,
          messages: [...current.messages.filter(hit => !result.messages.some(item => item.key === hit.key)), ...result.messages],
        };
        if (query.chatAfter !== null) return {
          ...result, messages: current.messages, next: current.next,
          chats: [...current.chats.filter(chat => !result.chats.some(item => item.id === chat.id)), ...result.chats],
        };
        return result;
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Search failed. Try again.");
    }).finally(() => { if (!controller.signal.aborted) setBusy(false); });
    return () => controller.abort();
  }, [account, grant, lock, query, tick, active]);

  return <section className="search-panel" aria-label="Search results">
    <button className="quiet" onClick={back}>Back to archive</button>
    <h1>Search archive</h1>
    <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      const term = text.trim();
      if (!term) return;
      setResults(null);
      setQuery({ text: term, chat: withinChat ? chat : null, after: null, chatAfter: null });
    }}>
      <label>Search words<input ref={input} value={text} maxLength={64} onChange={event => setText(event.currentTarget.value)} required /></label>
      <label>Scope<select value={withinChat ? "chat" : "account"} onChange={event => setWithinChat(event.currentTarget.value === "chat")}>
        <option value="account">This account</option>
        {chat !== null && <option value="chat">This chat</option>}
      </select></label>
      <button className="primary" disabled={busy || !text.trim()}>Search</button>
    </form>
    {busy && <p role="status">Searching…</p>}
    {error && <p role="alert" className="error">{error}</p>}
    {results && <>
      <h2>Chat names <small>{results.chat_count}</small></h2>
      {results.chat_count === 0 && <p className="note">No matching chat names.</p>}
      <ul className="search-list">{results.chats.map(item => <li key={item.id}>
        <button className="quiet" onClick={() => openChat(item.id)}>{item.name}</button>
      </li>)}</ul>
      {results.chat_next !== null && query && <button className="quiet" disabled={busy}
        onClick={() => setQuery({ ...query, after: null, chatAfter: results.chat_next })}>More chat names</button>}
      <h2>Messages <small>{results.message_count}</small></h2>
      {results.message_count === 0 && <p className="note">No matching messages.</p>}
      <ul className="search-list">{results.messages.map(item => <li key={item.key}>
        <button className="search-hit" onClick={event => open(item, event.currentTarget)}>
          <strong>{item.chat_name}</strong> <small>{dateTime(item.sent_at)}</small>
          {item.deleted && <strong className="deleted-label">Deleted in Telegram</strong>}
          <span>{item.text}</span>
        </button>
      </li>)}</ul>
      {results.next !== null && query && <button className="quiet" disabled={busy}
        onClick={() => setQuery({ ...query, after: results.next, chatAfter: null })}>More message results</button>}
    </>}
  </section>;
}
