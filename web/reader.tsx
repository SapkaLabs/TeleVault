import { useEffect, useRef, useState } from "react";
import { ArchiveSearch } from "./archive-search";
import { Conversation } from "./conversation";
import { Discovery } from "./discovery";
import { useMediaClient } from "./media";
import { HttpError, followChanges, loadSnapshot, ReplayReset, revoke, type BrowserGrant, type ChatScope, type ReplayCursor } from "./protocol";
import {
  dateTime, loadAccounts, loadPreferences, loadRoster, savePreference,
  type Hit, type Preferences, type ReaderAccount, type Roster, type RosterCursor,
} from "./reader-api";
import { AdministratorProfile } from "./administrator-profile";
import { ReaderSettings } from "./reader-settings";
import { WorkPanel } from "./work";

type View = "profile" | "archive" | "settings" | "work" | "discovery" | "search";
type Connection = "Connecting" | "Connected" | "Reconnecting" | "Refresh needed";

function isLocked(error: unknown) { return error instanceof HttpError && error.status === 401; }

export function Reader({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const mediaReady = useMediaClient(grant);
  const [view, setView] = useState<View>("archive");
  const [accounts, setAccounts] = useState<ReaderAccount[]>([]);
  const [account, setAccount] = useState<ChatScope["account"] | null>(null);
  const [activeChat, setActiveChat] = useState<ChatScope["chat"] | null>(null);
  const [roster, setRoster] = useState<Roster | null>(null);
  const [rosterAfter, setRosterAfter] = useState<RosterCursor | null>(null);
  const [preferences, setPreferences] = useState<Preferences | null>(null);
  const [narrowChat, setNarrowChat] = useState(false);
  const [seek, setSeek] = useState<Hit | null>(null);
  const [searchOpened, setSearchOpened] = useState(false);
  const [searchInChat, setSearchInChat] = useState(false);
  const [connection, setConnection] = useState<Connection>("Connecting");
  const [sequence, setSequence] = useState<number>();
  const [tick, setTick] = useState(0);
  const [retry, setRetry] = useState(0);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [accountError, setAccountError] = useState("");
  const [initialized, setInitialized] = useState(false);
  const returnToSearch = useRef<HTMLElement | null>(null);
  const returnToArchive = useRef<HTMLElement | null>(null);
  const returnToChats = useRef<HTMLElement | null>(null);
  const location = useRef<AbortController | null>(null);
  const body = useRef<HTMLDivElement>(null);
  const resultsScroll = useRef(0);
  const nav = useRef<HTMLElement>(null);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let timer: number | undefined;
    let position: ReplayCursor | null = null;
    let failures = 0;
    let resnapshot = false;

    async function synchronize() {
      try {
        if (!position) {
          const snapshot = await loadSnapshot(grant, null, signal);
          if (signal.aborted) return;
          position = snapshot.cursor;
          setSequence(position.sequence);
          setTick(value => value + 1);
          if (resnapshot) {
            setNotice("The archive view refreshed after a gap in live updates.");
            resnapshot = false;
          }
        }
        await followChanges({
          grant, mark: position, signal, connected: () => setConnection("Connected"),
          changed: async next => {
            if (signal.aborted) return;
            position = next;
            failures = 0;
            setSequence(next.sequence);
            setTick(value => value + 1);
          },
        });
      } catch (failure) {
        if (signal.aborted) return;
        if (isLocked(failure)) { lock(); return; }
        if (failure instanceof ReplayReset) {
          position = null;
          resnapshot = true;
        }
      }
      if (!signal.aborted) {
        failures += 1;
        setConnection(failures < 3 ? "Reconnecting" : "Refresh needed");
        timer = window.setTimeout(synchronize, Math.min(8_000, resnapshot && failures === 1 ? 0 : 500 * 2 ** failures));
      }
    }

    void synchronize();
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [grant, lock, retry]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    void Promise.all([loadAccounts(grant, signal), loadPreferences(grant, signal)]).then(([items, saved]) => {
      if (signal.aborted) return;
      setAccounts(items);
      setPreferences(saved);
      setAccount(items.find(item => item.id === saved.account)?.id ?? items[0]?.id ?? null);
      setActiveChat(saved.chat);
      setNarrowChat(saved.chat !== null);
      setInitialized(true);
      setAccountError("");
      if (saved.missing_target) setNotice("Your previous location is unavailable. Choose a chat to continue.");
    }).catch((failure: unknown) => {
      if (signal.aborted) return;
      if (isLocked(failure)) lock();
      else setAccountError("Could not open your archive.");
    });
    return () => controller.abort();
  }, [grant, lock, retry]);

  useEffect(() => {
    if (!initialized) return;
    const controller = new AbortController();
    void loadAccounts(grant, controller.signal).then(items => {
      if (controller.signal.aborted) return;
      setAccounts(items);
      setAccount(current => items.find(item => item.id === current)?.id ?? items[0]?.id ?? null);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted && isLocked(failure)) lock();
    });
    return () => controller.abort();
  }, [grant, initialized, lock, tick]);

  useEffect(() => {
    if (account === null) return;
    const controller = new AbortController();
    void loadRoster(grant, account, rosterAfter, controller.signal).then(page => {
      if (controller.signal.aborted) return;
      setAccountError("");
      setRoster(current => {
        if (!current || !rosterAfter) return page;
        const newIds = new Set(page.chats.map(item => item.chat));
        return { ...page, chats: [...current.chats.filter(item => !newIds.has(item.chat)), ...page.chats] };
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (isLocked(failure)) lock();
      else setAccountError("Could not load this account’s chats.");
    });
    return () => controller.abort();
  }, [account, grant, lock, rosterAfter, tick, retry]);


  useEffect(() => () => location.current?.abort(), []);

  function remember(nextAccount: ChatScope["account"], chat: ChatScope["chat"] | null) {
    location.current?.abort();
    const controller = new AbortController();
    location.current = controller;
    void savePreference(grant, { kind: "location", account: nextAccount, chat }, controller.signal).catch((failure: unknown) => {
      if (!controller.signal.aborted && isLocked(failure)) lock();
    });
  }

  function switchAccount(next: ChatScope["account"]) {
    if (next === account) return;
    setRoster(null);
    setRosterAfter(null);
    setActiveChat(null);
    setNarrowChat(false);
    setSeek(null);
    setSearchInChat(false);
    setAccountError("");
    setAccount(next);
    remember(next, null);
  }

  function openChat(chat: ChatScope["chat"], trigger?: HTMLElement) {
    if (account === null) return;
    if (trigger) returnToChats.current = trigger;
    setView("archive");
    setActiveChat(chat);
    setNarrowChat(true);
    setSeek(null);
    remember(account, chat);
  }

  function search(inChat: boolean, trigger: HTMLElement) {
    returnToArchive.current = trigger;
    setSearchInChat(inChat);
    setSearchOpened(true);
    setView("search");
  }

  function backFromSearch() {
    setView("archive");
    setSeek(null);
    window.requestAnimationFrame(() => returnToArchive.current?.focus({ preventScroll: true }));
  }

  function backToResults() {
    setSeek(null);
    window.requestAnimationFrame(() => {
      if (body.current) body.current.scrollTop = resultsScroll.current;
      returnToSearch.current?.focus({ preventScroll: true });
    });
  }

  function backToChats() {
    setNarrowChat(false);
    window.requestAnimationFrame(() => (returnToChats.current?.isConnected ? returnToChats.current : nav.current)?.focus());
  }

  async function lockTab() {
    try {
      await revoke(grant);
      lock();
    } catch (failure) {
      if (isLocked(failure)) lock();
      else setError("Could not lock this tab. Close it to clear access here.");
    }
  }

  const scope = account !== null && activeChat !== null ? { account, chat: activeChat } : null;

  const effectiveTick = view === "archive" ? tick : undefined;
  return <main className="archive" data-theme={preferences?.theme ?? "system"} data-chat-open={narrowChat && view === "archive"}
    data-search-open={view === "search"}>
    <header className="masthead">
      <span className="wordmark">TeleVault</span>
      <div className="session">
        <span className="connection" data-connected={connection === "Connected"} role="status">{connection}</span>
        {connection === "Refresh needed" && <button className="quiet" onClick={() => setRetry(value => value + 1)}>Refresh archive</button>}
        <button className="quiet" onClick={() => void lockTab()}>Lock tab</button>
      </div>
    </header>
    <nav className="chats" aria-label="Chats" tabIndex={-1} ref={nav}>
      <div className="account-picker">
        <label>Archive account <select value={account ?? ""} onChange={event => {
          const selected = accounts.find(item => String(item.id) === event.currentTarget.value);
          if (selected) switchAccount(selected.id);
        }}>
          {!accounts.length && <option value="">No accounts yet</option>}
          {accounts.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select></label>
        <button className="quiet rail-search" disabled={account === null} onClick={event => search(false, event.currentTarget)}>Search archive</button>
      </div>
      <div className="chat-roster">
        <h2>Chats</h2>
        {accountError && <p role="alert" className="error">{accountError} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
        {!roster && account !== null && !accountError && <p className="note" role="status">Loading chats…</p>}
        <ul>{roster?.chats.map(item => <li key={item.chat}>
          <button className="chat" aria-current={activeChat === item.chat ? "true" : undefined}
            onClick={event => openChat(item.chat, event.currentTarget)}>
            <span className="avatar" aria-hidden="true">{item.name.trim().slice(0, 2).toLocaleUpperCase()}</span>
            <span className="chat-label"><strong>{item.name}</strong>
              <small>{item.account_name}{item.selected ? " · Selected" : ""}</small>
              {item.preview && <span className="chat-preview">{item.preview}</span>}
              {item.source_time !== null && <small>{dateTime(item.source_time)}</small>}
            </span>
          </button>
        </li>)}</ul>
        {roster?.chats.length === 0 && <p className="note">No chats are available yet.</p>}
        {roster?.next && <button className="quiet" onClick={() => setRosterAfter(roster.next)}>More chats</button>}
      </div>
      <div className="rail-actions">
        <button className="quiet" onClick={() => setView(view === "discovery" ? "archive" : "discovery")}>{view === "discovery" ? "Back to archive" : "Discover chats"}</button>
        <button className="quiet" onClick={() => setView(view === "work" ? "archive" : "work")}>{view === "work" ? "Back to archive" : "Capture status"}</button>
        <button className="quiet" onClick={() => setView(view === "profile" ? "archive" : "profile")}>{view === "profile" ? "Back to archive" : "Profile"}</button>
        <button className="quiet" onClick={() => setView(view === "settings" ? "archive" : "settings")}>{view === "settings" ? "Back to archive" : "Settings"}</button>
      </div>
    </nav>
    <div className="reader-body" data-active-view={view} ref={body}>
      {notice && <p className="note replay-notice" role="status">{notice}</p>}
      {error && <p className="error" role="alert">{error}</p>}
      {scope && <div className="reader-conversation" hidden={view !== "archive"}>
        <div className="conversation-toolbar">
          <button className="quiet compact-back" onClick={backToChats}>Back to chats</button>
          <button className="quiet" onClick={event => search(true, event.currentTarget)}>Search this chat</button>
        </div>
        <Conversation key={`${scope.account}:${scope.chat}`} grant={grant} scope={scope} sequence={effectiveTick} active={view === "archive"} lock={lock} mediaReady={mediaReady} />
      </div>}
      {view === "archive" && !scope && <section className="reader-welcome">
        <h1>Archive</h1>
        <p className="note">{roster?.chats.length ? "Choose a chat to open its conversation." : "Connected accounts will appear here."}</p>
        {!roster?.chats.length && <button className="primary" onClick={() => setView(accounts.length ? "discovery" : "settings")}>
          {accounts.length ? "Find chats to capture" : "Set up Telegram"}
        </button>}
      </section>}
      {view === "profile" && <AdministratorProfile grant={grant} lock={lock} />}
      {view === "settings" && <ReaderSettings grant={grant} sequence={sequence} preferences={preferences}
        onPreference={setPreferences} lock={lock} discover={() => setView("discovery")} />}
      {view === "discovery" && <Discovery grant={grant} sequence={sequence} lock={lock} initialAccount={account} />}
      {view === "work" && <WorkPanel backendKnown={connection === "Connected"} key={account ?? "all"} grant={grant} sequence={sequence} lock={lock} mediaReady={mediaReady} account={account} />}
      {searchOpened && account !== null && <div className="search-space" hidden={view !== "search"}>
        <div hidden={seek !== null}>
          <ArchiveSearch key={account} grant={grant} account={account} chat={activeChat} initialScope={searchInChat}
            tick={tick} lock={lock} active={view === "search" && !seek} openChat={openChat} back={backFromSearch} open={(hit, source) => {
              resultsScroll.current = body.current?.scrollTop ?? 0;
              returnToSearch.current = source;
              setSeek(hit);
            }} />
        </div>
        {seek && <div className="reader-conversation">
          <div className="conversation-toolbar"><button className="quiet" onClick={backToResults}>Back to search results</button></div>
          <Conversation key={seek.key} grant={grant} scope={{ account, chat: seek.anchor.chat }}
            hit={seek} active={view === "search"} sequence={tick} mediaReady={mediaReady} lock={lock} />
        </div>}
      </div>}
    </div>
  </main>;
}
