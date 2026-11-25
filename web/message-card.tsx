import { useEffect, useState } from "react";
import { useDisplayTime } from "./display-time";
import { mediaUrl } from "./media";
import { copyArchiveLink } from "./message-link";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadPollHistory, type Anchor, type ArchivedDetail, type EarlierLocationMap, type Media, type PollDetail,
  type PollHistoryPage } from "./reader-api";
import { RetainedThumbnail } from "./retained-thumbnail";
import { useViewerAdministrator } from "./viewer-access";

const specialNames = {
  dice: "Dice", invoice: "Invoice", story: "Story", giveaway: "Giveaway",
  giveaway_results: "Giveaway results", game: "Game", unknown: "Unsupported attachment",
};
export const serviceNames = {
  created: "Chat created", title_changed: "Chat title changed", joined: "Member joined", left: "Member left",
  photo_changed: "Chat photo changed", photo_removed: "Chat photo removed", pinned: "Message pinned",
  migration: "Chat migration event", other: "Telegram service event",
};

export function capturedMapLink(latitude: number | null, longitude: number | null) {
  if (latitude === null || longitude === null || !Number.isFinite(latitude) || !Number.isFinite(longitude) ||
      Math.abs(latitude) > 90 || Math.abs(longitude) > 180) return null;
  const url = new URL("https://www.openstreetmap.org/");
  url.searchParams.set("mlat", String(latitude));
  url.searchParams.set("mlon", String(longitude));
  url.hash = `map=16/${latitude}/${longitude}`;
  return url.href;
}

export function capturedTelephone(phone: string | null) {
  if (!phone || !/^\+?[0-9() -]{3,40}$/.test(phone.trim())) return null;
  const number = phone.trim().replaceAll(/[^+0-9]/g, "");
  return /^\+?\d{3,20}$/.test(number) ? `tel:${number}` : null;
}

function capturedPageLink(value: string | null) {
  if (!value) return null;
  try {
    const url = new URL(value);
    return (url.protocol === "https:" || url.protocol === "http:") && !url.username && !url.password
      ? url.href : null;
  } catch { return null; }
}

function CopyDetail({ label, value }: { label: string; value: string }) {
  const [result, setResult] = useState<Awaited<ReturnType<typeof copyArchiveLink>> | null>(null);
  return <>
    <button className="quiet" onClick={() => void copyArchiveLink(value, navigator.clipboard).then(setResult)}>{label}</button>
    {result?.kind === "copied" && <span className="note" role="status">Copied</span>}
    {result?.kind === "select" && <input className="detail-copy-text" aria-label={label} aria-readonly="true"
      readOnly value={value} autoFocus onFocus={event => event.currentTarget.select()} />}
  </>;
}

export function observedVoteShare(votes: number | null, total: number | null) {
  if (votes === null || total === null || votes < 0 || total < 0) return null;
  return total === 0 ? votes === 0 ? 0 : null : Math.min(100, Math.round(votes / total * 100));
}

function PollResults({ detail }: { detail: PollDetail }) {
  const total = detail.results?.total ?? null;
  const votes = new Map(detail.results?.votes.map(vote => [vote.key, vote]));
  return <>
    {detail.question && <p className="message-card-title">{detail.question}</p>}
    {detail.choices.length === 0 && <p className="note">Poll details unavailable.</p>}
    {detail.choices.length > 0 && <ul className="poll-choices">{detail.choices.map(choice => {
      const vote = votes.get(choice.key);
      const count = vote?.count ?? null;
      const progress = observedVoteShare(count, total);
      return <li key={choice.key}>
        <div><span>{choice.text}{vote?.correct && <span className="note"> · Correct answer</span>}</span>
          <span className="note">{count === null ? "Count unavailable" : count.toLocaleString()}</span></div>
        {progress !== null && <progress value={progress} max={100} aria-label={`${choice.text}, ${progress}% of voters`} />}
      </li>;
    })}</ul>}
    <p className="note">{total === null ? "Total voters unavailable" : `${total.toLocaleString()} ${total === 1 ? "voter" : "voters"}`}{detail.closed === true && " · Closed"}</p>
  </>;
}

export type PollHistoryAccess = { grant: BrowserGrant; account: ChatScope["account"]; anchor: Anchor; lock: () => void; revision?: number };
function PollHistory({ grant, account, anchor, lock, revision }: PollHistoryAccess) {
  const { dateTime } = useDisplayTime();
  const [page, setPage] = useState<PollHistoryPage | null>(null);
  const [after, setAfter] = useState<PollHistoryPage["next"]>(null);
  const [failed, setFailed] = useState(false);
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const request = new AbortController();
    setFailed(false);
    void loadPollHistory(grant, account, anchor, after, request.signal).then(result => {
      if (!request.signal.aborted) setPage(current => after && current ? {
        ...result, observations: [...current.observations, ...result.observations.filter(item => !current.observations.some(
          saved => saved.cursor.batch === item.cursor.batch && saved.cursor.ordinal === item.cursor.ordinal))],
      } : result);
    }).catch((error: unknown) => {
      if (request.signal.aborted) return;
      if (error instanceof HttpError && error.status === 401) lock();
      else setFailed(true);
    });
    return () => request.abort();
  }, [grant, account, anchor.chat, anchor.message, after, lock, retry, revision]);
  return <div className="poll-history">
    {!page && !failed && <p className="note" role="status">Loading poll observations…</p>}
    {failed && <p className="note" role="alert">Could not load poll observations. <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {page?.observations.length === 0 && <p className="note">No retained poll results.</p>}
    <ol>{page?.observations.map(item => <li key={`${item.cursor.batch}:${item.cursor.ordinal}`}>
      <p className="note">Observed {dateTime(item.observed_at)}</p><PollResults detail={item.detail} />
    </li>)}</ol>
    {page?.next && <button className="quiet" onClick={() => setAfter(page.next)}>Load older observations</button>}
  </div>;
}

function LocationSnapshot({ account, media, coordinates, positionAt, observed, width, height, earlier = false }: {
  account: ChatScope["account"]; media: Media["id"]; coordinates: string | null; positionAt?: number | null;
  observed?: number | null; width?: number | null; height?: number | null; earlier?: boolean;
}) {
  const { dateTime } = useDisplayTime();
  const [failed, setFailed] = useState(false);
  if (failed) return <p className="note" role="status">{earlier ? "Earlier map preview unavailable" : "Map preview unavailable"}</p>;
  return <figure className="map-snapshot">
    <img src={mediaUrl(account, media, true)} loading="lazy" alt={earlier ? "Earlier Telegram map preview" : "Archived Telegram map preview"}
      width={width ?? 480} height={height ?? 270} onError={() => setFailed(true)} />
    <figcaption className="note">{earlier ? "Earlier map for" : "Map for"} {coordinates ?? "the archived position"}
      {positionAt != null ? ` · Position at ${dateTime(positionAt)}` : observed != null && ` · Observed ${dateTime(observed)}`}
    </figcaption>
  </figure>;
}

function LinkPreviewImage({ account, image }: { account: ChatScope["account"]; image: Media }) {
  const [failed, setFailed] = useState(false);
  if (failed) return <p className="note" role="status">Preview image unavailable</p>;
  return <img src={mediaUrl(account, image.id, true)} loading="lazy" decoding="async" alt="Captured link preview"
    width={image.width ?? undefined} height={image.height ?? undefined} onError={() => setFailed(true)} />;
}

export function MessageCard({ detail, observed, changed, media, account, ready, poll, latestLocation = false, earlierMap, now = Date.now }: {
  detail: ArchivedDetail; observed?: number | null; changed?: boolean; media: Media[];
  account: ChatScope["account"]; ready: boolean; poll?: PollHistoryAccess; now?: () => number;
  latestLocation?: boolean; earlierMap?: EarlierLocationMap;
}) {
  const { dateTime } = useDisplayTime();
  const administrator = useViewerAdministrator();
  const [showPollHistory, setShowPollHistory] = useState(false);
  switch (detail.kind) {
    case "service": return <p>{serviceNames[detail.event]}{detail.title && ` · ${detail.title}`}</p>;
    case "poll": return <div className="message-card" aria-label={detail.quiz ? "Quiz" : "Poll"}>
      <span className="message-card-label">{detail.quiz ? "Quiz" : "Poll"}</span>
      <PollResults detail={detail} />
      {observed != null && <p className="note">Results observed {dateTime(observed)}</p>}
      {poll && <button className="quiet" aria-expanded={showPollHistory} onClick={() => setShowPollHistory(value => !value)}>
        {showPollHistory ? "Hide poll observations" : "View poll observations"}
      </button>}
      {poll && showPollHistory && <PollHistory {...poll} />}
    </div>;
    case "location": {
      const href = capturedMapLink(detail.latitude, detail.longitude);
      const coordinates = href ? `${detail.latitude}, ${detail.longitude}` : null;
      const expired = detail.expires_at !== null && detail.expires_at <= now() / 1000;
      const map = detail.map_position == null ? undefined : media.find(item => item.position === detail.map_position);
      const available = map?.state === "available" && ready && map.preview?.startsWith("image/");
      const latest = latestLocation && detail.live;
      const previous = latest && ready && !available ? earlierMap : undefined;
      return <div className="message-card" aria-label={detail.live ? "Live location" : "Location"}>
        <span className="message-card-label">{detail.live ? "Live location" : detail.venue ? "Venue" : "Location"}</span>
        {detail.venue && <p className="message-card-title">{detail.venue}</p>}
        {detail.address && <p>{detail.address}</p>}
        <p>{coordinates ? `${latest ? "Latest position " : ""}${coordinates}` : "Coordinates unavailable"}</p>
        {detail.accuracy_meters !== null && <p className="note">Accuracy {detail.accuracy_meters.toLocaleString()} m</p>}
        {detail.live && <p className="note">
          {observed == null ? "Observation time unavailable" : `${latest ? "Last observed" : "Observed"} ${dateTime(observed)}`}
          {detail.expires_at !== null && ` · ${expired ? "Expired" : "Expires"} ${dateTime(detail.expires_at)}`}
        </p>}
        {available ? <LocationSnapshot key={map.id} account={account} media={map.id} coordinates={coordinates}
          positionAt={detail.map_position_at} observed={observed} width={map.width} height={map.height} />
          : detail.map_position != null && <p className="note">
          {map?.state === "pending" || map?.state === "downloading" ? "Map preview is pending" : "Map preview unavailable"}
          {previous && " for the latest position"}
        </p>}
        {previous && <LocationSnapshot key={previous.media} account={account} media={previous.media}
          coordinates={`${previous.latitude}, ${previous.longitude}`} positionAt={previous.position_at} observed={previous.observed_at}
          width={previous.width} height={previous.height} earlier />}
        {href && coordinates && <div className="message-card-actions">
          <a href={href} target="_blank" rel="noreferrer">Open map</a>
          <CopyDetail key={coordinates} label="Copy coordinates" value={coordinates} />
        </div>}
      </div>;
    }
    case "contact": {
      const name = [detail.first, detail.last].filter(Boolean).join(" ");
      const number = capturedTelephone(detail.phone);
      return <div className="message-card" aria-label="Contact">
        <span className="message-card-label">Contact</span>
        <p className="message-card-title">{name || "Name unavailable"}</p>
        {detail.phone && <p>{detail.phone}</p>}
        {detail.vcard && <details><summary>Captured contact fields</summary><pre>{detail.vcard}</pre></details>}
        {detail.phone && <div className="message-card-actions">
          {number && <a href={number}>Call number</a>}
          <CopyDetail key={detail.phone} label="Copy number" value={detail.phone} />
        </div>}
      </div>;
    }
    case "web_preview": {
      const image = detail.image_position === null ? undefined : media.find(item => item.position === detail.image_position);
      const href = capturedPageLink(detail.url);
      return <div className="message-card link-preview" aria-label="Captured link preview">
        <span className="message-card-label">{detail.site ?? "Link preview"}</span>
        {detail.title && <p className="message-card-title">{detail.title}</p>}
        {detail.description && <p>{detail.description}</p>}
        {!administrator && image?.has_thumbnail ? <RetainedThumbnail account={account} media={image.id} label="link preview" />
          : image?.state === "available" && ready && administrator && image.preview?.startsWith("image/") ?
          <LinkPreviewImage key={`${account}/${image.id}`} account={account} image={image} /> :
          detail.image_position !== null && <p className="note">Preview image unavailable</p>}
        {!detail.title && !detail.description && !href && <p className="note">Preview details unavailable</p>}
        {changed && observed != null && <p className="note">Preview change observed {dateTime(observed)}</p>}
        {href && <a href={href} target="_blank" rel="noreferrer">Open linked page</a>}
      </div>;
    }
    case "special": return <div className="message-card" aria-label={specialNames[detail.media]}>
      <span className="message-card-label">{specialNames[detail.media]}</span>
      {detail.title && <p className="message-card-title">{detail.title}</p>}
      {detail.description && <p>{detail.description}</p>}
      {detail.amount !== null && <p className="note">{detail.media === "invoice" ? "Amount in minor units " : ""}{detail.amount.toLocaleString()}{detail.unit && ` ${detail.unit}`}</p>}
      {detail.ends_at !== null && <p className="note">{detail.media === "story" ? "Expires" : "Ends"} {dateTime(detail.ends_at)}</p>}
      {detail.media === "unknown" && <p className="note">Attachment details unavailable</p>}
    </div>;
  }
}
