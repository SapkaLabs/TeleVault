import { Fragment, useEffect, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import {
  keyOf, loadTimeline,
  type Anchor, type CalendarJump, type GalleryItem, type Hit, type Message, type Timeline, type TimelinePage, type Wallpaper,
} from "./reader-api";
import { contentLabel, MediaList, ObservationHistory } from "./reader-context";
import { ChatMedia, type GalleryPosition } from "./shared-media";
import { lightboxQueue, MediaLightbox, type LightboxSelection } from "./media-lightbox";
import { useDisplayTime } from "./display-time";
import { albumReactionRows, groupAlbums, peerKind, sameSenderRun } from "./timeline-groups";
import { atTimelineBottom, canFollowNewest, deliverTimeline, refreshLoadedTimeline, unseenLabel, type TimelineLoadMode } from "./timeline-delivery";
import { readerRequests } from "./reader-requests";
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
import { deletedJumpTarget, deletedMessageKey, type DeletedMessageExpansions } from "./deleted-message-expansion";
import { timelineKey, viewerKey } from "./viewer-keys";
import type { ReaderRoute } from "./reader-route";
import { useRouteOverlay } from "./viewer-overlays";
import { useViewerAdministrator } from "./viewer-access";

type Context =
  | { kind: "details" }
  | { kind: "message"; key: Anchor }
  | { kind: "actor"; key: Anchor }
  | { kind: "transcript"; key: Anchor; recording: number }
  | { kind: "history"; key: Anchor; observation?: number };
const galleryContext = { kind: "media" } as const;

type Scroll = { kind: "bottom" } | { kind: "focus"; key: string } | { kind: "keep"; key: string; offset: number; sent?: number };
type TimelineFailure = { page: TimelinePage; mode: TimelineLoadMode; message: string };

function readingPosition(list: HTMLElement): Extract<Scroll, { kind: "keep" }> | null {
  const frame = list.getBoundingClientRect();
  const row = Array.from(list.querySelectorAll<HTMLElement>("[data-message]"))
    .find(element => element.getBoundingClientRect().bottom > frame.top);
  const key = row?.dataset.message;
  const stamp = row?.dataset.sent;
  return row && key ? { kind: "keep", key, offset: row.getBoundingClientRect().top - frame.top,
    sent: stamp === undefined ? undefined : Number(stamp) } : null;
}

export function Conversation({
  grant, scope, route, sequence, lock, mediaReady, active, hit, message, recording, observation, expandTranscripts, restore, restoringEntry, wallpaper, topic,
  deletedExpansions: { opened, remember },
  gallery, restoreGallery, openGallery, closeGallery,
  openMessage, openRecording, openChat, openExport, openChanges, openTopic, openAllMessages, openHistoryFilter, reportContext, resize, tagLink,
}: {
  grant: BrowserGrant;
  scope: ChatScope;
  route: ReaderRoute;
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
  restoringEntry: boolean;
  deletedExpansions: DeletedMessageExpansions;
  gallery: boolean;
  restoreGallery?: GalleryPosition;
  openGallery: () => void;
  closeGallery: () => void;
  openMessage: (anchor: Anchor, sourceTopic?: number) => void;
  openRecording: (anchor: Anchor, recording: number, sourceTopic?: number) => void;
  openChat: (chat: ChatScope["chat"]) => void;
  openExport: (trigger: HTMLButtonElement) => void;
  openChanges: () => void;
  openTopic: (id: number) => void;
  openAllMessages: () => void;
  openHistoryFilter: (kind: "edited" | "deleted") => void;
  tagLink: TagLink;
  reportContext: (open: boolean) => void;
  resize: ReactNode;
  active: boolean;
}) {
  const administrator = useViewerAdministrator();
  const { dateTime, day, label, zone } = useDisplayTime();
  const [state, setState] = useState<Timeline | null>(null);
  const playbackQueue = useMemo(() => state?.rows.filter(row => !row.deleted).flatMap(row => row.media) ?? [], [state]);
  const [localContext, setContext] = useState<Context | null>(
    recording !== undefined && message !== undefined
      ? { kind: "transcript", key: { chat: scope.chat, message }, recording }
      : observation !== undefined && message !== undefined
        ? { kind: "history", key: { chat: scope.chat, message }, observation }
        : hit?.deleted ? { kind: "history", key: hit.anchor, observation: hit.observation } : null,
  );
  const context = gallery ? galleryContext : localContext;
  const contextKind = context?.kind;
  const contextOpen = contextKind !== undefined;
  const [failure, setFailure] = useState<TimelineFailure | null>(null);
  const [loading, setLoading] = useState(true);
  const [requests] = useState(readerRequests);
  const [completed, setCompleted] = useState(0);
  const stateRef = useRef<Timeline | null>(null);
  const observedSequence = useRef(sequence);
  const list = useRef<HTMLDivElement>(null);
  const restoration = useRef<Scroll | null>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const galleryButton = useRef<HTMLButtonElement>(null);
  const contextTitle = useRef<HTMLHeadingElement>(null);
  const [unseen, setUnseen] = useState(0);
  const [away, setAway] = useState(false);
  const [visibleTime, setVisibleTime] = useState<number | null>(null);
  const [calendar, setCalendar] = useRouteOverlay<{ day: string | null; trigger: HTMLElement }>(route);
  const [calendarNotice, setCalendarNotice] = useState<{ target: Anchor; text: string } | null>(null);
  const [lightbox, setLightbox] = useRouteOverlay<LightboxSelection>(route);
  const seen = useRef<Anchor | null>(null);
  const action = useRef<{ read: (page: TimelinePage, mode: TimelineLoadMode) => void; refresh: () => void } | null>(null);

  useEffect(() => {
    if (!active || !mediaReady) setLightbox(null);
  }, [active, mediaReady, setLightbox]);

  function zoom(items: GalleryItem[], selected: number, trigger: HTMLButtonElement) {
    const queue = mediaReady && lightboxQueue(items, selected);
    if (queue) setLightbox({ ...queue, trigger });
  }

  function zoomMessage(selected: number, trigger: HTMLButtonElement) {
    const items = state?.rows.filter(row => !row.deleted).flatMap(row => row.media.map(media => ({
      anchor: row.anchor, sender: row.sender, sent_at: row.sent_at, caption: row.text, entities: row.entities,
      deleted_at: null, media, topic: state.topic,
    }))) ?? [];
    zoom(items, selected, trigger);
  }

  useEffect(() => {
    if (!active) return;
    function followingNewest(prior: Timeline | null) {
      const frame = list.current;
      const focused = frame?.contains(document.activeElement) ?? false;
      return canFollowNewest(frame, prior?.newer ?? false, focused);
    }

    async function read(page: TimelinePage, mode: TimelineLoadMode) {
      const signal = requests.begin();
      const readSince = seen.current;
      setFailure(null);
      if (mode !== "refresh") setLoading(true);

      async function load(position: TimelinePage) {
        signal.throwIfAborted();
        const received = await loadTimeline(grant, scope, position, signal, readSince ?? undefined, topic);
        if (received.account !== scope.account || received.chat !== scope.chat) throw new Error("Unexpected timeline scope.");
        return received;
      }

      try {
        const primary = await load(page);
        if (signal.aborted) return;
        const prior = stateRef.current;
        const topicChanged = prior !== null && (prior.topic ?? null) !== (primary.topic ?? null);
        const deliveryMode = mode === "refresh" && topicChanged ? "replace" : mode;
        const updated = prior && deliveryMode === "refresh" && (page.page !== "latest" || !followingNewest(prior))
          ? await refreshLoadedTimeline(load, primary, prior) : primary;
        if (signal.aborted) return;
        const following = followingNewest(prior);
        const received = page.page === "latest" && following ? primary : updated;
        const frame = list.current;
        const deleted = deletedJumpTarget(received.rows, page, mode, prior === null && restoringEntry);
        if (deleted) remember(scope.account, deleted, true);
        const delivery = deliverTimeline({ prior, received, page, mode: deliveryMode, seen: seen.current, following });
        restoration.current = delivery.keepPosition ? frame && readingPosition(frame)
          : !prior && restore && page.page === "around" ? { kind: "keep", key: keyOf(restore), offset: restore.offset }
          : page.page === "around" ? { kind: "focus", key: keyOf(page.anchor) } : { kind: "bottom" };
        const markerChanged = (seen.current && keyOf(seen.current)) !== (readSince && keyOf(readSince));
        stateRef.current = delivery.timeline;
        setState(delivery.timeline);
        seen.current = delivery.seen;
        if (delivery.keepPosition && markerChanged) requests.queueRefresh();
        else setUnseen(delivery.unseen);
      } catch (error) {
        if (signal.aborted) return;
        if (error instanceof HttpError && error.status === 401) { lock(); return; }
        if (error instanceof HttpError && error.status === 404 && mode === "refresh") {
          stateRef.current = null;
          setState(null);
          setContext(null);
          setLightbox(null);
          setUnseen(0);
        }
        setFailure({ page, mode, message: error instanceof HttpError && error.status === 404
          ? "This archive location is unavailable." : "Could not load the conversation. Try again." });
      } finally {
        if (requests.finish(signal)) {
          setLoading(false);
          setCompleted(value => value + 1);
        }
      }
    }

    function refresh() {
      const prior = stateRef.current;
      if (!prior) return;
      const frame = list.current;
      const visible = frame?.clientHeight ? readingPosition(frame) : null;
      const anchor = visible?.kind === "keep" ? prior.rows.find(row => keyOf(row.anchor) === visible.key)?.anchor : prior.rows[0]?.anchor;
      void read(followingNewest(prior) || !anchor ? { page: "latest" } : { page: "around", anchor }, "refresh");
    }

    action.current = { read, refresh };
    if (stateRef.current) refresh();
    else {
      const anchor = restore ? { chat: restore.chat, message: restore.message }
        : message === undefined ? null : { chat: scope.chat, message };
      void read(anchor ? { page: "around", anchor } : { page: "latest" }, "replace");
    }
    return () => { action.current = null; requests.close(); };
  }, [grant, scope.account, scope.chat, lock, message, restore, restoringEntry, remember, requests, active, topic]);

  useEffect(() => {
    if (observedSequence.current !== sequence) {
      observedSequence.current = sequence;
      if (active) requests.queueRefresh();
    }
    if (active && action.current && (!failure || failure.mode === "refresh") && requests.takeRefresh())
      action.current.refresh();
  }, [active, sequence, completed, failure, requests]);

  useLayoutEffect(() => {
    const frame = list.current;
    const restore = restoration.current;
    restoration.current = null;
    if (!frame?.clientHeight) return;
    if (restore?.kind === "bottom") {
      frame.scrollTop = frame.scrollHeight;
      setAway(false);
    } else if (restore) {
      const row = Array.from(frame.querySelectorAll<HTMLElement>("[data-message]"))
        .find(item => item.dataset.message === restore.key);
      if (row && restore.kind === "focus") {
        row.scrollIntoView({ block: "center" });
        row.focus({ preventScroll: true });
      } else if (row && restore.kind === "keep") {
        frame.scrollTop += row.getBoundingClientRect().top - frame.getBoundingClientRect().top - restore.offset;
      }
    }
    setVisibleTime(readingPosition(frame)?.sent ?? null);
  }, [state]);

  function followReadingPosition() {
    const frame = list.current;
    if (!frame) return;
    if (!frame.clientHeight) return;
    const scrolledUp = !atTimelineBottom(frame);
    setAway(scrolledUp);
    setVisibleTime(readingPosition(frame)?.sent ?? null);
    if (!scrolledUp && !stateRef.current?.newer) {
      seen.current = stateRef.current?.newest ?? null;
      setUnseen(0);
    }
  }

  useLayoutEffect(() => { if (contextKind) contextTitle.current?.focus(); }, [contextKind]);
  useEffect(() => {
    reportContext(contextOpen);
    return () => reportContext(false);
  }, [contextOpen, reportContext]);

  function open(section: Context, trigger: HTMLElement) {
    returnFocus.current = trigger;
    setContext(section);
    if (contextKind === section.kind) contextTitle.current?.focus();
  }

  function selectMessageWithKey(event: KeyboardEvent<HTMLDivElement>) {
    if (!viewerKey(event) || (event.key !== "ArrowUp" && event.key !== "ArrowDown" && event.key !== "Enter")) return;
    const frame = event.currentTarget;
    const rows = Array.from(frame.querySelectorAll<HTMLElement>("[data-message]"));
    const visibleKey = event.target === frame ? readingPosition(frame)?.key : undefined;
    const navigation = timelineKey(event, rows, rows.findIndex(row => row.dataset.message === visibleKey));
    if (!navigation) return;
    const row = rows[navigation.index];
    if (!row) return;
    event.preventDefault();
    if (navigation.kind === "focus") {
      row.focus({ preventScroll: true });
      row.scrollIntoView({ block: "nearest" });
    } else {
      const message = state?.rows.find(item => keyOf(item.anchor) === row.dataset.message);
      if (message) open({ kind: "message", key: message.anchor }, row);
    }
  }

  function close() {
    if (context?.kind === "transcript" || (context?.kind === "history" && observation !== undefined)) {
      openMessage(context.key, context.key.chat === scope.chat ? topic : undefined);
      return;
    }
    if (gallery) closeGallery();
    else setContext(null);
    const trigger = returnFocus.current;
    window.requestAnimationFrame(() => (trigger?.isConnected ? trigger : gallery ? galleryButton.current : list.current)
      ?.focus({ preventScroll: true }));
  }

  function go(page: TimelinePage, mode: "replace" | "before" | "after" = "replace") {
    if (mode === "replace") setCalendarNotice(null);
    action.current?.read(page, mode);
  }

  function showInChat(anchor: Anchor, sourceTopic?: number) {
    setContext(null);
    if (anchor.chat === scope.chat && anchor.message === message && (sourceTopic === undefined || sourceTopic === topic) &&
        recording === undefined && observation === undefined) {
      if (gallery) closeGallery();
      go({ page: "around", anchor });
    } else openMessage(anchor, sourceTopic);
  }

  function showDetails(trigger: HTMLButtonElement) {
    if (context?.kind === "details") { close(); return; }
    if (gallery) closeGallery();
    open({ kind: "details" }, trigger);
  }

  function showGallery(trigger: HTMLButtonElement) {
    if (gallery) { close(); return; }
    returnFocus.current = trigger;
    openGallery();
  }

  const selection = context?.kind === "message" ? context.key : null;
  const historySubject = context?.kind === "history"
    ? state?.rows.find(row => keyOf(row.anchor) === keyOf(context.key)) : undefined;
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
    go({ page: "around", anchor });
    if (following_day) setCalendarNotice({ target: anchor,
      text: `No captured messages on that date. Showing the next captured day, ${label(sent_at)}.` });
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
    const expanded = row.deleted && opened.has(deletedMessageKey(scope.account, row.anchor));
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
        {row.reply?.anchor ? <button type="button" className="message-quote" data-route-focus={`reply-${key}`}
          onClick={() => { if (row.reply?.anchor) openMessage(row.reply.anchor, row.reply.topic ?? undefined); }}>
          <strong>{row.reply.sender ?? "Replied-to message"}{row.reply.deleted ? " · Deleted in Telegram" : ""}</strong>
          {row.reply.excerpt && <span>{row.reply.excerpt}</span>}
        </button> : (row.reply_to !== null || row.reply) && <div className="note">
          <p>Replied-to message unavailable</p>
          {row.reply?.excerpt && <blockquote aria-label="Captured quote">{row.reply.excerpt}</blockquote>}
        </div>}
        {forward && (forward.anchor
          ? <button type="button" className="forwarded-source" data-route-focus={`forward-${key}`}
            onClick={() => forward.anchor && openMessage(forward.anchor, forward.topic ?? undefined)}>
            Forwarded from {forward.source_name}
          </button>
          : <p className="note">{forward.source_name ? `Forwarded from ${forward.source_name} · Original unavailable` : "Forwarded message"}</p>)}
        {row.deleted ? <strong>{service ? "Service event deleted in Telegram"
          : row.deleted_media_kind ? `Deleted ${contentLabel(row.deleted_media_kind).toLowerCase()}` : "Deleted in Telegram"}</strong>
          : !service && row.text && <RichText text={row.text} entities={row.entities} tagLink={tagLink} emoji={emoji} />}
        {!row.deleted && row.detail && <MessageCard detail={row.detail} observed={row.detail_observed_at ?? row.observed_at}
          changed={row.detail_changed} media={row.media} account={scope.account} ready={mediaReady} latestLocation earlierMap={row.earlier_map}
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
        {row.deleted && <button className="quiet" aria-expanded={expanded} onClick={() => remember(scope.account, row.anchor, !expanded)}>
          {expanded ? "Hide retained content" : "Show retained content"}
        </button>}
        {expanded && <ObservationHistory grant={grant} account={scope.account} anchor={row.anchor}
          highlighted={hit && keyOf(hit.anchor) === key ? hit.observation : undefined}
          latestContent mediaReady={mediaReady} lock={lock} sequence={sequence}
          tagLink={tagLink} zoom={zoom} deletionObservedAt={row.observed_at} />}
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
          <button type="button" className="quiet" ref={galleryButton} aria-expanded={gallery} data-route-focus="chat-media"
            onClick={event => showGallery(event.currentTarget)}>Media</button>
        </div>}
      </header>
      {active && <ForumTopics grant={grant} scope={scope} selected={topic} resolved={state ? state.topic ?? null : undefined}
        revision={sequence} mediaReady={mediaReady} lock={lock} open={openTopic} all={openAllMessages} />}
      {active && <PinStrip grant={grant} scope={scope} topic={topic} revision={sequence} lock={lock} jump={showInChat} />}
      {failure && <p className="error" role="alert">{failure.message} <button className="quiet" onClick={() => {
        if (failure.mode === "refresh") action.current?.refresh();
        else action.current?.read(failure.page, failure.mode);
      }}>Retry conversation</button></p>}
      {calendarNotice && !failure && !loading && state?.rows.some(row => keyOf(row.anchor) === keyOf(calendarNotice.target)) &&
        <p className="note calendar-notice" role="status">{calendarNotice.text}</p>}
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
      <div className="timeline" ref={list} tabIndex={0} aria-label="Message timeline" aria-busy={loading}
        onScroll={followReadingPosition} onKeyDown={selectMessageWithKey}>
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
        Go to newest{unseen > 0 && ` · ${unseenLabel(unseen)} unseen`}
      </button>}
      {calendar && active && <ChatCalendar initialDay={calendar.day} grant={grant} scope={scope} revision={sequence} lock={lock} topic={topic}
        cancel={cancelCalendar} jump={jumpToCalendarResult} />}
    </section>
    {context && <aside id="viewer-details" className="reader-context" aria-label="Conversation context" onKeyDown={event => {
      if (!viewerKey(event)) return;
      if (event.key === "Escape") { event.preventDefault(); close(); return; }
      if (context.kind !== "message" || (event.key !== "ArrowUp" && event.key !== "ArrowDown") ||
          (event.target instanceof HTMLElement && (event.target.isContentEditable || event.target.closest("input, textarea, select, video, audio")))) return;
      event.preventDefault();
      const target = event.key === "ArrowUp" ? previousInfo : nextInfo;
      if (!target) return;
      if (!(event.target instanceof HTMLElement && event.target.closest(".message-info-navigation")))
        contextTitle.current?.focus();
      selectInfo(target);
    }}>
      {context.kind !== "history" && resize}
      <button className="quiet context-back" onClick={close}>Back to conversation</button>
      <h2 tabIndex={-1} ref={contextTitle} data-page-heading={gallery || undefined}>{context.kind === "history" ? "Captured history"
        : context.kind === "media" ? "Shared media" : context.kind === "message" ? "Message details"
          : context.kind === "actor" ? "Sender details" : context.kind === "transcript" ? "Recording transcript"
            : state?.topic ? "Topic details" : "Chat details"}</h2>
      {active && context.kind === "actor" && <PeerInfoPanel key={keyOf(context.key)} grant={grant}
        scope={{ account: scope.account, chat: context.key.chat }} message={context.key.message} revision={sequence} lock={lock} />}
      {active && context.kind === "message" && <MessageInfoPanel grant={grant} revision={sequence}
        scope={{ account: scope.account, chat: context.key.chat }} message={context.key.message} ready={mediaReady} lock={lock}
        show={showInChat} sender={() => setContext({ kind: "actor", key: context.key })}
        history={id => setContext({ kind: "history", key: context.key, observation: id })}
        previous={previousInfo && (() => selectInfo(previousInfo))} next={nextInfo && (() => selectInfo(nextInfo))} />}
      {active && context.kind === "message" && state?.rows.filter(row => row.album && keyOf(row.anchor) === keyOf(context.key))
        .map(renderReactions)}
      {context.kind === "details" && state && <>
        {active && <PeerInfoPanel grant={grant} scope={scope} topic={topic} revision={sequence} lock={lock}
          first={anchor => { close(); go({ page: "around", anchor }); }} media={showGallery}
          edited={() => openHistoryFilter("edited")} deleted={() => openHistoryFilter("deleted")} />}
        {administrator && <>
          <dl>
            <dt>Capture</dt><dd>{state.summary.selected ? "Selected" : "Unselected"}</dd>
            <dt>Selection revision</dt><dd>Desired {state.summary.desired_revision} · Applied {state.summary.applied_revision}</dd>
          </dl>
          {active && state.summary.selected && <DetailRecovery key={`${scope.account}/${scope.chat}`} grant={grant} scope={scope} lock={lock} />}
          <button className="quiet" type="button" onClick={event => openExport(event.currentTarget)}>Export chat</button>
        </>}
        <button className="quiet" type="button" onClick={openChanges}>What changed in this chat</button>
      </>}
      {active && context.kind === "media" && <ChatMedia grant={grant} scope={scope} topic={topic} ready={mediaReady} sequence={sequence}
        restore={restoreGallery} lock={lock} openRecording={openRecording}
        zoom={zoom} open={showInChat} />}
      {active && context.kind === "transcript" && <TranscriptPanel access={{ grant, lock, anchor: context.key }}
        account={scope.account} recording={context.recording} summary={sequence}
        renderRecording={item => <MediaList items={[item]} account={scope.account} ready={mediaReady} />} />}
      {active && context.kind === "history" && <ObservationHistory key={keyOf(context.key)} grant={grant} sequence={sequence}
        account={scope.account} anchor={context.key} highlighted={context.observation} mediaReady={mediaReady} lock={lock}
        tagLink={tagLink} zoom={zoom} deletionObservedAt={historySubject && (historySubject.deleted ? historySubject.observed_at : null)} />}
    </aside>}
    {active && mediaReady && lightbox && <MediaLightbox account={scope.account} selection={lightbox}
      close={() => setLightbox(null)} tagLink={tagLink} show={showInChat} />}
  </div>;
}
