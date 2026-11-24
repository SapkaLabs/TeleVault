import { useEffect, useRef, useState } from "react";
import { useDisplayTime } from "./display-time";
import { copyArchiveLink, CopyMessageLink } from "./message-link";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { keyOf, loadMessageInformation, requestDesktopFileAction, verifyOriginal, type Anchor, type DesktopFileAction, type Media, type Message, type MessageInformation, type OriginalCheck } from "./reader-api";
import { contentLabel, MediaList } from "./reader-context";
import { AccountIdentity } from "./dashboard";

const origins: Record<MessageInformation["provenance"], string> = {
  legacy: "Imported archive", live: "Live capture", backfill: "History capture", reconciliation: "Reconciliation",
};

export function adjacentMessage(rows: Pick<Message, "anchor">[], selected: Anchor, by: -1 | 1) {
  const key = keyOf(selected);
  const index = rows.findIndex(row => keyOf(row.anchor) === key);
  return index < 0 ? undefined : rows[index + by]?.anchor;
}

type Actions = {
  show: (anchor: Anchor) => void; sender: () => void; history: (id: number) => void;
};

export function MessageInfoPanel({ grant, scope, message, revision, ready, lock, show, sender, history, previous, next }: {
  grant: BrowserGrant; scope: ChatScope; message: number; revision?: number; ready: boolean; lock: () => void;
  previous?: () => void; next?: () => void;
} & Actions) {
  const [info, setInfo] = useState<MessageInformation | null>(null);
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const operation = new AbortController();
    setError("");
    void loadMessageInformation(grant, scope, message, operation.signal).then(result => {
      if (!operation.signal.aborted) setInfo(result);
    }).catch((failure: unknown) => {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not read this message’s details.");
    });
    return () => operation.abort();
  }, [grant, scope.account, scope.chat, message, revision, retry, lock]);
  return <>
    <div className="peer-info-actions">
      <button type="button" className="quiet" disabled={!previous} onClick={previous}>Previous message</button>
      <button type="button" className="quiet" disabled={!next} onClick={next}>Next message</button>
    </div>
    {!info && !error && <p role="status">Loading message details…</p>}
    {error && <p role="alert" className="error">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {info && <MessageFacts info={info} scope={scope} ready={ready} show={show} sender={sender} history={history}
      local={{ grant, lock }} />}
  </>;
}

export function MessageFacts({ info, scope, ready, show, sender, history, local }: {
  info: MessageInformation; scope: ChatScope; ready: boolean;
  local?: { grant: BrowserGrant; lock: () => void };
} & Actions) {
  const { dateTime } = useDisplayTime();
  const transcriptSources = [...new Set(info.media.map(item => item.transcript?.source).filter(source => source !== undefined))];
  const replied = info.reply;
  const forwarded = info.forward;
  return <div className="message-information">
    <dl>
      <dt>Account</dt><dd>{info.account}</dd>
      <dt>Chat</dt><dd>{info.chat}</dd>
      <dt>Sender</dt><dd>{info.sender || info.source_sender ? <button className="quiet" type="button" onClick={sender}>
        {info.sender ?? "Sender details"}</button> : "Unknown sender"}</dd>
      {info.connected_author && <><dt>Connected account</dt><dd><AccountIdentity account={info.connected_author} /></dd></>}
      <dt>Sent</dt><dd>{dateTime(info.sent_at)}</dd>
      {info.edited_at !== null && <><dt>Edited</dt><dd>{dateTime(info.edited_at)}</dd></>}
      {info.deleted_at !== null && <><dt>Observed deleted</dt><dd>{dateTime(info.deleted_at)}</dd></>}
      <dt>Capture</dt><dd>{origins[info.provenance]} · {dateTime(info.observed_at)}</dd>
      {info.pin !== "none" && <><dt>Pin</dt><dd>{info.pin === "current" ? "Currently pinned" : "Previously pinned"}</dd></>}
      {info.reply_to !== null && <><dt>Reply to</dt><dd>{replied
        ? <button className="quiet" type="button" onClick={() => show(replied.anchor)}>{replied.sender ?? "Replied-to message"}</button>
        : "Replied-to message unavailable"}</dd></>}
      {forwarded && <><dt>Forward from</dt><dd>{forwarded.anchor
        ? <button className="quiet" type="button" onClick={() => { if (forwarded.anchor) show(forwarded.anchor); }}>{forwarded.source_name ?? "Original message"}</button>
        : forwarded.source_name ?? "Forward source unavailable"}</dd></>}
      {transcriptSources.length > 0 && <><dt>Transcript source</dt><dd>{transcriptSources.join(", ")}</dd></>}
    </dl>
    <CopyMessageLink scope={scope} message={info.anchor.message} />
    <button type="button" className="quiet" onClick={() => history(info.observation)}>View captured history</button>
    <details>
      <summary>Technical IDs</summary>
      <dl>
        <dt>Telegram chat</dt><dd><code>{info.source_chat}</code></dd>
        <dt>Telegram message</dt><dd><code>{info.anchor.message}</code></dd>
        {info.source_sender && <><dt>Telegram sender</dt><dd><code>{info.source_sender}</code></dd></>}
        {info.topic !== null && <><dt>Telegram topic</dt><dd><code>{info.topic}</code></dd></>}
        <dt>Archive account / chat</dt><dd><code>{scope.account} / {scope.chat}</code></dd>
        <dt>Observation</dt><dd><code>{info.observation}</code></dd>
        {info.content_observation !== info.observation && <><dt>Retained content observation</dt><dd><code>{info.content_observation}</code></dd></>}
      </dl>
    </details>
    {info.media.length > 0 && <section aria-label="Message attachments">
      <h3>Attachments</h3>
      <ul className="message-information-files">{info.media.map(item => <li key={item.id}>
        <MediaList items={[item]} account={scope.account} ready={ready} inline gallery playbackQueue={info.media} />
        <small className="note">{item.mime ?? contentLabel(item.kind)}</small>
        <details><summary>File ID</summary><code>{item.id}</code></details>
        {local && info.local_file_actions && item.state === "available" &&
          <DesktopFileControls {...local} scope={scope} message={info.anchor.message} media={item} />}
        {local && info.can_verify_original && (item.state === "available" || item.state === "repair") &&
          <VerifyOriginal {...local} scope={scope} message={info.anchor.message} media={item.id} />}
      </li>)}</ul>
    </section>}
  </div>;
}

const checkLabels: Record<OriginalCheck["state"], string> = {
  verified: "Original verified.",
  missing_object: "The original is missing from the archive volume.",
  volume_unavailable: "The archive volume is unavailable.",
  integrity_failed: "The original failed its integrity check.",
  changed: "The original changed during verification. Try again.",
};

function VerifyOriginal({ grant, lock, scope, message, media }: {
  grant: BrowserGrant; lock: () => void; scope: ChatScope; message: number; media: number;
}) {
  const [running, setRunning] = useState(false);
  const [status, setStatus] = useState("");
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function run() {
    const operation = new AbortController();
    active.current = operation;
    setRunning(true);
    setStatus("");
    try {
      const checked = await verifyOriginal(grant, scope, message, media, operation.signal);
      if (!operation.signal.aborted) {
        const dimensions = checked.width && checked.height ? ` ${checked.width} × ${checked.height}.` : "";
        setStatus(checkLabels[checked.state] + dimensions);
      }
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setStatus("Could not verify this original.");
    } finally {
      if (!operation.signal.aborted) setRunning(false);
    }
  }

  return <div className="desktop-file-controls">
    <button type="button" className="quiet" disabled={running} onClick={() => void run()}>
      {running ? "Verifying original…" : "Verify original"}
    </button>
    {status && <p className="note" role="status">{status}</p>}
  </div>;
}

function DesktopFileControls({ grant, lock, scope, message, media }: {
  grant: BrowserGrant; lock: () => void; scope: ChatScope; message: number; media: Media;
}) {
  const [command, setCommand] = useState<DesktopFileAction | null>(null);
  const [note, setNote] = useState("");
  const [error, setError] = useState("");
  const [path, setPath] = useState("");
  const active = useRef<AbortController | null>(null);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => { if (path) { input.current?.focus(); input.current?.select(); } }, [path]);

  async function run(action: DesktopFileAction) {
    active.current?.abort();
    const operation = new AbortController();
    active.current = operation;
    setCommand(action); setPath(""); setNote(""); setError("");
    try {
      const result = await requestDesktopFileAction(grant, scope, message, media.id, action, operation.signal);
      if (operation.signal.aborted) return;
      if (action === "copy_path" && result.path) {
        const copied = await copyArchiveLink(result.path, navigator.clipboard);
        if (operation.signal.aborted) return;
        if (copied.kind === "select") setPath(copied.link);
        else setNote("Archive path copied.");
      } else setNote(action === "open" ? "Sent to the Windows default app." : "Revealed in Windows Explorer.");
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(failure instanceof HttpError && failure.status === 404 ? "This local original is unavailable." : "Windows could not complete the file action.");
    } finally {
      if (!operation.signal.aborted) setCommand(null);
    }
  }

  return <div className="desktop-file-controls">
    <div className="peer-info-actions">
      <button type="button" className="quiet" disabled={command !== null} onClick={() => void run("copy_path")}>Copy archive path</button>
      {media.preview && <button type="button" className="quiet" disabled={command !== null} onClick={() => void run("open")}>Open on desktop</button>}
      <button type="button" className="quiet" disabled={command !== null} onClick={() => void run("reveal")}>Show in folder</button>
    </div>
    {note && <p role="status" className="note">{note}</p>}
    {error && <p role="alert" className="error">{error}</p>}
    {path && <input ref={input} aria-label="Managed archive path" readOnly value={path} />}
  </div>;
}
