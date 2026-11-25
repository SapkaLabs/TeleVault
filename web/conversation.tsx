import { Fragment, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import {
  keyOf, loadTimeline,
  type Anchor, type CalendarJump, type GalleryItem, type Hit, type Message, type Timeline, type TimelinePage, type Wallpaper,
} from "./reader-api";
import { contentLabel, MediaList, ObservationHistory } from "./reader-context";
import { ChatMedia } from "./shared-media";
import { lightboxQueue, MediaLightbox, type LightboxSelection } from "./media-lightbox";
import { useDisplayTime } from "./display-time";
import { albumReactionRows, groupAlbums, peerKind, sameSenderRun } from "./timeline-groups";
import { adjacentMessage, MessageInfoPanel } from "./message-information";
import { RichText, type TagLink } from "./rich-text";
import { EditMarker } from "./edit-marker";
import { MessageCard } from "./message-card";
import { ChatCalendar } from "./chat-calendar";
import { ReactionCard } from "./reactions";
import { TranscriptPanel } from "./transcripts";
import { WallpaperSurface } from "./reader-wallpaper";
import { PinStrip } from "./pinned-messages";
import { ForumTopics } from "./forum-topics";
import { PeerInfoPanel } from "./peer-information";
import { DetailRecovery } from "./detail-recovery";
import { copyEmojiAsText } from "./custom-emoji";
import { AccountIdentity } from "./dashboard";

type Context =
  | { kind: "details" | "media" }
  | { kind: "message"; key: Anchor }
  | { kind: "actor"; key: Anchor }
  | { kind: "transcript"; key: Anchor; recording: number }
  | { kind: "history"; key: Anchor; observation?: number };

type Scroll = { kind: "bottom" } | { kind: "focus"; key: string } | { kind: "keep"; key: string; offset: number; sent?: number };

function readingPosition(list: HTMLElement): Extract<Scroll, { kind: "keep" }> | null {
  const frame = list.getBoundingClientRect();
  const row = Array.from(list.querySelectorAll<HTMLElement>("[data-message]"))
    .find(element => element.getBoundingClientRect().bottom > frame.top);
  const key = row?.dataset.message;
  const stamp = row?.dataset.sent;
  return row && key ? { kind: "keep", key, offset: row.getBoundingClientRect().top - frame.top,
    sent: stamp === undefined ? undefined : Number(stamp) } : null;
}

function orderedRows(prior: Message[], received: Message[], direction: "before" | "after") {
  const overwritten = new Map(received.map(row => [keyOf(row.anchor), row]));
  const known = new Set(prior.map(row => keyOf(row.anchor)));
  const existing = prior.map(row => overwritten.get(keyOf(row.anchor)) ?? row);
  const fresh = received.filter(row => !known.has(keyOf(row.anchor)));
  return direction === "before" ? [...fresh, ...existing] : [...existing, ...fresh];
}

export function Conversation({
  grant, scope, sequence, lock, mediaReady, active, hit, message, recording, observation, expandTranscripts, restore, wallpaper, topic,
  openMessage, openRecording, openChat, openExport, openChanges, openTopic, openAllMessages, openHistoryFilter, reportContext, resize, tagLink,
}: {
  grant: BrowserGrant;
  scope: ChatScope;
  sequence?: number;
  lock: () => void;
  mediaReady: boolean;
  wallpaper: Wallpaper;
  hit?: Hit;
  message?: number;
  recording?: number;
  observation?: number;
  topic?: number;
  expandTranscripts: boolean;
  restore?: Anchor & { offset: number };
  openMessage: (anchor: Anchor, keepTopic?: boolean) => void;
  openRecording: (anchor: Anchor, recording: number, keepTopic?: boolean) => void;
  openChat: (chat: ChatScope["chat"]) => void;
  openExport: () => void;
  openChanges: () => void;
  openTopic: (id: number) => void;
  openAllMessages: () => void;
  openHistoryFilter: (kind: "edited" | "deleted") => void;
  tagLink: TagLink;
  reportContext: (open: boolean) => void;
  resize: ReactNode;
  active: boolean;
}) {
  const { dateTime, day, label, zone } = useDisplayTime();
  const [state, setState] = useState<Timeline | null>(null);
  const playbackQueue = useMemo(() => state?.rows.filter(row => !row.deleted).flatMap(row => row.media) ?? [], [state]);
  const [context, setContext] = useState<Context | null>(
    recording !== undefined && message !== undefined
      ? { kind: "transcript", key: { chat: scope.chat, message }, recording }
      : observation !== undefined && message !== undefined
        ? { kind: "history", key: { chat: scope.chat, message }, observation }
        : hit?.deleted ? { kind: "history", key: hit.anchor, observation: hit.observation } : null,
  );
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(true);
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set(message === undefined ? [] : [keyOf({ chat: scope.chat, message })]));
  const [retry, setRetry] = useState(0);
  const stateRef = useRef<Timeline | null>(null);
  const pending = useRef<AbortController | null>(null);
  const list = useRef<HTMLDivElement>(null);
  const restoration = useRef<Scroll | null>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const contextTitle = useRef<HTMLHeadingElement>(null);
  const [unseen, setUnseen] = useState(0);
  const [away, setAway] = useState(false);
  const [visibleTime, setVisibleTime] = useState<number | null>(null);
  const [calendar, setCalendar] = useState<{ day: string | null; trigger: HTMLElement } | null>(null);
  const [calendarNotice, setCalendarNotice] = useState("");
  const [lightbox, setLightbox] = useState<LightboxSelection | null>(null);
  const seen = useRef<Anchor | null>(null);
  const action = useRef<((page: TimelinePage, mode: "replace" | "before" | "after" | "refresh") => void) | null>(null);

  useEffect(() => {
    if (!active || !mediaReady) setLightbox(null);
  }, [active, mediaReady]);

  function zoom(items: GalleryItem[], selected: number, trigger: HTMLButtonElement) {
    const queue = mediaReady && lightboxQueue(items, selected);
    if (queue) setLightbox({ ...queue, trigger });
  }

  function zoomMessage(selected: number, trigger: HTMLButtonElement) {
    const items = state?.rows.filter(row => !row.deleted).flatMap(row => row.media.map(media => ({
      anchor: row.anchor, sender: row.sender, sent_at: row.sent_at, caption: row.text, entities: row.entities,
      deleted_at: null, media,
    }))) ?? [];
    zoom(items, selected, trigger);
  }

  useEffect(() => {
    if (!active) return;
    function read(page: TimelinePage, mode: "replace" | "before" | "after" | "refresh") {
      pending.current?.abort();
      const controller = new AbortController();
      pending.current = controller;
      setError("");
      if (mode !== "refresh") setLoading(true);
      void loadTimeline(grant, scope, page, controller.signal, seen.current ?? undefined, topic).then(result => {
        if (controller.signal.aborted || result.account !== scope.account || result.chat !== scope.chat) return;
        const prior = stateRef.current;
        const position = list.current && readingPosition(list.current);
        const preserve = mode !== "replace" && page.page !== "latest";
        restoration.current = preserve ? position
          : !prior && restore && page.page === "around" ? { kind: "keep", key: keyOf(restore), offset: restore.offset }
          : page.page === "around" ? { kind: "focus", key: keyOf(page.anchor) } : { kind: "bottom" };
        if (prior && mode === "before") {
          result = { ...result, emoji: { ...prior.emoji, ...result.emoji },
            rows: orderedRows(prior.rows, result.rows, "before"), newer: prior.newer };
        } else if (prior && mode === "after") {
          result = { ...result, emoji: { ...prior.emoji, ...result.emoji },
            rows: orderedRows(prior.rows, result.rows, "after"), older: prior.older };
        } else if (prior && mode === "refresh" && page.page === "around") {
          const updates = new Map(result.rows.map(row => [keyOf(row.anchor), row]));
          result.rows = prior.rows.map(row => updates.get(keyOf(row.anchor)) ?? row);
          result.emoji = { ...prior.emoji, ...result.emoji };
          result.older = prior.older;
          const last = result.rows.at(-1);
          result.newer = Boolean(result.newest && last && keyOf(last.anchor) !== keyOf(result.newest));
        }
        stateRef.current = result;
        setState(result);
        if (!seen.current || page.page === "latest") {
          seen.current = result.newest;
          setUnseen(0);
        } else setUnseen(result.arrivals ?? 0);
      }).catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else if (failure instanceof HttpError && failure.status === 404) setError("This archive location is unavailable.");
        else setError("Could not load the conversation. Try again.");
      }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    }

    action.current = read;
    const frame = list.current;
    const prior = stateRef.current;
    if (!prior) {
      const anchor = restore ? { chat: restore.chat, message: restore.message }
        : message === undefined ? null : { chat: scope.chat, message };
      read(anchor ? { page: "around", anchor } : { page: "latest" }, "replace");
    }
    else {
      const focused = frame?.contains(document.activeElement) ?? false;
      const following = !prior.newer && !focused && (frame && frame.clientHeight > 0 && frame.scrollHeight - frame.clientHeight - frame.scrollTop < 36);
      const visible = frame?.clientHeight ? readingPosition(frame) : null;
      const anchor = visible?.kind === "keep" ? prior.rows.find(row => keyOf(row.anchor) === visible.key)?.anchor : prior.rows[0]?.anchor;
      read(following || !anchor ? { page: "latest" } : { page: "around", anchor }, "refresh");
    }
    return () => pending.current?.abort();
  }, [grant, scope.account, scope.chat, sequence, lock, message, restore, retry, active, topic]);

  useLayoutEffect(() => {
    const frame = list.current;
    const restore = restoration.current;
    restoration.current = null;
    if (!frame || !restore || !frame.clientHeight) return;
    if (restore.kind === "bottom") {
      frame.scrollTop = frame.scrollHeight;
      setAway(false);
      return;
    }
    const row = Array.from(frame.querySelectorAll<HTMLElement>("[data-message]"))
      .find(item => item.dataset.message === restore.key);
    if (!row) return;
    if (restore.kind === "focus") {
      row.scrollIntoView({ block: "center" });
      row.focus({ preventScroll: true });
    } else {
      frame.scrollTop += row.getBoundingClientRect().top - frame.getBoundingClientRect().top - restore.offset;
    }
  }, [state]);

  function followReadingPosition() {
    const frame = list.current;
    if (!frame) return;
    const scrolledUp = frame.scrollHeight - frame.clientHeight - frame.scrollTop >= 36;
    setAway(scrolledUp);
    setVisibleTime(readingPosition(frame)?.sent ?? null);
    if (!scrolledUp && !stateRef.current?.newer) {
      seen.current = stateRef.current?.newest ?? null;
      setUnseen(0);
    }
  }

  useLayoutEffect(() => { if (context) contextTitle.current?.focus(); }, [context]);
  useEffect(() => {
    reportContext(context !== null);
    return () => reportContext(false);
  }, [context, reportContext]);

  function open(section: Context, trigger: HTMLElement) {
    returnFocus.current = trigger;
    setContext(section);
  }

  function close() {
    if (context?.kind === "transcript" || (context?.kind === "history" && observation !== undefined)) {
      openMessage(context.key, true);
      return;
    }
    setContext(null);
    const trigger = returnFocus.current;
    window.requestAnimationFrame(() => (trigger?.isConnected ? trigger : list.current)?.focus({ preventScroll: true }));
  }

  function expand(row: Message) {
    const key = keyOf(row.anchor);
    setExpanded(current => {
      const updated = new Set(current);
      if (updated.has(key)) updated.delete(key);
      else updated.add(key);
      return updated;
    });
  }

  function go(page: TimelinePage, mode: "replace" | "before" | "after" = "replace") {
    action.current?.(page, mode);
  }

  function showInChat(anchor: Anchor) {
    setContext(null);
    if (anchor.chat === scope.chat && anchor.message === message && recording === undefined && observation === undefined)
      go({ page: "around", anchor });
    else openMessage(anchor);
  }

  function showDetails(trigger: HTMLButtonElement) {
    if (context?.kind === "details") close();
    else open({ kind: "details" }, trigger);
  }

  const selection = context?.kind === "message" ? context.key : null;
  const previousInfo = state && selection ? adjacentMessage(state.rows, selection, -1) : undefined;
  const nextInfo = state && selection ? adjacentMessage(state.rows, selection, 1) : undefined;
  function selectInfo(anchor: Anchor | undefined) {
    if (!anchor) return;
    setContext({ kind: "message", key: anchor });
  }

  function openCalendar(stamp: number | null, trigger: HTMLElement) {
    setCalendar({ day: stamp === null ? null : day(stamp), trigger });
  }

  function cancelCalendar() {
    setCalendar(null);
    window.requestAnimationFrame(() => calendar?.trigger.focus({ preventScroll: true }));
  }

  function jumpToCalendarResult({ anchor, following_day, sent_at }: CalendarJump) {
    if (!anchor) return;
    setCalendar(null);
    setCalendarNotice(following_day && sent_at !== null
      ? `No captured messages on that date. Showing the next captured day, ${label(sent_at)}.` : "");
    setExpanded(current => new Set([...current, keyOf(anchor)]));
    go({ page: "around", anchor });
  }

  const first = state?.rows[0];
  const last = state?.rows.at(-1);
  const migration = state?.migration;
  const verifiedMigration = migration && migration.successor !== null && migration.state !== "unverified" && migration.state !== "needs_selection"
    ? migration : null;
  function renderReactions(row: Message) {
    if (!row.reactions || !row.reactions.counts.length && !row.reactions.earlier) return null;
    const fallbacks = new Map((row.entities ?? []).filter(entity => entity.kind === "custom_emoji" && entity.value && row.text)
      .map(entity => [entity.value!, row.text!.slice(entity.offset, entity.offset + entity.length)]));
    return <ReactionCard key={keyOf(row.anchor)} snapshot={row.reactions} grant={grant} account={scope.account}
      anchor={row.anchor} lock={lock} emoji={{ account: scope.account, assets: state?.emoji, ready: mediaReady }} fallbacks={fallbacks} />;
  }

  function renderMessage(row: Message, index: number, rows: Message[], albumTile = false) {
    const emoji = { account: scope.account, assets: state?.emoji, ready: mediaReady };
    const key = keyOf(row.anchor);
    const prior = rows[index - 1];
    const starts = !sameSenderRun(prior, row, day);
    const ends = !sameSenderRun(row, rows[index + 1], day);
    const separator = row.sent_at !== null && (!prior || prior.sent_at === null || day(prior.sent_at) !== day(row.sent_at)) ? label(row.sent_at) : null;
    const boundary = migration?.successor !== null && row.anchor.chat !== prior?.anchor.chat;
    const sourceName = row.anchor.chat === verifiedMigration?.predecessor ? verifiedMigration.predecessor_name : verifiedMigration?.successor_name;
    const sender = row.outgoing === true ? "You" : row.sender ?? "Unknown sender";
    const forward = row.forward;
    const service = row.detail?.kind === "service";
    return <Fragment key={key}>
      {separator && !albumTile && <li className="message-day"><button onClick={event => openCalendar(row.sent_at, event.currentTarget)}>
        {separator}</button></li>}
      <li data-message={key} data-sent={row.sent_at ?? undefined} data-outgoing={row.outgoing === true} data-run-start={starts}
        data-service={service} data-info-selected={selection !== null && keyOf(selection) === key} tabIndex={-1}>
        {boundary && sourceName && !albumTile && <p className="note">{sourceName}</p>}
        <div className="message-meta">{(service || starts || albumTile) && (row.sender || row.sender_key)
          ? <button className="message-time" onClick={event => open({ kind: "actor", key: row.anchor }, event.currentTarget)}>{sender}</button>
          : <strong className={starts || albumTile ? undefined : "visually-hidden"}>{sender}</strong>}
          {(starts || albumTile) && row.connected_author && <span className="connected-author" title="Connected Telegram account">
            <AccountIdentity account={row.connected_author} />
          </span>}
          <button className="message-time" title={zone}
            aria-label={`Message details, ${dateTime(row.sent_at)}`}
            onClick={event => open({ kind: "message", key: row.anchor }, event.currentTarget)}>{dateTime(row.sent_at)}</button>
        </div>
        {!service && !albumTile && ends && row.outgoing !== true && state?.summary.peer_kind === "group" &&
          <span className="avatar message-avatar" aria-hidden="true">{sender.trim().slice(0, 2).toLocaleUpperCase()}</span>}
        {row.reply && <button className="message-quote" onClick={() => row.reply && openMessage(row.reply.anchor)}>
          <strong>{row.reply.sender ?? "Replied-to message"}{row.reply.deleted ? " · Deleted in Telegram" : ""}</strong>
          {row.reply.excerpt && <span>{row.reply.excerpt}</span>}
        </button>}
        {row.reply_to !== null && !row.reply && <p className="note">Replied-to message unavailable</p>}
        {forward && (forward.anchor
          ? <button className="forwarded-source" onClick={() => forward.anchor && openMessage(forward.anchor)}>
            Forwarded from {forward.source_name}
          </button>
          : <p className="note">{forward.source_name ? `Forwarded from ${forward.source_name} · Original unavailable` : "Forwarded message"}</p>)}
        {row.deleted ? <strong>{service ? "Service event deleted in Telegram"
          : row.deleted_media_kind ? `Deleted ${contentLabel(row.deleted_media_kind).toLowerCase()}` : "Deleted in Telegram"}</strong>
          : !service && row.text && <RichText text={row.text} entities={row.entities} tagLink={tagLink} emoji={emoji} />}
        {!row.deleted && row.detail && <MessageCard detail={row.detail} observed={row.detail_observed_at ?? row.observed_at}
          changed={row.detail_changed} media={row.media} account={scope.account} ready={mediaReady}
          poll={row.poll_history_available || !row.detail_recovered
            ? { grant, account: scope.account, anchor: row.anchor, lock, revision: sequence } : undefined} />}
        {!row.deleted && row.detail_recovered_at != null &&
          <p className="note">Details recovered {dateTime(row.detail_recovered_at)}</p>}
        {row.deleted && row.observed_at !== null && <button type="button" className="message-time"
          onClick={event => open({ kind: "message", key: row.anchor }, event.currentTarget)}>
          Observed deleted {dateTime(row.observed_at)}
        </button>}
        {!row.deleted && <MediaList items={row.media} account={scope.account} ready={mediaReady}
          inline={row.detail?.kind !== "web_preview" && row.detail?.kind !== "location"}
          zoom={(item, trigger) => zoomMessage(item.id, trigger)}
          playbackQueue={playbackQueue}
          transcripts={{ grant, lock, anchor: row.anchor, expandAll: expandTranscripts }} />}
        {row.deleted && <button className="quiet" aria-expanded={expanded.has(key)} onClick={() => expand(row)}>
          {expanded.has(key) ? "Hide retained content" : "Show retained content"}
        </button>}
        {row.deleted && expanded.has(key) && <ObservationHistory grant={grant} account={scope.account} anchor={row.anchor}
          highlighted={hit?.observation} latestContent mediaReady={mediaReady} lock={lock} sequence={sequence} />}
        {!albumTile && renderReactions(row)}
        {!row.deleted && row.edited_at !== null ? <EditMarker key={row.observation} grant={grant} account={scope.account}
          row={row} lock={lock} history={event => open({ kind: "history", key: row.anchor, observation: row.observation }, event.currentTarget)} />
        : (row.deleted || row.revisions > 1) && <button className="quiet"
          onClick={event => open({ kind: "history", key: row.anchor, observation: row.observation }, event.currentTarget)}>
          View captured history
        </button>}
      </li>
    </Fragment>;
  }
  return <div className="conversation-space" data-context={context !== null} data-history={context?.kind === "history"} onCopy={copyEmojiAsText}>
    <section className="conversation" aria-label="Conversation">
      {active && <WallpaperSurface wallpaper={wallpaper} />}
      <header className="conversation-heading">
        <div><h1 tabIndex={-1} data-page-heading>{state
          ? <button className="conversation-name" type="button" aria-expanded={context?.kind === "details"}
            onClick={event => showDetails(event.currentTarget)}>{state.summary.name}</button> : "Conversation"}</h1>
          {state && <p>{peerKind(state.summary.peer_kind)} · {state.summary.account_name}</p>}</div>
        {state && <div className="conversation-actions">
          <button className="quiet" aria-expanded={context?.kind === "details"} onClick={event => showDetails(event.currentTarget)}>Details</button>
          <button className="quiet" onClick={event => open({ kind: "media" }, event.currentTarget)}>Media</button>
        </div>}
      </header>
      {active && <ForumTopics grant={grant} scope={scope} selected={topic} resolved={state ? state.topic ?? null : undefined}
        revision={sequence} mediaReady={mediaReady} lock={lock} open={openTopic} all={openAllMessages} />}
      {active && <PinStrip grant={grant} scope={scope} revision={sequence} lock={lock} jump={showInChat} />}
      {error && <p className="error" role="alert">{error} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry conversation</button></p>}
      {calendarNotice && <p className="note calendar-notice" role="status">{calendarNotice}</p>}
      {verifiedMigration && <div className="note migration">
        <span>{verifiedMigration.predecessor_name} moved to {verifiedMigration.successor_name}.</span>
        {verifiedMigration.state === "kept_unselected" && <span>Successor capture is unselected.</span>}
        {scope.chat !== verifiedMigration.predecessor && <button className="quiet"
          onClick={() => openChat(verifiedMigration.predecessor)}>Open predecessor</button>}
        {scope.chat !== verifiedMigration.successor && <button className="quiet" onClick={() => {
          if (verifiedMigration.successor !== null) openChat(verifiedMigration.successor);
        }}>Open successor</button>}
      </div>}
      {state && <div className="floating-date">
        <button aria-label="Open chat calendar" className="quiet" onClick={event => openCalendar(visibleTime, event.currentTarget)}>
          {visibleTime === null ? "Jump to date" : label(visibleTime)}
        </button>
      </div>}
      <div className="timeline" ref={list} tabIndex={0} aria-label="Message timeline" aria-busy={loading} onScroll={followReadingPosition}>
        {state?.older && first && <button className="quiet page-messages" disabled={loading}
          onClick={() => go({ page: "before", anchor: first.anchor }, "before")}>Load earlier messages</button>}
        {state && !state.older && first && <p className="note timeline-boundary">Start of retained history. Earlier Telegram messages may be unavailable.</p>}
        {!state && loading && <p role="status">Loading conversation…</p>}
        {state?.rows.length === 0 && <p className="empty">No archived messages yet.</p>}
        <ol className="messages" aria-label="Archived messages">
          {state && groupAlbums(state.rows).map(group => {
            const top = group.rows[0];
            if (!top) return null;
            if (group.rows.length === 1) return renderMessage(top, group.start, state.rows);
            const prior = state.rows[group.start - 1];
            const newDay = top.sent_at !== null && (prior?.sent_at == null || day(top.sent_at) !== day(prior.sent_at));
            const reactionRows = albumReactionRows(group.rows);
            return <Fragment key={keyOf(top.anchor)}>
              {newDay && top.sent_at !== null && <li className="message-day">
                <button onClick={event => openCalendar(top.sent_at, event.currentTarget)}>{label(top.sent_at)}</button></li>}
              <li className="media-album" data-outgoing={top.outgoing === true} aria-label={`Album, ${group.rows.length} messages`}>
                <ol className="album-tiles" data-size={Math.min(group.rows.length, 5)}>
                  {group.rows.map((row, index) => renderMessage(row, group.start + index, state.rows, true))}
                </ol>
                {reactionRows.length > 0 && <div className="album-reactions" role="group" aria-label="Album reactions">
                  {reactionRows.map(row => reactionRows.length === 1 ? renderReactions(row) :
                    <div key={keyOf(row.anchor)}><span className="note">Message {row.anchor.message}</span>{renderReactions(row)}</div>)}
                </div>}
              </li>
            </Fragment>;
          })}
        </ol>
        {state?.newer && last && <button className="quiet page-messages" disabled={loading}
          onClick={() => go({ page: "after", anchor: last.anchor }, "after")}>Load newer messages</button>}
      </div>
      {(away || state?.newer || unseen > 0) && <button className="primary newest" onClick={() => go({ page: "latest" })}>
        Go to newest{unseen > 0 && ` · ${unseen > 99 ? "99+" : unseen} unseen`}
      </button>}
      {calendar && active && <ChatCalendar initialDay={calendar.day} grant={grant} scope={scope} revision={sequence} lock={lock} topic={topic}
        cancel={cancelCalendar} jump={jumpToCalendarResult} />}
    </section>
    {context && <aside id="viewer-details" className="reader-context" aria-label="Conversation context" onKeyDown={event => {
      if (event.key === "Escape" && !event.defaultPrevented) { event.preventDefault(); close(); }
      if (context.kind !== "message" || event.target instanceof HTMLInputElement ||
          event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
      event.preventDefault();
      selectInfo(event.key === "ArrowUp" ? previousInfo : nextInfo);
    }}>
      {context.kind !== "history" && resize}
      <button className="quiet" onClick={close}>Back to conversation</button>
      <h2 tabIndex={-1} ref={contextTitle}>{context.kind === "history" ? "Captured history"
        : context.kind === "media" ? "Shared media" : context.kind === "message" ? "Message details"
          : context.kind === "actor" ? "Sender details" : context.kind === "transcript" ? "Recording transcript"
            : state?.topic ? "Topic details" : "Chat details"}</h2>
      {active && context.kind === "actor" && <PeerInfoPanel key={keyOf(context.key)} grant={grant}
        scope={{ account: scope.account, chat: context.key.chat }} message={context.key.message} revision={sequence} lock={lock} />}
      {active && context.kind === "message" && <MessageInfoPanel key={keyOf(context.key)} grant={grant} revision={sequence}
        scope={{ account: scope.account, chat: context.key.chat }} message={context.key.message} ready={mediaReady} lock={lock}
        show={showInChat} sender={() => setContext({ kind: "actor", key: context.key })}
        history={id => setContext({ kind: "history", key: context.key, observation: id })}
        previous={previousInfo && (() => selectInfo(previousInfo))} next={nextInfo && (() => selectInfo(nextInfo))} />}
      {active && context.kind === "message" && state?.rows.filter(row => row.album && keyOf(row.anchor) === keyOf(context.key))
        .map(renderReactions)}
      {context.kind === "details" && state && <>
        {active && <PeerInfoPanel grant={grant} scope={scope} topic={topic} revision={sequence} lock={lock}
          first={anchor => { close(); go({ page: "around", anchor }); }} media={() => setContext({ kind: "media" })}
          edited={() => openHistoryFilter("edited")} deleted={() => openHistoryFilter("deleted")} />}
        <dl>
          <dt>Capture</dt><dd>{state.summary.selected ? "Selected" : "Unselected"}</dd>
          <dt>Selection revision</dt><dd>Desired {state.summary.desired_revision} · Applied {state.summary.applied_revision}</dd>
        </dl>
        {active && state.summary.selected && <DetailRecovery key={`${scope.account}/${scope.chat}`} grant={grant} scope={scope} lock={lock} />}
        <button className="quiet" type="button" onClick={openExport}>Export chat</button>
        <button className="quiet" type="button" onClick={openChanges}>What changed in this chat</button>
      </>}
      {active && context.kind === "media" && <ChatMedia grant={grant} scope={scope} ready={mediaReady} sequence={sequence}
        lock={lock} openRecording={(anchor, recording) => openRecording(anchor, recording, false)} zoom={zoom} open={showInChat} />}
      {active && context.kind === "transcript" && <TranscriptPanel access={{ grant, lock, anchor: context.key }}
        account={scope.account} recording={context.recording} summary={sequence}
        renderRecording={item => <MediaList items={[item]} account={scope.account} ready={mediaReady} />} />}
      {active && context.kind === "history" && <ObservationHistory key={keyOf(context.key)} grant={grant} sequence={sequence}
        account={scope.account} anchor={context.key} highlighted={context.observation} startAt={observation} mediaReady={mediaReady} lock={lock}
        tagLink={tagLink} />}
    </aside>}
    {active && mediaReady && lightbox && <MediaLightbox account={scope.account} selection={lightbox}
      close={() => setLightbox(null)} tagLink={tagLink} show={showInChat} />}
  </div>;
}
