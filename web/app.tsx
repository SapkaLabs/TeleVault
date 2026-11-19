import { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import {
  authorize, followChanges, HttpError, loadSnapshot, ReplayReset, revoke,
  type BrowserGrant, type Chat, type ChatScope, type ReplayCursor, type Snapshot,
} from "./protocol";

import { TelegramSettings } from "./telegram-settings";
import { WorkPanel } from "./work";
import { useMediaClient } from "./media";
import { Discovery, SelectionControl } from "./discovery";

declare function takeBootstrap(): string;

type Access =
  | { kind: "opening" }
  | { kind: "locked" }
  | { kind: "open"; grant: BrowserGrant };

type Connection = "Connecting" | "Connected" | "Reconnecting" | "Refresh needed";

function sameChat(left: ChatScope, right: ChatScope | null) {
  return right !== null && left.account === right.account && left.chat === right.chat;
}

function isLocked(error: unknown) {
  return error instanceof HttpError && error.status === 401;
}

function App() {
  const [access, setAccess] = useState<Access>({ kind: "opening" });
  useEffect(() => {
    let active = true;
    authorize(takeBootstrap()).then(
      grant => { if (active) setAccess({ kind: "open", grant }); },
      () => { if (active) setAccess({ kind: "locked" }); },
    );
    return () => { active = false; };
  }, []);

  if (access.kind === "open") {
    return <Reader grant={access.grant} lock={() => setAccess({ kind: "locked" })} />;
  }

  return (
    <main className="entry">
      <div className="wordmark">TeleVault</div>
      {access.kind === "opening" ? <p role="status">Opening your archive…</p> : <>
        <h1>Archive locked</h1>
        <p>Open TeleVault.exe to access your archive in a new browser tab.</p>
      </>}
    </main>
  );
}

function Reader({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const mediaReady = useMediaClient(grant);
  const [view, setView] = useState<"archive" | "accounts" | "work" | "discovery">("archive");
  const [refreshNotice, setRefreshNotice] = useState("");
  const [retryRevision, setRetryRevision] = useState(0);
  const [chat, setChat] = useState<ChatScope | null>(null);
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const [connection, setConnection] = useState<Connection>("Connecting");
  const [error, setError] = useState("");
  const name = snapshot?.chats.find(item => sameChat(item, chat));

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let retry: number | undefined;
    let position: ReplayCursor | null = null;
    let failures = 0;
    let resnapshot = false;

    async function synchronize() {
      try {
        if (!position) {
          const view = await loadSnapshot(grant, chat, signal);
          if (signal.aborted) return;
          position = view.cursor;
          setSnapshot(view);
          if (resnapshot) {
            setRefreshNotice("The archive view refreshed after a gap in live updates.");
            resnapshot = false;
          }
        }
        await followChanges({
          grant,
          mark: position,
          signal,
          connected: () => setConnection("Connected"),
          changed: async next => {
            const view = await loadSnapshot(grant, chat, signal);
            if (!signal.aborted) {
              setSnapshot(view);
              position = next;
              failures = 0;
            }
          },
        });
      } catch (failure) {
        if (signal.aborted) return;
        if (isLocked(failure)) {
          lock();
          return;
        }
        if (failure instanceof ReplayReset) {
          position = null;
          resnapshot = true;
        }
      }
      if (!signal.aborted) {
        failures += 1;
        setConnection(failures < 3 ? "Reconnecting" : "Refresh needed");
        retry = window.setTimeout(synchronize, Math.min(8_000, resnapshot && failures === 1 ? 0 : 500 * 2 ** failures));
      }
    }

    void synchronize();
    return () => {
      controller.abort();
      window.clearTimeout(retry);
    };
  }, [grant, chat, lock, retryRevision]);
  function open(item: Chat) {
    if (sameChat(item, chat)) return;
    setError("");
    setSnapshot(current => current && { ...current, messages: [] });
    setChat({ account: item.account, chat: item.chat });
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

  return (
    <main className="archive">
      <header className="masthead">
        <span className="wordmark">TeleVault</span>
        <div className="session">
          <span className="connection" data-connected={connection === "Connected"} role="status">{connection}</span>
          {connection === "Refresh needed" && <button className="quiet" onClick={() => setRetryRevision(value => value + 1)}>Refresh archive</button>}
          <button className="quiet" onClick={() => setView(view === "accounts" ? "archive" : "accounts")}>{view === "accounts" ? "Back to archive" : "Telegram accounts"}</button>
          <button className="quiet" onClick={() => setView(view === "discovery" ? "archive" : "discovery")}>{view === "discovery" ? "Back to archive" : "Discover chats"}</button>
          <button className="quiet" onClick={() => setView(view === "work" ? "archive" : "work")}>{view === "work" ? "Back to archive" : "Archive work"}</button>
          <button className="quiet" onClick={lockTab}>Lock tab</button>
        </div>
      </header>
      {view === "accounts" ? <TelegramSettings grant={grant} cursor={snapshot?.cursor.sequence} lock={lock} />
        : view === "discovery" ? <Discovery grant={grant} sequence={snapshot?.cursor.sequence} lock={lock} />
        : view === "work" ? <WorkPanel grant={grant} sequence={snapshot?.cursor.sequence} lock={lock} mediaReady={mediaReady} /> : <>
      <nav className="chats" aria-label="Chats">
        <h2>Chats</h2>
        <ul>
          {snapshot?.chats.map(item => (
            <li key={`${item.account}:${item.chat}`}>
              <button className="chat" aria-current={sameChat(item, chat) ? "true" : undefined} onClick={() => open(item)}>
                <span>{item.name}</span>
                <small>{item.account_name}{item.selected ? " · Selected" : ""}</small>
              </button>
            </li>
          ))}
        </ul>
        {snapshot?.chats.length === 0 && <p className="note">No chats are available yet.</p>}
      </nav>
      <section className="conversation" aria-label="Conversation">
        {refreshNotice && <p className="note replay-notice" role="status">{refreshNotice}</p>}
        {name ? <>
          <header className="conversation-heading">
            <div>
              <h1>{name.name}</h1>
              <p>{name.account_name}</p>
            </div>
            <SelectionControl key={`${name.account}:${name.chat}`} grant={grant} item={name} lock={lock} />
          </header>
          {error && <p className="error" role="alert">{error}</p>}
          {snapshot?.migration && <p className="note" role="status">
            {snapshot.migration.successor_name
              ? `${snapshot.migration.predecessor_name} moved to ${snapshot.migration.successor_name}.`
              : "TeleVault could not verify the chat migration."}
            {snapshot.migration.state === "kept_unselected" && " The successor is unselected. Select it to continue capture."}
            {snapshot.migration.state === "needs_selection" && " Review chat selection before continuing capture."}
          </p>}
          {snapshot?.messages.length === 0 && <p className="empty">No archived messages yet.</p>}
          <ol className="messages" aria-label="Archived messages" aria-live="polite">
            {snapshot?.messages.map((message, index, messages) => {
              const migration = snapshot.migration;
              const sourceChanged = message.source_chat !== undefined
                && message.source_chat !== messages[index - 1]?.source_chat;
              const sourceName = message.source_chat === migration?.predecessor
                ? migration?.predecessor_name : migration?.successor_name;
              return <li key={message.id}>
                {sourceChanged && sourceName && <p className="note">{sourceName}</p>}
                {message.text}
              </li>;
            })}
          </ol>
        </> : <>
          <h1>Archive</h1>
          {error && <p className="error" role="alert">{error}</p>}
          <p className="note">{snapshot?.chats.length ? "Choose a chat to open its conversation." : "Connected accounts will appear here."}</p>
        </>}
      </section>
      </>}
    </main>
  );
}

const container = document.getElementById("app");
if (container) createRoot(container).render(<App />);
