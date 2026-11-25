import { useEffect, useState } from "react";
import { useDisplayTime } from "./display-time";
import { CopyMessageLink } from "./message-link";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { keyOf, loadMessageInformation, type Anchor, type Message, type MessageInformation } from "./reader-api";
import { contentLabel, MediaList } from "./reader-context";
import { AccountIdentity } from "./dashboard";
import { DesktopFileControls } from "./desktop-file-controls";

const origins: Record<MessageInformation["provenance"], string> = {
  legacy: "Imported archive", live: "Live capture", backfill: "History capture", reconciliation: "Reconciliation",
};

export function adjacentMessage(rows: Pick<Message, "anchor">[], selected: Anchor, by: -1 | 1) {
  const key = keyOf(selected);
  const index = rows.findIndex(row => keyOf(row.anchor) === key);
  return index < 0 ? undefined : rows[index + by]?.anchor;
}

type Actions = {
  show: (anchor: Anchor, sourceTopic?: number) => void; sender: () => void; history: (id: number) => void;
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
      local={{ grant, lock, onChecked: () => setRetry(value => value + 1) }} />}
  </>;
}

export function MessageFacts({ info, scope, ready, show, sender, history, local }: {
  info: MessageInformation; scope: ChatScope; ready: boolean;
  local?: { grant: BrowserGrant; lock: () => void; onChecked?: () => void };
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
      {(info.reply_to !== null || replied) && <><dt>Reply to</dt><dd>{replied?.anchor
        ? <button className="quiet" type="button" onClick={() => { if (replied.anchor) show(replied.anchor, replied.topic ?? undefined); }}>
          {replied.sender ?? "Replied-to message"}{replied.deleted ? " · Deleted in Telegram" : ""}</button>
        : <>Replied-to message unavailable{replied?.excerpt && <blockquote aria-label="Captured quote">{replied.excerpt}</blockquote>}</>}</dd></>}
      {forwarded && <><dt>Forward from</dt><dd>{forwarded.anchor
        ? <button className="quiet" type="button" onClick={() => {
          if (forwarded.anchor) show(forwarded.anchor, forwarded.topic ?? undefined);
        }}>{forwarded.source_name ?? "Original message"}</button>
        : forwarded.source_name ?? "Forward source unavailable"}</dd></>}
      {transcriptSources.length > 0 && <><dt>Transcript source</dt><dd>{transcriptSources.join(", ")}</dd></>}
    </dl>
    {local && <CopyMessageLink grant={local.grant} lock={local.lock} scope={scope} message={info.anchor.message} />}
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
        <MediaList items={[item]} account={scope.account} ready={ready} inline gallery playbackQueue={info.media}
          verify={local && info.can_verify_original ? { ...local, scope, message: info.anchor.message } : undefined} />
        <small className="note">{item.mime ?? contentLabel(item.kind)}</small>
        <details><summary>File ID</summary><code>{item.id}</code></details>
        {local && info.local_file_actions && item.state === "available" &&
          <DesktopFileControls access={{ ...local, scope, message: info.anchor.message }} media={item} />}
      </li>)}</ul>
    </section>}
  </div>;
}
