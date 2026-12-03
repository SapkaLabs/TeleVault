import { useEffect, useState, type MouseEvent } from "react";
import { loadStorage, type DashboardAccount, type DashboardSample, type ReaderAccount, type Storage } from "./reader-api";
import { changeFeedPath, configurationPath, dashboardPath, viewerPath } from "./reader-route";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { WorkPanel } from "./work";
import { useDisplayTime } from "./display-time";
import { formattedBytes } from "./format-bytes";

export type Navigate = (path: string) => void;
export type DashboardReport = { sample: DashboardSample; receivedAt: number };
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
  live_capture: "capture retry", connection: "connection retry", telegram: "Telegram retry",
  peer: "chat retry", original_transfer: "original download retry",
};
const coverageLabels: Record<NonNullable<DashboardAccount["last_capture_coverage"]>, string> = {
  unverified: "Coverage could not be verified", interrupted: "Capture coverage interrupted", ambiguous: "Ambiguous source changes",
};
const active = (account: DashboardAccount) => account.capture === "receiving" || account.capture === "backfilling";
const captureWork: Record<DashboardAccount["capture"], string> = {
  receiving: "Watching for new messages", backfilling: "Importing message history", paused: "Paused by operator",
  waiting: "Waiting for Telegram", stale: "No recent successful Telegram check", interrupted: "Telegram capture interrupted",
  off: "No chats selected",
};
const connectionWork: Partial<Record<DashboardAccount["connection"], string>> = {
  disconnected: "Account disconnected", signing_in: "Signing in to Telegram",
  interrupted: "Telegram authorization check interrupted", revoking: "Waiting for Telegram to confirm disconnection",
};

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

function MediaReportAge({ media }: { media: MediaWork }) {
  const { dateTime } = useDisplayTime();
  if (!media.reports_stale) return null;
  return <small>Download reports are stale.{media.sampled_at &&
    <> Queue sampled <time dateTime={media.sampled_at}>{dateTime(Date.parse(media.sampled_at) / 1000)}</time>.</>}</small>;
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

function useDashboardClock(report: DashboardReport | null, live: boolean) {
  const [tick, setTick] = useState(() => performance.now());
  useEffect(() => {
    if (!live || !report || !report.sample.accounts.some(account =>
      account.capture_retry || account.media?.activity?.last_data_at || account.media?.activity?.retry_at)) return;
    setTick(performance.now());
    const timer = window.setInterval(() => setTick(performance.now()), 1000);
    return () => window.clearInterval(timer);
  }, [report, live]);
  if (!report || !live) return null;
  return Date.parse(report.sample.sampled_at) + Math.max(0, tick - report.receivedAt);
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

function matchesStoredTransferRetry({ reported, stored }: { reported: string; stored: string }) {
  // SQLite rounds Telegram waits up to whole seconds. Even sub-millisecond .NET ticks count.
  const wholeSeconds = Math.floor(Date.parse(reported) / 1000);
  const roundedSeconds = wholeSeconds + (/\.\d*[1-9]/.test(reported) ? 1 : 0);
  return reported === stored || roundedSeconds * 1000 === Date.parse(stored);
}

function CurrentWork({ account, now }: { account: DashboardAccount; now: number | null }) {
  const { dateTime } = useDisplayTime();
  const stale = now === null;
  const retry = account.capture_retry;
  const media = account.media;
  const mediaAttention = media?.attention ?? 0;
  const mediaRetry = media?.activity?.phase === "retry_wait" ? media.activity.retry_at : null;
  const sameTransferRetry = retry?.scope === "original_transfer" && mediaRetry && matchesStoredTransferRetry({ reported: retry.at, stored: mediaRetry });
  const distinctTransferRetries = retry?.scope === "original_transfer" && mediaRetry && !sameTransferRetry;
  const staleMedia = stale || media?.reports_stale === true;
  const connectionIssue = account.connection === "revoking" || account.connection === "interrupted" ||
    account.capture === "interrupted" || account.capture === "stale";
  function deadline({ label, at, lastReported }: { label: string; at: string; lastReported: boolean }) {
    const due = !lastReported && now !== null && Date.parse(at) <= now;
    return <span className={lastReported ? "note" : "work-warning"}>{lastReported ? "Previously scheduled " : due ? "Awaiting " : "Next "}
      {label}{due ? " · eligible since " : " "}<time dateTime={at}>{dateTime(Date.parse(at) / 1000, "second")}</time></span>;
  }
  return <div className="current-work">
    <span className={connectionIssue && !stale ? "work-warning" : undefined}>
      {stale && "Last report · "}{connectionWork[account.connection] ?? captureWork[account.capture]}</span>
    {account.backfill_batches != null &&
      <small>{account.backfill_batches.toLocaleString()} backfill {account.backfill_batches === 1 ? "batch" : "batches"} captured in this job</small>}
    {retry && deadline({ label: distinctTransferRetries ? "Telegram transfer retry" : captureRetryLabels[retry.scope],
      at: sameTransferRetry && !staleMedia ? mediaRetry : retry.at, lastReported: stale })}
    {mediaRetry && !sameTransferRetry && deadline({ label: distinctTransferRetries ? "queued download retry" : captureRetryLabels.original_transfer,
      at: mediaRetry, lastReported: staleMedia })}
    {mediaAttention > 0 && <span className={staleMedia ? "note" : "work-attention"}>{staleMedia && "Last queue sample · "}{mediaReviewLabel(mediaAttention)}</span>}
    {account.capture_work_needs_review && <span className={stale ? "note" : "work-attention"}>{stale && "Last report · "}Capture work needs review</span>}
    {account.needs_attention && !connectionIssue && !retry && !mediaRetry && !mediaAttention && !account.capture_work_needs_review &&
      <span>Review account activity</span>}
  </div>;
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
          <Follow to={viewerPath(account.id)} navigate={navigate} className="quiet" focusKey={`viewer-${account.id}`}>Open viewer</Follow>
        </li>)}
      </ul>}
    </section>
  </div>;
}

export function Dashboard({ grant, selected, report, stale, error, retry, navigate, sequence, lock, mediaReady }: {
  grant: BrowserGrant; selected: ChatScope["account"] | null; report: DashboardReport | null;
  stale: boolean; error: string; retry: () => void; navigate: Navigate; sequence: number | undefined;
  lock: () => void; mediaReady: boolean;
}) {
  const { dateTime } = useDisplayTime();
  const displayTime = (value: string) => dateTime(Date.parse(value) / 1000);
  const [filter, setFilter] = useState<Filter>("all");
  const lastSample = stale || Boolean(error);
  const now = useDashboardClock(report, !lastSample);
  const sample = report?.sample;
  const accounts = sample?.accounts ?? [];
  const overviewCounts = [["Accounts", accounts.length], ["Capturing", accounts.filter(active).length],
    ["Paused", accounts.filter(item => item.capture === "paused").length],
    ["Needs attention", accounts.filter(item => item.needs_attention).length]] as const;
  const account = selected === null ? null : accounts.find(item => item.id === selected);
  const contactAt = account?.last_successful_contact_at ?? account?.last_capture_check_at;
  const visible = accounts.filter(item => filter === "all" || (filter === "active" ? active(item) : item.needs_attention));
  const recent = accounts.filter(item => item.last_capture_at !== null)
    .sort((left, right) => (right.last_capture_at ?? "").localeCompare(left.last_capture_at ?? "")).slice(0, 8);

  return <div className="dashboard">
    <header className="page-heading">
      <div>
        {selected !== null && <Follow to="/" navigate={navigate} focusKey="all-accounts">All accounts</Follow>}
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
        <Follow to={account ? viewerPath(account.id) : "/configuration/telegram-accounts"} navigate={navigate}
          className={account ? "primary" : "quiet"} focusKey={account ? "activity-viewer" : "manage-accounts"}>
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
          <CaptureStatus account={account} stale={lastSample} />
          <CurrentWork account={account} now={now} />
          <Follow to={changeFeedPath(account.id)} navigate={navigate} focusKey="account-changes">What changed</Follow>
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
          <MediaReportAge media={account.media} />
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
        {overviewCounts.map(([label, count]) => <div key={label} data-empty={count === 0}><dt>{label}</dt><dd>{count}</dd></div>)}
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
                <td role="cell" data-label="Capture state"><CaptureStatus account={item} stale={lastSample} /></td>
                <td role="cell" data-label="Current work"><CurrentWork account={item} now={now} /></td>
                <td role="cell" data-label="Media downloaded"><MediaCount media={item.media} />
                  {item.media && mediaTotal(item.media) > 0 && <progress className="media-progress-bar" value={item.media.verified}
                    max={mediaTotal(item.media)} aria-label={`${item.name} verified originals`} />}
                  {item.media && item.media.source_unavailable > 0 && <small>{item.media.source_unavailable.toLocaleString()} unavailable</small>}
                  {item.media && <MediaReportAge media={item.media} />}</td>
                <td role="cell" data-label="Last capture">{item.last_capture_at ? <time dateTime={item.last_capture_at}>{displayTime(item.last_capture_at)}</time>
                  : <span className="note">No capture recorded</span>}
                  {item.last_capture_coverage && <small>{coverageLabels[item.last_capture_coverage]}</small>}</td>
                <td role="cell"><div className="row-actions">
                  <Follow to={dashboardPath(item.id)} navigate={navigate} focusKey={`activity-${item.id}`}>Activity</Follow>
                  <Follow to={viewerPath(item.id)} className="quiet" navigate={navigate} focusKey={`viewer-${item.id}`}>Open viewer</Follow>
                </div></td>
              </tr>)}</tbody>
            </table></div>}
        </section>
        <WorkerFootprint grant={grant} stale={lastSample} lock={lock} navigate={navigate} accounts={accounts} now={now} />
        <section className="dashboard-panel recent-capture" aria-labelledby="activity-heading">
          <div className="panel-heading"><h2 id="activity-heading">Recent activity</h2><small className="note">Latest capture per account</small></div>
          {recent.length === 0 ? <p className="note panel-empty">No capture recorded.</p>
            : <ul className="capture-activity">{recent.map(item => <li key={item.id}>
              <Follow to={dashboardPath(item.id)} navigate={navigate} focusKey={`recent-${item.id}`}>{item.name}</Follow>
              <span>{item.last_capture_kind ? captureKinds[item.last_capture_kind] : "Capture recorded"}</span>
              <time dateTime={item.last_capture_at ?? undefined}>{displayTime(item.last_capture_at ?? "")}</time>
            </li>)}</ul>}
        </section>
      </div>
    </>}
  </div>;
}
