import { useEffect, useRef, useState, type MouseEvent } from "react";
import { loadStorage, type DashboardAccount, type DashboardSample, type ReaderAccount, type Storage } from "./reader-api";
import { changeFeedPath, configurationPath, dashboardPath, viewerPath } from "./reader-route";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { WorkPanel } from "./work";
import { useDisplayTime } from "./display-time";
import { formattedBytes } from "./format-bytes";

export type Navigate = (path: string) => void;
type Filter = "all" | "active" | "attention";

const captureLabels: Record<DashboardAccount["capture"], string> = {
  receiving: "Live capture", backfilling: "Backfilling", waiting: "Waiting for capture",
  paused: "Paused", off: "Off", interrupted: "Interrupted", stale: "Capture check stale",
};
const connectionLabels: Record<DashboardAccount["connection"], string> = {
  connected: "Authorized", disconnected: "Disconnected", signing_in: "Signing in",
  interrupted: "Authorization interrupted", revoking: "Revocation pending",
};
const captureKinds: Record<NonNullable<DashboardAccount["last_capture_kind"]>, string> = {
  legacy: "Imported archive", live: "Live capture", backfill: "History capture", reconciliation: "Reconciliation",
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

function mediaActivityLabel(media: NonNullable<DashboardAccount["media"]>, now: number) {
  const { activity, bytes_per_second = 0 } = media;
  const rate = bytes_per_second > 0 ? `${formattedBytes(bytes_per_second)}/s` : null;
  const age = activity?.last_data_at ? Math.max(0, Math.floor((now - Date.parse(activity.last_data_at)) / 1000)) : null;
  const recent = age !== null && age < 10;
  const average = rate && recent ? `${rate} (30s avg)` : null;
  switch (activity?.phase) {
    case "receiving": {
      const saved = formattedBytes(activity.received);
      const amount = activity.expected != null ? `${saved} of ${formattedBytes(activity.expected)} saved`
        : activity.received > 0 ? `${saved} saved` : null;
      const inFlight = media.uncommitted_bytes ? `${formattedBytes(media.uncommitted_bytes)} received, pending commit` : null;
      return [recent || inFlight ? "Downloading" : "Waiting for download data", amount, inFlight, average,
        age !== null && !recent ? `Last data ${formatMediaDuration(age)} ago` : null,
      ].filter(Boolean).join(" · ");
    }
    case "verifying": return average ? `Verifying files · ${average}` : "Verifying files";
    case "retry_wait": {
      const seconds = activity.retry_at ? Math.ceil((Date.parse(activity.retry_at) - now) / 1000) : 0;
      return seconds > 0 ? `Retry in ${formatMediaDuration(seconds)}` : "Waiting to retry";
    }
    case "queued": return average ? `Queued for download · ${average}` : "Queued for download";
    case "paused": return "Downloads paused";
    case "idle": return null;
    case undefined: return rate;
  }
}

function MediaDownloadProgress({ media, now }: { media: DashboardAccount["media"]; now: number | null }) {
  if (!media) return <span className="note">Unavailable</span>;
  const total = media.verified + media.queued + media.running + media.source_unavailable + media.attention;
  if (!total) return <span className="note">No media discovered yet</span>;
  const percent = Math.floor(media.verified / total * 100);
  const label = now === null ? null : mediaActivityLabel(media, now);
  return <div className="media-download-progress">
    <div>
      <strong>{percent}%</strong>{" "}
      <span>({media.verified.toLocaleString()}/{total.toLocaleString()})</span>
    </div>
    <progress max={total} value={media.verified} aria-label="Verified originals out of media discovered so far" />
    {media.reports_stale ? <small>Download reports are stale</small> : label && <small>{label}</small>}
  </div>;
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

function WorkerFootprint({ grant, stale, lock, navigate }: {
  grant: BrowserGrant; stale: boolean; lock: () => void; navigate: Navigate;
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
  return <WorkerResourceSample sample={result?.grant === grant ? result.sample : null} stale={stale} failed={failed} navigate={navigate} />;
}

export function WorkerResourceSample({ sample, stale, failed, navigate }: {
  sample: Storage | null; stale: boolean; failed: boolean; navigate: Navigate;
}) {
  const { dateTime } = useDisplayTime();
  const ownerDetails = sample?.folder != null;
  return <section className="dashboard-panel worker-footprint" aria-label="Shared archive worker">
    <div className="panel-heading"><h2>Archive worker</h2><span className="note">Shared across accounts</span></div>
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

export function CaptureStatus({ account }: { account: DashboardAccount }) {
  const { dateTime } = useDisplayTime();
  const check = account.last_capture_check_at;
  const title = check ? `Last successful Telegram check ${dateTime(Date.parse(check) / 1000)}` : undefined;
  return <span className="capture-status" data-tone={account.needs_attention ? "danger" : account.capture} title={title}>
    {captureLabels[account.capture]}
  </span>;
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
  const visible = accounts.filter(item => filter === "all" || (filter === "active" ? active(item) : item.needs_attention));
  const recent = accounts.filter(item => item.last_capture_at !== null)
    .sort((left, right) => (right.last_capture_at ?? "").localeCompare(left.last_capture_at ?? "")).slice(0, 8);

  return <div className="dashboard">
    <header className="page-heading">
      <div>
        {selected !== null && <Follow to="/" navigate={navigate}>All accounts</Follow>}
        <h1 tabIndex={-1} data-page-heading>{account?.name ?? "Account dashboard"}</h1>
        {account ? <p className="note">{connectionLabels[account.connection]} · {account.selected_chats} selected chats</p>
          : <p className="note">Capture activity across your Telegram accounts.</p>}
      </div>
      <Follow to={account ? viewerPath(account.id) : "/configuration/telegram-accounts"} navigate={navigate} className="quiet">
        {account ? "Open viewer" : "Manage accounts"}
      </Follow>
    </header>
    {error && <p role="alert" className="error">{error} <button className="quiet" onClick={retry}>Retry</button></p>}
    {!sample && !error && <p role="status">Loading account dashboard…</p>}
    {sample && (stale || error) && <p role="status" className="dashboard-stale">Showing the last sample from {displayTime(sample.sampled_at)}.</p>}
    {sample && selected !== null && !account && <p role="status">This archive is unavailable.</p>}
    {account && <>
      <section className="dashboard-panel account-summary" aria-label="Account status">
        <Follow to={changeFeedPath(account.id)} navigate={navigate} className="quiet">What changed</Follow>
        <Follow to={configurationPath("telegram-accounts", account.id)} navigate={navigate} className="quiet"
          focusKey="manage-account">Manage account</Follow>
        <CaptureStatus account={account} />
        {account.needs_attention && <span className="error">Needs attention</span>}
        <p className="note">{account.last_capture_at ? `Last capture ${displayTime(account.last_capture_at)}` : "No capture recorded"}
          {account.last_capture_kind && ` · ${captureKinds[account.last_capture_kind]}`}
          {account.last_capture_coverage && ` · ${coverageLabels[account.last_capture_coverage]}`}</p>
        {account.last_capture_check_at && <p className="note">Last successful Telegram check {displayTime(account.last_capture_check_at)}</p>}
      </section>
      <section className="dashboard-panel account-summary" aria-label="Processing summary">
        <h2>Processing</h2>
        {account.media && <div className="account-media-progress">
          <h3>Media downloading</h3>
          <MediaDownloadProgress media={account.media} now={mediaNow} />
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
      <WorkPanel key={account.id} grant={grant} sequence={sequence} lock={lock} mediaReady={mediaReady}
        backendKnown={!stale && !error} account={account.id} />
    </>}
    {sample && selected === null && <>
      <dl className="dashboard-counts" aria-label="Workspace overview">
        <div><dt>Accounts</dt><dd>{accounts.length}</dd></div>
        <div><dt>Capturing</dt><dd>{accounts.filter(active).length}</dd></div>
        <div><dt>Paused</dt><dd>{accounts.filter(item => item.capture === "paused").length}</dd></div>
        <div><dt>Needs attention</dt><dd>{accounts.filter(item => item.needs_attention).length}</dd></div>
      </dl>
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
          : <div className="dashboard-table"><table>
            <thead><tr><th scope="col">Account</th><th scope="col">Authorization</th><th scope="col">Capture</th>
              <th scope="col">Media downloading</th><th scope="col">Last capture</th>
              <th scope="col"><span className="visually-hidden">Viewer</span></th></tr></thead>
            <tbody>{visible.map(item => <tr key={item.id}>
              <th scope="row"><Follow to={dashboardPath(item.id)} navigate={navigate} focusKey={`work-${item.id}`}><AccountIdentity account={item} /></Follow>
                <small>{item.selected_chats} selected {item.selected_chats === 1 ? "chat" : "chats"}</small></th>
              <td>{connectionLabels[item.connection]}</td>
              <td><CaptureStatus account={item} />{item.needs_attention && <small className="error">Needs attention</small>}
                {item.backfill_batches !== null && <small>{item.backfill_batches.toLocaleString()} batches in current job</small>}</td>
              <td><MediaDownloadProgress media={item.media} now={mediaNow} /></td>
              <td>{item.last_capture_at ? <time dateTime={item.last_capture_at}>{displayTime(item.last_capture_at)}</time>
                : <span className="note">No capture recorded</span>}
                {item.last_capture_coverage && <small>{coverageLabels[item.last_capture_coverage]}</small>}</td>
              <td><Follow to={viewerPath(item.id)} className="quiet" navigate={navigate} focusKey={`viewer-${item.id}`}>Open viewer</Follow></td>
            </tr>)}</tbody>
          </table></div>}
      </section>
      <WorkerFootprint grant={grant} stale={stale} lock={lock} navigate={navigate} />
      <section className="dashboard-panel" aria-labelledby="activity-heading">
        <div className="panel-heading"><h2 id="activity-heading">Recent capture</h2></div>
        {recent.length === 0 ? <p className="note panel-empty">No capture recorded.</p>
          : <ul className="capture-activity">{recent.map(item => <li key={item.id}>
            <Follow to={dashboardPath(item.id)} navigate={navigate}>{item.name}</Follow>
            <time dateTime={item.last_capture_at ?? undefined}>{displayTime(item.last_capture_at ?? "")}</time>
          </li>)}</ul>}
      </section>
    </>}
  </div>;
}
