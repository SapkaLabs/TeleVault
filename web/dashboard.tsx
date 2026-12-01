import { useEffect, useRef, useState, type MouseEvent } from "react";
import { loadStorage, type DashboardAccount, type DashboardSample, type ReaderAccount, type Storage } from "./reader-api";
import { changeFeedPath, configurationPath, dashboardPath, viewerPath } from "./reader-route";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { WorkPanel } from "./work";
import { useDisplayTime } from "./display-time";
import { formattedBytes } from "./format-bytes";

export type Navigate = (path: string) => void;
type Filter = "all" | "active" | "attention";
type MediaWork = NonNullable<DashboardAccount["media"]>;

const captureLabels: Record<DashboardAccount["capture"], string> = {
  receiving: "Live sync", backfilling: "Backfilling", waiting: "Waiting for capture",
  paused: "Paused", off: "Off", interrupted: "Interrupted", stale: "Capture check stale",
};
const connectionLabels: Record<DashboardAccount["connection"], string> = {
  connected: "Authorized", disconnected: "Disconnected", signing_in: "Signing in",
  interrupted: "Authorization interrupted", revoking: "Revocation pending",
};
const captureKinds: Record<NonNullable<DashboardAccount["last_capture_kind"]>, string> = {
  legacy: "Imported archive", live: "Live capture", backfill: "History capture", reconciliation: "Reconciliation",
};
const captureRetryLabels: Record<NonNullable<DashboardAccount["capture_retry"]>["scope"], string> = {
  live_capture: "Next capture retry", connection: "Next connection retry", telegram: "Telegram retry after",
  peer: "Next chat retry", original_transfer: "Next original download retry",
};
const coverageLabels: Record<NonNullable<DashboardAccount["last_capture_coverage"]>, string> = {
  unverified: "Coverage could not be verified", interrupted: "Capture coverage interrupted", ambiguous: "Ambiguous source changes",
};
const active = (account: DashboardAccount) => account.capture === "receiving" || account.capture === "backfilling";

function formatMediaDuration(seconds: number) {
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor(seconds % 3600 / 60);
  const remainingSeconds = seconds % 60;
  return [hours && `${hours} hr`, minutes && `${minutes} min`, remainingSeconds && `${remainingSeconds} sec`]
    .filter(Boolean).join(" ");
}

function mediaTotal(media: MediaWork) {
  return media.verified + media.queued + media.running + media.source_unavailable + media.attention;
}

function mediaReviewLabel(count: number) {
  return count === 1 ? "1 media file needs review" : `${count.toLocaleString()} media files need review`;
}

function mediaActivityLabel(media: MediaWork | null | undefined, now: number | null) {
  if (!media) return "Queue status unavailable";
  if (now === null) return "Showing the last sample";
  if (media.reports_stale) return "Download reports are stale";
  const { activity } = media;
  const age = activity?.last_data_at ? Math.max(0, Math.floor((now - Date.parse(activity.last_data_at)) / 1000)) : null;
  const recent = age !== null && age < 10;
  switch (activity?.phase) {
    case "receiving": {
      const files = activity.receiving_files ?? 0;
      const downloading = files > 0 ? `${files} ${files === 1 ? "file" : "files"} downloading` : "Downloading";
      const saved = formattedBytes(activity.received);
      const amount = activity.expected != null ? `${saved} of ${formattedBytes(activity.expected)} saved`
        : activity.received > 0 ? `${saved} saved` : null;
      const inFlight = media.uncommitted_bytes ? `${formattedBytes(media.uncommitted_bytes)} received, pending commit` : null;
      return [recent || inFlight ? downloading : "Waiting for download data", amount, inFlight,
        age !== null && !recent ? `Last data ${formatMediaDuration(age)} ago` : null,
      ].filter(Boolean).join(" · ");
    }
    case "verifying": return "Verifying files";
    case "retry_wait": {
      const seconds = activity.retry_at ? Math.ceil((Date.parse(activity.retry_at) - now) / 1000) : 0;
      return seconds > 0 ? `Retry in ${formatMediaDuration(seconds)}` : "Waiting to retry";
    }
    case "queued": return "Queued for download";
    case "paused": return "Downloads paused";
    case "idle":
    case undefined:
      if (media.attention > 0) return mediaReviewLabel(media.attention);
      if (media.source_unavailable > 0) return "Some files are unavailable";
      if (media.queued + media.running > 0) return "Waiting to download";
      return media.verified > 0 ? "Downloads complete" : "No media discovered yet";
  }
}

function MediaCount({ media }: { media: DashboardAccount["media"] }) {
  return <strong className="media-count">{media ? `${media.verified.toLocaleString()} / ${mediaTotal(media).toLocaleString()}` : "—"}</strong>;
}

function WorkerMediaDownloads({ accounts, now, navigate }: {
  accounts: readonly DashboardAccount[]; now: number | null; navigate: Navigate;
}) {
  const totals = accounts.reduce((sum, { media }) => {
    if (!media) return { ...sum, incomplete: true };
    return { verified: sum.verified + media.verified, remaining: sum.remaining + media.queued + media.running,
      total: sum.total + mediaTotal(media), attention: sum.attention + media.attention,
      unavailable: sum.unavailable + media.source_unavailable, speed: sum.speed + (media.bytes_per_second ?? 0),
      incomplete: sum.incomplete, speedUnknown: sum.speedUnknown || media.reports_stale === true || media.bytes_per_second === undefined };
  }, { verified: 0, remaining: 0, total: 0, attention: 0, unavailable: 0, speed: 0, incomplete: false, speedUnknown: false });
  const showSpeed = now !== null && !totals.incomplete && !totals.speedUnknown;
  const blocked = [totals.attention > 0 && `${totals.attention.toLocaleString()} need attention`,
    totals.unavailable > 0 && `${totals.unavailable.toLocaleString()} unavailable`].filter(Boolean).join(" · ");
  return <section className="worker-downloads" aria-label="Media downloads">
    <div className="worker-download-heading">
      <h3>Media downloads</h3>
      <div className="combined-download-speed">
        <strong>{!showSpeed ? "—" : totals.speed > 0 ? `${formattedBytes(totals.speed)}/s` : "No recent data"}</strong>
        <small className="note">Combined · 30s avg</small>
      </div>
    </div>
    <dl className="worker-download-totals">
      {([["Files remaining", totals.remaining], ["Files downloaded", totals.verified], ["Total files", totals.total]] as const)
        .map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{totals.incomplete ? "—" : value.toLocaleString()}</dd></div>)}
    </dl>
    <progress className="media-progress-bar" max={Math.max(1, totals.total)} value={totals.incomplete ? 0 : totals.verified}
      aria-label="Files downloaded across all accounts" aria-hidden={totals.incomplete || totals.total === 0} />
    <p className="worker-download-note note" title={blocked || undefined}>
      {totals.incomplete ? "Some account counts are unavailable" : blocked}
    </p>
    <div className="worker-queue-heading"><h3>Download queues</h3><small className="note">Downloaded / total</small></div>
    {accounts.length === 0 ? <p className="note">No account queues yet</p> : <ul className="worker-queues">
      {accounts.map(({ id, name, media }) => {
        const status = mediaActivityLabel(media, now);
        const total = media ? mediaTotal(media) : 0;
        return <li className="worker-queue" key={id}>
          <div className="worker-queue-heading">
            <Follow className="worker-queue-account" to={dashboardPath(id)} navigate={navigate}>{name}</Follow>
            <MediaCount media={media} />
          </div>
          <progress className="media-progress-bar" max={Math.max(1, total)} value={media?.verified ?? 0}
            aria-label={`${name} files downloaded`} aria-hidden={total === 0} />
          <small className="worker-queue-status" data-phase={now === null ? undefined : media?.activity?.phase} title={status}>{status}</small>
        </li>;
      })}
    </ul>}
  </section>;
}

function useMediaClock(sample: DashboardSample | null, live: boolean) {
  const anchor = useRef<{ sample: DashboardSample; started: number } | null>(null);
  const [elapsed, setElapsed] = useState<{ sample: DashboardSample; milliseconds: number } | null>(null);
  useEffect(() => {
    if (!sample || !sample.accounts.some(account =>
      account.media?.activity?.last_data_at || account.media?.activity?.retry_at)) return;
    if (anchor.current?.sample !== sample) anchor.current = { sample, started: performance.now() };
    if (!live) return;
    const { started } = anchor.current;
    const timer = window.setInterval(() => setElapsed({ sample, milliseconds: performance.now() - started }), 1000);
    return () => window.clearInterval(timer);
  }, [sample, live]);
  if (!sample || !live) return null;
  return Date.parse(sample.sampled_at) + (elapsed?.sample === sample ? elapsed.milliseconds : 0);
}

export function Follow({ to, navigate, children, className, current, focusKey, menu }: {
  to: string; navigate: Navigate; children: React.ReactNode; className?: string;
  current?: boolean; focusKey?: string; menu?: boolean;
}) {
  function follow(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey || event.defaultPrevented) return;
    event.preventDefault();
    navigate(to);
  }
  return <a href={to} onClick={follow} role={menu ? "menuitem" : undefined} tabIndex={menu ? -1 : undefined}
    className={className} aria-current={current ? "page" : undefined}
    data-route-focus={focusKey}>{children}</a>;
}

function WorkerFootprint({ grant, stale, lock, navigate, accounts, now }: {
  grant: BrowserGrant; stale: boolean; lock: () => void; navigate: Navigate; accounts: readonly DashboardAccount[]; now: number | null;
}) {
  const [result, setResult] = useState<{ grant: BrowserGrant; sample: Storage } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    let timer: number | undefined;
    async function read() {
      try {
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)]);
        const sample = await loadStorage(grant, signal, true);
        if (!controller.signal.aborted) { setResult({ grant, sample }); setFailed(false); }
      } catch (failure) {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setFailed(true);
      } finally {
        if (!controller.signal.aborted) timer = window.setTimeout(read, 10_000);
      }
    }
    void read();
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [grant, lock]);
  return <WorkerResourceSample sample={result?.grant === grant ? result.sample : null} stale={stale} failed={failed} navigate={navigate}>
    <WorkerMediaDownloads accounts={accounts} now={now} navigate={navigate} />
  </WorkerResourceSample>;
}

export function WorkerResourceSample({ sample, stale, failed, navigate, children }: {
  sample: Storage | null; stale: boolean; failed: boolean; navigate: Navigate; children?: React.ReactNode;
}) {
  const { dateTime } = useDisplayTime();
  const ownerDetails = sample?.folder != null;
  return <section className="dashboard-panel worker-footprint" aria-label="Shared archive worker">
    <div className="panel-heading"><h2>Archive worker</h2><span className="note">Shared across accounts</span></div>
    {children}
    {!sample && <p className="panel-empty note">{failed ? "Resource sample unavailable" : "Loading resource sample…"}</p>}
    {sample && <dl className="worker-metrics">
      <div><dt>Process memory</dt><dd>{sample.process_bytes === undefined ? "Unknown" : `${(sample.process_bytes / 2 ** 20).toFixed(0)} MiB`}</dd></div>
      <div><dt>Free space on archive volume</dt><dd>{sample.free_bytes === null ? "Unknown" : `${(sample.free_bytes / 2 ** 30).toFixed(1)} GiB`}</dd></div>
      {ownerDetails && <>
        <div><dt>Database and journal</dt><dd>{sample.database_bytes == null ? "Unknown" : formattedBytes(sample.database_bytes)}</dd></div>
        <div><dt>Verified media</dt><dd>{sample.verified_media_bytes == null ? "Unknown" : formattedBytes(sample.verified_media_bytes)}</dd></div>
      </>}
    </dl>}
    {sample && (stale || failed) && <p className="panel-empty note">{sample.sampled_at
      ? `Showing the resource sample from ${dateTime(Date.parse(sample.sampled_at) / 1000)}.`
      : "Showing the last resource sample."}</p>}
    {sample?.sampled_at && !stale && !failed && <p className="panel-empty note">Sampled {dateTime(Date.parse(sample.sampled_at) / 1000)}</p>}
    {sample && ownerDetails && <div className="panel-empty">
      {sample.details_sampled_at && <p className="note">Storage totals sampled {dateTime(Date.parse(sample.details_sampled_at) / 1000)}</p>}
      <Follow to="/configuration/storage" navigate={navigate}>Storage details</Follow>
    </div>}
    {sample?.low_space && <p className="panel-empty error">Original downloads may wait for free space.</p>}
  </section>;
}

export function CaptureStatus({ account, stale = false }: { account: DashboardAccount; stale?: boolean }) {
  const { dateTime } = useDisplayTime();
  const check = account.last_successful_contact_at ?? account.last_capture_check_at;
  const title = check ? `Last successful Telegram check ${dateTime(Date.parse(check) / 1000)}` : undefined;
  return <span className="capture-status" data-tone={stale ? "unknown" : account.capture} title={title}>
    {stale && "Last reported · "}{captureLabels[account.capture]}
  </span>;
}

function CurrentWork({ account }: { account: DashboardAccount }) {
  const { dateTime } = useDisplayTime();
  const retry = account.capture_retry;
  const mediaAttention = account.media?.attention ?? 0;
  const connectionIssue = account.connection === "revoking" ? "Waiting for Telegram to confirm disconnection"
    : account.connection === "interrupted" ? "Telegram authorization check interrupted"
    : account.capture === "interrupted" ? "Telegram capture interrupted"
    : account.capture === "stale" ? "No recent successful Telegram check" : null;
  if (connectionIssue || retry || mediaAttention > 0 || account.capture_work_needs_review || account.needs_attention) {
    return <div className="current-work">
      {connectionIssue && <span className="work-warning">{connectionIssue}</span>}
      {retry && <span className="work-warning">{captureRetryLabels[retry.scope]}{" "}
        <time dateTime={retry.at}>{dateTime(Date.parse(retry.at) / 1000)}</time></span>}
      {mediaAttention > 0 && <span className="work-attention">{mediaReviewLabel(mediaAttention)}</span>}
      {account.capture_work_needs_review && <span className="work-attention">Capture work needs review</span>}
      {!connectionIssue && !retry && !mediaAttention && !account.capture_work_needs_review &&
        <span>Review account activity</span>}
    </div>;
  }
  if (account.capture === "backfilling") return <div className="current-work">Importing message history
    {account.backfill_batches != null && <small>{account.backfill_batches.toLocaleString()} batches in current job</small>}
  </div>;
  if (account.capture === "off") return <span>{account.connection === "disconnected" ? "Account disconnected"
    : account.connection === "signing_in" ? "Signing in to Telegram" : "No chats selected"}</span>;
  if (account.capture === "receiving") return <span>Watching for new messages</span>;
  if (account.capture === "paused") return <span>Paused by operator</span>;
  return <span>Waiting for Telegram</span>;
}

export function AccountIdentity({ account }: { account: Pick<DashboardAccount, "id" | "name"> }) {
  return <span className="account-identity" data-account-color={account.id % 4}>
    <span className="avatar" aria-hidden="true">{account.name.trim().slice(0, 2).toLocaleUpperCase()}</span>
    <span>{account.name}</span>
  </span>;
}

export function SharedArchiveDashboard({ accounts, error, retry, navigate }: {
  accounts: ReaderAccount[] | null; error: string; retry: () => void; navigate: Navigate;
}) {
  return <div className="dashboard">
    <header className="page-heading">
      <div><h1 tabIndex={-1} data-page-heading>Shared archives</h1><p className="note">Read-only access</p></div>
    </header>
    <section className="dashboard-panel" aria-label="Shared Telegram accounts">
      {error && <p role="alert" className="panel-empty">{error} <button className="quiet" onClick={retry}>Retry</button></p>}
      {!accounts && !error && <p className="panel-empty" role="status">Loading shared archives…</p>}
      {accounts?.length === 0 && <p className="panel-empty">No archives have been shared with this reader.</p>}
      {accounts && accounts.length > 0 && <ul className="shared-archives">
        {accounts.map(account => <li key={account.id}>
          <AccountIdentity account={account} />
          <Follow to={viewerPath(account.id)} navigate={navigate} className="quiet">Open viewer</Follow>
        </li>)}
      </ul>}
    </section>
  </div>;
}

export function Dashboard({ grant, selected, sample, stale, error, retry, navigate, sequence, lock, mediaReady }: {
  grant: BrowserGrant; selected: ChatScope["account"] | null; sample: DashboardSample | null;
  stale: boolean; error: string; retry: () => void; navigate: Navigate; sequence: number | undefined;
  lock: () => void; mediaReady: boolean;
}) {
  const { dateTime } = useDisplayTime();
  const displayTime = (value: string) => dateTime(Date.parse(value) / 1000);
  const [filter, setFilter] = useState<Filter>("all");
  const mediaNow = useMediaClock(sample, !stale && !error);
  const accounts = sample?.accounts ?? [];
  const account = selected === null ? null : accounts.find(item => item.id === selected);
  const contactAt = account?.last_successful_contact_at ?? account?.last_capture_check_at;
  const visible = accounts.filter(item => filter === "all" || (filter === "active" ? active(item) : item.needs_attention));
  const recent = accounts.filter(item => item.last_capture_at !== null)
    .sort((left, right) => (right.last_capture_at ?? "").localeCompare(left.last_capture_at ?? "")).slice(0, 8);

  return <div className="dashboard">
    <header className="page-heading">
      <div>
        {selected !== null && <Follow to="/" navigate={navigate}>All accounts</Follow>}
        <h1 tabIndex={-1} data-page-heading>{account ? `${account.name} activity` : "Account dashboard"}</h1>
        {account ? <p className="note">{connectionLabels[account.connection]} · {account.selected_chats} selected chats</p>
          : <p className="note dashboard-freshness" role={sample && (stale || error) ? "status" : undefined}>
            {sample && (stale || error) && selected === null ? `Showing the last sample from ${displayTime(sample.sampled_at)}.`
              : "Capture activity and archive health across your Telegram accounts."}
          </p>}
      </div>
      <div className="heading-actions">
        {account && <Follow to={configurationPath("telegram-accounts", account.id)} navigate={navigate}
          className="quiet" focusKey="manage-account">Manage account</Follow>}
        <Follow to={account ? viewerPath(account.id) : "/configuration/telegram-accounts"} navigate={navigate} className={account ? "primary" : "quiet"}>
          {account ? "Open viewer" : "Manage accounts"}
        </Follow>
      </div>
    </header>
    {error && <p role="alert" className="error">{error} <button className="quiet" onClick={retry}>Retry</button></p>}
    {!sample && !error && <p role="status">Loading account dashboard…</p>}
    {sample && selected !== null && (stale || error) && <p role="status" className="dashboard-stale">Showing the last sample from {displayTime(sample.sampled_at)}.</p>}
    {sample && selected !== null && !account && <p role="status">This archive is unavailable.</p>}
    {account && <>
      <section className="dashboard-panel account-summary" aria-label="Account status">
        <div className="account-status-line">
          <CaptureStatus account={account} stale={stale || Boolean(error)} />
          <CurrentWork account={account} />
          <Follow to={changeFeedPath(account.id)} navigate={navigate}>What changed</Follow>
        </div>
        <dl className="account-facts">
          <div><dt>Last capture</dt><dd>{account.last_capture_at
            ? <time dateTime={account.last_capture_at}>{displayTime(account.last_capture_at)}</time> : "No capture recorded"}
            {account.last_capture_kind && ` · ${captureKinds[account.last_capture_kind]}`}
            {account.last_capture_coverage && <small>{coverageLabels[account.last_capture_coverage]}</small>}</dd></div>
          {contactAt && <div><dt>Last successful Telegram check</dt><dd><time dateTime={contactAt}>{displayTime(contactAt)}</time></dd></div>}
          {account.last_committed_change_at && <div><dt>Last committed message change</dt><dd>
            <time dateTime={account.last_committed_change_at}>{displayTime(account.last_committed_change_at)}</time></dd></div>}
        </dl>
        {account.has_known_capture_gap && <p className="note">Earlier capture coverage has gaps.</p>}
      </section>
      <WorkPanel key={account.id} grant={grant} sequence={sequence} lock={lock} mediaReady={mediaReady}
        backendKnown={!stale && !error} account={account.id} />
      <section className="dashboard-panel account-summary" aria-label="Processing summary">
        <h2>Processing</h2>
        {account.media && <div className="account-media-progress">
          <h3>Media downloaded</h3>
          <MediaCount media={account.media} />
        </div>}
        {account.media ? <dl className="worker-metrics">
          <div><dt>Queued or waiting</dt><dd>{account.media.queued.toLocaleString()}</dd></div>
          <div><dt>Running</dt><dd>{account.media.running.toLocaleString()}</dd></div>
          <div><dt>Verified</dt><dd>{account.media.verified.toLocaleString()}</dd></div>
          <div><dt>Source unavailable</dt><dd>{account.media.source_unavailable.toLocaleString()}</dd></div>
          <div><dt>Needs attention</dt><dd>{account.media.attention.toLocaleString()}</dd></div>
        </dl> : <p className="note">Processing counts unavailable.</p>}
        {account.processing && <p className="note">
          {account.processing.kind === "transcription" ? "Transcription" : "Compression"}
          {" · "}{{
            processing: "Processing", complete: "Complete", no_savings: "No space saved",
            superseded: "Source changed", canceled: "Canceled", failed: "Failed",
          }[account.processing.state]}
        </p>}
        <p className="note">{sample?.transcript_connector_ready === undefined ? "Transcript connector status unavailable"
          : sample.transcript_connector_ready ? "Transcript connector ready" : "No transcript connector configured"}</p>
        <p className="note">{account.last_statistics_at ? `Statistics calculated ${displayTime(account.last_statistics_at)}` : "Statistics have not been calculated yet."}</p>
      </section>
    </>}
    {sample && selected === null && <>
      <dl className="dashboard-counts" aria-label="Workspace overview">
        <div><dt>Accounts</dt><dd>{accounts.length}</dd></div>
        <div><dt>Capturing</dt><dd>{accounts.filter(active).length}</dd></div>
        <div><dt>Paused</dt><dd>{accounts.filter(item => item.capture === "paused").length}</dd></div>
        <div><dt>Needs attention</dt><dd>{accounts.filter(item => item.needs_attention).length}</dd></div>
      </dl>
      <div className="dashboard-overview">
        <section className="dashboard-panel accounts-panel" aria-labelledby="accounts-heading">
          <div className="panel-heading">
            <h2 id="accounts-heading">Telegram accounts</h2>
            {accounts.length > 0 && <div className="account-filters" aria-label="Filter accounts">
              {(["all", "active", "attention"] as const).map(value => <button type="button" key={value}
                aria-pressed={filter === value} onClick={() => setFilter(value)}>
                {{ all: "All accounts", active: "Active", attention: "Attention" }[value]}
              </button>)}
            </div>}
          </div>
          {accounts.length === 0 ? <p className="note panel-empty">No Telegram accounts are available. Use Configuration to connect an account.</p>
            : visible.length === 0 ? <p className="note panel-empty">No accounts match this filter.</p>
            : <div className="dashboard-table"><table role="table" aria-labelledby="accounts-heading">
              <thead role="rowgroup"><tr role="row"><th scope="col" role="columnheader">Account</th><th scope="col" role="columnheader">Capture state</th>
                <th scope="col" role="columnheader">Current work</th><th scope="col" role="columnheader">Media downloaded</th>
                <th scope="col" role="columnheader">Last capture</th><th scope="col" role="columnheader">Actions</th></tr></thead>
              <tbody role="rowgroup">{visible.map(item => <tr role="row" key={item.id}>
                <th scope="row" role="rowheader"><Follow to={dashboardPath(item.id)} navigate={navigate} focusKey={`work-${item.id}`}><AccountIdentity account={item} /></Follow>
                  <small>{item.selected_chats} selected {item.selected_chats === 1 ? "chat" : "chats"} · {connectionLabels[item.connection]}</small></th>
                <td role="cell" data-label="Capture state"><CaptureStatus account={item} stale={stale || Boolean(error)} /></td>
                <td role="cell" data-label="Current work"><CurrentWork account={item} /></td>
                <td role="cell" data-label="Media downloaded"><MediaCount media={item.media} />
                  {item.media && mediaTotal(item.media) > 0 && <progress className="media-progress-bar" value={item.media.verified}
                    max={mediaTotal(item.media)} aria-label={`${item.name} verified originals`} />}</td>
                <td role="cell" data-label="Last capture">{item.last_capture_at ? <time dateTime={item.last_capture_at}>{displayTime(item.last_capture_at)}</time>
                  : <span className="note">No capture recorded</span>}
                  {item.last_capture_coverage && <small>{coverageLabels[item.last_capture_coverage]}</small>}</td>
                <td role="cell"><div className="row-actions">
                  <Follow to={dashboardPath(item.id)} navigate={navigate}>Activity</Follow>
                  <Follow to={viewerPath(item.id)} className="quiet" navigate={navigate} focusKey={`viewer-${item.id}`}>Open viewer</Follow>
                </div></td>
              </tr>)}</tbody>
            </table></div>}
        </section>
        <WorkerFootprint grant={grant} stale={stale || Boolean(error)} lock={lock} navigate={navigate} accounts={accounts} now={mediaNow} />
        <section className="dashboard-panel recent-capture" aria-labelledby="activity-heading">
          <div className="panel-heading"><h2 id="activity-heading">Recent activity</h2></div>
          {recent.length === 0 ? <p className="note panel-empty">No capture recorded.</p>
            : <ul className="capture-activity">{recent.map(item => <li key={item.id}>
              <Follow to={dashboardPath(item.id)} navigate={navigate}>{item.name}</Follow>
              <span>{item.last_capture_kind ? captureKinds[item.last_capture_kind] : "Capture recorded"}</span>
              <time dateTime={item.last_capture_at ?? undefined}>{displayTime(item.last_capture_at ?? "")}</time>
            </li>)}</ul>}
        </section>
      </div>
    </>}
  </div>;
}
