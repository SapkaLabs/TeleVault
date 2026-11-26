import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import { formattedBytes } from "./format-bytes";
import { historyFilterLabel } from "./changed-messages";
import { useDisplayTime } from "./display-time";
import { CopyMessageLink } from "./message-link";
import { OwnMessagePreview } from "./own-message-preview";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadGroupProfileHistory, loadGroupProfileProgress, loadGroupProfiles, loadPeerInformation, loadProfilePhotos,
  type Anchor, type GroupProfileHistory, type GroupProfileProgress, type GroupProfiles, type PeerInformation,
  type ProfilePhoto, type ProfilePhotoContinuation, type ProfilePhotos } from "./reader-api";
import { coalescedReaderRead } from "./reader-requests";
import { ReaderSettingsDialog } from "./reader-settings";
import { peerKind } from "./timeline-groups";
import { useViewerAdministrator } from "./viewer-access";
import { viewerKey } from "./viewer-keys";

type ProfileScope = { grant: BrowserGrant; scope: ChatScope; message?: number; lock: () => void };

export function PeerInfoPanel({ grant, scope, message, topic, revision, lock, first, media, edited, deleted }: ProfileScope & {
  topic?: number; revision?: number; first?: (anchor: Anchor) => void;
  media?: (trigger: HTMLButtonElement) => void; edited?: () => void; deleted?: () => void;
}) {
  const administrator = useViewerAdministrator();
  const [info, setInfo] = useState<PeerInformation | null>(null);
  const [failed, setFailed] = useState(false);
  const [photos, setPhotos] = useState(false);
  const [profiles, setProfiles] = useState(false);
  const photoTrigger = useRef<HTMLButtonElement>(null);
  const profileTrigger = useRef<HTMLButtonElement>(null);
  const refreshInfo = useRef<(() => void) | null>(null);
  useEffect(() => {
    setInfo(null);
    setFailed(false);
    setPhotos(false);
    setProfiles(false);
    const read = coalescedReaderRead(signal => loadPeerInformation(grant, scope, signal, message, topic), value => {
      setInfo(value);
      setFailed(false);
    }, failure => {
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      if (failure instanceof HttpError && failure.status === 404) {
        setInfo(null);
        setPhotos(false);
        setProfiles(false);
      }
      setFailed(true);
    });
    refreshInfo.current = read.refresh;
    return () => { refreshInfo.current = null; read.close(); };
  }, [grant, scope.account, scope.chat, message, topic, lock]);
  useEffect(() => { refreshInfo.current?.(); }, [grant, scope.account, scope.chat, message, topic, lock, revision]);
  return <>
    {!failed && !info && <p role="status">Loading information…</p>}
    {failed && <p role="alert" className="error">Could not load archived information.
      <button className="quiet" onClick={() => refreshInfo.current?.()}>Retry</button></p>}
    {info && <PeerSummary info={info} open={info.peer.has_photos ? () => setPhotos(true) : undefined} trigger={photoTrigger}
      first={first} media={media} edited={edited} deleted={deleted}
      sourceMessage={message === undefined ? undefined : { grant, lock, scope, message }} />}
    {message === undefined && info?.peer.kind === "group" &&
      <button className="quiet" type="button" ref={profileTrigger} onClick={() => setProfiles(true)}>Group profiles</button>}
    {administrator && message === undefined && info?.peer.kind === "group" &&
      <OwnMessagePreview key={`${scope.account}:${scope.chat}`} grant={grant} scope={scope} lock={lock}
        group={info.peer.name} account={info.account} />}
    {info && photos && <ProfilePhotoHistory key={`${scope.account}:${scope.chat}:${message ?? ""}`} close={() => setPhotos(false)}
      trigger={photoTrigger.current} grant={grant} scope={scope} message={message} lock={lock} name={info.peer.name} />}
    {profiles && message === undefined && info?.peer.kind === "group" &&
      <GroupProfilesDialog key={`${scope.account}:${scope.chat}`} grant={grant} scope={scope} lock={lock}
        close={() => setProfiles(false)} trigger={profileTrigger.current} />}
  </>;
}

const membershipLabels = { unknown: "Unknown", current: "Current member", former: "Former member" };
const rosterLabels = {
  complete: "Complete roster observed",
  partial: "Partial roster observed",
  hidden: "Telegram limits visibility of this roster",
  unavailable: "Roster unavailable",
};

const backfillLabels: Record<NonNullable<GroupProfileProgress["backfill"]>["status"], string> = {
  ready: "Queued", running: "Capturing earlier messages", retry_scheduled: "Waiting to retry", waiting: "Waiting",
  needs_attention: "Needs attention", source_unavailable: "History unavailable", complete: "Backfill complete",
  cancelled: "Cancelled", paused: "Paused",
};

function GroupProfileCaptureProgress({ grant, scope, lock, coverage }: ProfileScope & { coverage?: GroupProfiles["coverage"] }) {
  const { dateTime } = useDisplayTime();
  const [progress, setProgress] = useState<GroupProfileProgress | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    setProgress(null);
    setFailed(false);
    const read = coalescedReaderRead(signal => loadGroupProfileProgress(grant, scope, signal), value => {
      setProgress(value);
      setFailed(false);
    }, failure => {
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      if (failure instanceof HttpError && [403, 404].includes(failure.status)) setProgress(null);
      setFailed(true);
    });
    read.refresh();
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") read.refresh();
    }, 5_000);
    return () => { window.clearInterval(timer); read.close(); };
  }, [grant, scope.account, scope.chat, lock]);

  const roster = progress ? progress.coverage : coverage;
  const backfill = progress?.backfill;
  const history = !progress?.selected && backfill?.status !== "complete" ? "Capture off for this group"
    : backfill?.status === "ready" && backfill.batches > 0 ? "Backfill in progress"
    : backfill ? backfillLabels[backfill.status] : "Waiting to start";

  return <div className="note" aria-live="polite">
    {progress && <>
      <p><strong>{progress.captured_profiles.toLocaleString()}</strong> {progress.captured_profiles === 1 ? "profile" : "profiles"} captured</p>
      <p>Message history · {history}</p>
      {!progress.selected && backfill?.status === "complete" && <p>Capture off for this group</p>}
    </>}
    {roster && <p>{rosterLabels[roster]}</p>}
    {progress?.roster_checked_at != null && <p>Roster checked {dateTime(progress.roster_checked_at)}</p>}
    {(progress !== null || coverage !== undefined) && !roster && <p>No roster check recorded</p>}
    {failed && <p>Could not refresh profile capture progress.</p>}
  </div>;
}

function GroupProfilesDialog({ grant, scope, lock, close, trigger }: ProfileScope & {
  close: () => void; trigger: HTMLButtonElement | null;
}) {
  const [page, setPage] = useState<GroupProfiles | null>(null);
  const [after, setAfter] = useState<string | null>(null);
  const [retry, setRetry] = useState(0);
  const [status, setStatus] = useState<"loading" | "ready" | "error">("loading");
  const [history, setHistory] = useState<{ user: string; name: string } | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    setStatus("loading");
    void loadGroupProfiles(grant, scope, controller.signal, after).then(result => {
      if (controller.signal.aborted) return;
      setPage(previous => after === null || previous === null ? result : {
        ...result, profiles: [...previous.profiles, ...result.profiles],
      });
      setStatus("ready");
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      if (failure instanceof HttpError && [403, 404].includes(failure.status)) setPage(null);
      setStatus("error");
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, lock, after, retry]);

  return <ReaderSettingsDialog title="Group profiles" close={close} trigger={trigger}>
    {history ? <GroupProfileHistoryPanel grant={grant} scope={scope} user={history.user} name={history.name}
      lock={lock} back={() => setHistory(null)} /> : <>
    <GroupProfileCaptureProgress grant={grant} scope={scope} lock={lock} coverage={page?.coverage} />
    {page && status === "ready" && <button type="button" className="quiet" onClick={() => {
      setAfter(null);
      setRetry(value => value + 1);
    }}>Refresh profiles</button>}
    {status === "loading" && <p role="status">Loading captured profiles…</p>}
    {status === "error" && <p role="alert" className="error">Could not load group profiles.
      <button className="quiet" type="button" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {status === "ready" && page?.profiles.length === 0 && <p className="note">No group profiles captured yet.</p>}
    {page && page.profiles.length > 0 && <div className="group-profile-table">
      <table aria-label="Captured group profiles">
        <thead><tr><th scope="col">Profile</th><th scope="col">Link evidence</th><th scope="col">Membership</th></tr></thead>
        <tbody>{page.profiles.map(profile => {
          const name = profile.name ?? (profile.username ? `@${profile.username}` : "Unknown name");
          return <tr key={profile.telegram_id}>
            <td><div className="peer-profile-heading"><Avatar bytes={profile.avatar} name={name} />
              <div><button className="quiet" type="button" aria-label={`History for ${name}`}
                onClick={() => setHistory({ user: profile.telegram_id, name })}>{name}</button>
                {profile.name && profile.username && <p className="note">@{profile.username}</p>}
                <p className="note">Telegram ID <code>{profile.telegram_id}</code></p>
              </div></div>{profile.bio && <p className="group-profile-bio">{profile.bio}</p>}</td>
            <td>{profile.seen_in_messages && <div>Seen in messages</div>}
              {profile.seen_in_membership && <div>Membership evidence</div>}</td>
            <td>{membershipLabels[profile.membership]}
              {profile.membership === "unknown" && profile.last_known_membership !== "unknown" &&
                <div className="note">Last known: {membershipLabels[profile.last_known_membership]}</div>}</td>
          </tr>;
        })}</tbody>
      </table>
    </div>}
    {page?.next && status === "ready" && <button className="quiet" type="button" onClick={() => {
      setStatus("loading");
      setAfter(page.next);
    }}>Load more profiles</button>}
    </>}
  </ReaderSettingsDialog>;
}

const evidenceLabels = { message: "Group message", roster: "Group roster", membership_event: "Telegram membership event" };

function GroupProfileHistoryPanel({ grant, scope, user, name, lock, back }: ProfileScope & {
  user: string; name: string; back: () => void;
}) {
  const { dateTime } = useDisplayTime();
  const [page, setPage] = useState<GroupProfileHistory | null>(null);
  const [before, setBefore] = useState<number | null>(null);
  const [retry, setRetry] = useState(0);
  const [status, setStatus] = useState<"loading" | "ready" | "error">("loading");
  useEffect(() => {
    const controller = new AbortController();
    setStatus("loading");
    void loadGroupProfileHistory(grant, scope, user, controller.signal, before).then(result => {
      if (controller.signal.aborted) return;
      setPage(previous => before === null || previous === null ? result : {
        ...result, changes: [...previous.changes, ...result.changes],
      });
      setStatus("ready");
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      if (failure instanceof HttpError && [403, 404].includes(failure.status)) setPage(null);
      setStatus("error");
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, user, lock, before, retry]);

  return <>
    <button className="quiet" type="button" onClick={back}>Back to profiles</button>
    <h3>History for {name}</h3>
    {status === "loading" && <p role="status">Loading profile history…</p>}
    {status === "error" && <p role="alert" className="error">Could not load profile history.
      <button className="quiet" type="button" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {status === "ready" && page?.changes.length === 0 && <p className="note">No profile changes captured yet.</p>}
    {page && page.changes.length > 0 && <ol className="group-profile-history">
      {page.changes.map(change => <li key={change.id}>
        <strong>{change.membership ? membershipLabels[change.membership] : "Profile observed"}</strong>
        <p className="note">{evidenceLabels[change.evidence]} · Observed {dateTime(Date.parse(change.observed_at) / 1000)}</p>
        {change.source_at && <p className="note">Telegram event {dateTime(Date.parse(change.source_at) / 1000)}</p>}
        {!change.membership && <div className="peer-profile-heading"><Avatar bytes={change.avatar} name={change.name ?? name} />
          <div>{change.name && <div>{change.name}</div>}{change.username && <div className="note">@{change.username}</div>}
            {change.bio && <p className="group-profile-bio">{change.bio}</p>}</div></div>}
      </li>)}
    </ol>}
    {page?.next && status === "ready" && <button className="quiet" type="button" onClick={() => {
      setStatus("loading");
      setBefore(page.next);
    }}>Load older observations</button>}
  </>;
}

export function PeerSummary({ info, open, trigger, first, media, edited, deleted, sourceMessage }: {
  info: PeerInformation; open?: () => void; trigger?: React.Ref<HTMLButtonElement>;
  first?: (anchor: Anchor) => void; media?: (trigger: HTMLButtonElement) => void; edited?: () => void; deleted?: () => void;
  sourceMessage?: { grant: BrowserGrant; lock: () => void; scope: ChatScope; message: number };
}) {
  const { peer, counts, oldest, history_counts } = info;
  return <div className="peer-information">
    <div className="peer-profile-heading">
      <Avatar bytes={peer.avatar} name={peer.name} />
      <div><h3>{peer.name}</h3><p className="note">{peerKind(peer.kind)}
        {peer.participants !== null && ` · ${peer.participants.toLocaleString()} members`}</p></div>
    </div>
    {open && <button className="quiet" type="button" ref={trigger} onClick={open}>Profile photo history</button>}
    <dl>
      <dt>Account</dt><dd>{info.account}</dd>
      {info.topic_title && <><dt>Topic</dt><dd>{info.topic_title}</dd></>}
      {peer.username && <><dt>Username</dt><dd>@{peer.username}</dd></>}
      {peer.bio && <><dt>Bio</dt><dd>{peer.bio}</dd></>}
      {peer.telegram_id && <><dt>Telegram ID</dt><dd><code>{peer.telegram_id}</code></dd></>}
      {counts && <>
        <dt>{info.topic === null ? "Archived chat" : "Archived topic"}</dt>
        <dd>{counts.messages.toLocaleString()} messages · {counts.media.toLocaleString()} attachments</dd>
        <dt>Verified originals</dt><dd>{counts.originals.toLocaleString()} · {formattedBytes(counts.original_bytes)}</dd>
      </>}
    </dl>
    {sourceMessage && <CopyMessageLink {...sourceMessage} />}
    {(first || media || edited || deleted) && <div className="peer-info-actions">
      {first && oldest && <button type="button" className="quiet" onClick={() => first(oldest)}>Oldest captured message</button>}
      {media && <button type="button" className="quiet" onClick={event => media(event.currentTarget)}>Shared media</button>}
      {edited && <button type="button" className="quiet" onClick={edited}>{historyFilterLabel("Edited messages in chat", history_counts?.edited)}</button>}
      {deleted && <button type="button" className="quiet" onClick={deleted}>{historyFilterLabel("Deleted messages in chat", history_counts?.deleted)}</button>}
    </div>}
  </div>;
}

function Avatar({ bytes, name, large = false }: { bytes: string | null; name: string; large?: boolean }) {
  const [asset, setAsset] = useState<{ bytes: string; url: string } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    setFailed(false);
    if (!bytes) return;
    const blob = new Blob([Uint8Array.from(atob(bytes), character => character.charCodeAt(0))], { type: "image/jpeg" });
    const url = URL.createObjectURL(blob);
    setAsset({ bytes, url });
    return () => URL.revokeObjectURL(url);
  }, [bytes]);
  return <span className="avatar peer-avatar" data-large={large}>
    {!failed && asset?.bytes === bytes ? <img alt={`Profile photo for ${name}`} src={asset.url} onError={() => setFailed(true)} />
      : <span aria-hidden="true">{name.trim().slice(0, 2).toLocaleUpperCase()}</span>}
  </span>;
}

export function chooseProfilePhoto(index: number, by: -1 | 1, loaded: number, more: boolean) {
  if (loaded === 0) return { index: 0, load: false };
  const next = Math.max(0, index + by);
  return next >= loaded ? { index: more ? loaded : loaded - 1, load: more } : { index: next, load: false };
}

export function handleProfilePhotoKey(event: KeyboardEvent<HTMLDialogElement>, move: (by: -1 | 1) => void) {
  if (!viewerKey(event) || (event.key !== "ArrowLeft" && event.key !== "ArrowRight")) return;
  event.preventDefault();
  event.stopPropagation();
  move(event.key === "ArrowLeft" ? -1 : 1);
}

export function ProfilePhotoHistory({ grant, scope, message, lock, name, close, trigger }: ProfileScope & {
  name: string; close: () => void; trigger: HTMLButtonElement | null;
}) {
  const [page, setPage] = useState<ProfilePhotos | null>(null);
  const [continuation, setContinuation] = useState<ProfilePhotoContinuation | null>(null);
  const [index, setIndex] = useState(0);
  const [loading, setLoading] = useState(true);
  const [failed, setFailed] = useState(false);
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const operation = new AbortController();
    setLoading(true);
    setFailed(false);
    void loadProfilePhotos(grant, scope, operation.signal, message, continuation).then(result => {
      if (operation.signal.aborted) return;
      setPage(current => !current || continuation === null ? result : { ...result, photos: [...current.photos, ...result.photos] });
    }).catch((failure: unknown) => {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setFailed(true);
    }).finally(() => { if (!operation.signal.aborted) setLoading(false); });
    return () => operation.abort();
  }, [grant, scope.account, scope.chat, message, lock, continuation, retry]);

  const shown = Math.min(index, Math.max(0, (page?.photos.length ?? 1) - 1));
  const photo = page?.photos[shown];
  const next = page?.next != null && page.snapshot !== null ? { before: page.next, snapshot: page.snapshot } : null;
  function move(by: -1 | 1) {
    if (loading || !page) return;
    const destination = chooseProfilePhoto(shown, by, page.photos.length, next !== null);
    setIndex(destination.index);
    if (destination.load) setContinuation(next);
  }
  return <ReaderSettingsDialog title="Profile photo history" close={close} trigger={trigger} onKeyDown={event => handleProfilePhotoKey(event, move)}>
    {failed && <p role="alert" className="error">Could not load profile photos.
      <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {loading && <p role="status">Loading profile photos…</p>}
    {photo && page && <ProfilePhotoCaption photo={photo} name={name} index={shown} total={page.total} />}
    {page?.total === 0 && <p className="note">No profile photos were retained.</p>}
    {photo && <div className="peer-info-actions">
      <button type="button" className="quiet" aria-disabled={shown === 0 || loading} onClick={() => move(-1)}>Previous photo</button>
      <button type="button" className="quiet" aria-disabled={shown + 1 === page?.total || loading} onClick={() => move(1)}>Next photo</button>
    </div>}
  </ReaderSettingsDialog>;
}

export function ProfilePhotoCaption({ photo, name, index, total }: { photo: ProfilePhoto; name: string; index: number; total: number }) {
  const { dateTime } = useDisplayTime();
  return <figure className="photo-history-figure">
    {photo.thumbnail ? <Avatar key={photo.id} bytes={photo.thumbnail} name={name} large />
      : <p className="note">Image bytes were unavailable.</p>}
    <figcaption aria-live="polite" aria-atomic="true">
      <strong>{index + 1} of {total}</strong> · {photo.current ? "Current photo" : "Earlier photo"}
      <p className="note">Captured {dateTime(photo.observed_at)}{photo.thumbnail && " · Telegram thumbnail"}</p>
    </figcaption>
  </figure>;
}
