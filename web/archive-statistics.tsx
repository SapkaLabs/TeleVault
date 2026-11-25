import { useEffect, useRef, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadStatistics, type Statistics, type StatisticsRefreshMinutes } from "./reader-api";
import { viewerKey } from "./viewer-keys";
import { formattedBytes } from "./format-bytes";

export function scheduleStatisticsRefresh(minutes: StatisticsRefreshMinutes, refresh: () => void,
  scheduler: Pick<Window, "setInterval" | "clearInterval">, visible: () => boolean) {
  if (minutes === 0) return;
  const timer = scheduler.setInterval(() => { if (visible()) refresh(); }, minutes * 60_000);
  return () => scheduler.clearInterval(timer);
}

export function ArchiveStatistics({ grant, account, chat, lock, navigate, back, revision, refreshMinutes }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; lock: () => void;
  navigate: Navigate; back: string; revision: number; refreshMinutes: StatisticsRefreshMinutes;
}) {
  const { dateTime, zone } = useDisplayTime();
  const [sample, setSample] = useState<Statistics | null>(null);
  const [error, setError] = useState(false);
  const [loading, setLoading] = useState(true);
  const [refresh, setRefresh] = useState(0);
  const usedRefresh = useRef(0);
  useEffect(() => scheduleStatisticsRefresh(refreshMinutes, () => setRefresh(value => value + 1), window, () => !document.hidden), [refreshMinutes]);
  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(false);
    const manual = refresh !== usedRefresh.current;
    void loadStatistics(grant, account, chat, manual, controller.signal).then(result => {
      if (!controller.signal.aborted) {
        usedRefresh.current = refresh;
        setSample(result);
      }
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(true);
    }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [grant, account, chat, lock, refresh, revision]);

  return <section className="search-panel statistics-panel" aria-label="Archive statistics" onKeyDown={event => {
    if (event.key === "Escape" && viewerKey(event)) { event.preventDefault(); navigate(back); }
  }}>
    <Follow to={back} className="quiet" navigate={navigate}>Back to archive</Follow>
    <h1 tabIndex={-1} data-page-heading>{chat === null ? "Account statistics" : "Chat statistics"}</h1>
    <div className="statistics-controls">
      <button className="quiet" disabled={loading} onClick={() => setRefresh(value => value + 1)}>Refresh statistics</button>
      {sample?.can_view_storage && <Follow to="/configuration/storage" className="quiet" navigate={navigate}>Storage details</Follow>}
    </div>
    {loading && <p role="status">{sample ? "Refreshing statistics…" : "Calculating statistics…"}</p>}
    {error && <p role="alert" className="error">Current archive statistics are unavailable.</p>}
    {sample && <>
      <p className="note">As of {dateTime(Date.parse(sample.sampled_at) / 1000)} · {zone}</p>
      <dl className="dashboard-counts">
        <div><dt>Chats</dt><dd>{sample.counts.chats.toLocaleString()}</dd></div>
        <div><dt>Messages</dt><dd>{sample.counts.messages.toLocaleString()}</dd></div>
        <div><dt>Media references</dt><dd>{sample.counts.media.toLocaleString()}</dd></div>
        <div><dt>Verified originals</dt><dd>{sample.counts.originals.toLocaleString()}</dd></div>
      </dl>
      <p>Verified original bytes {formattedBytes(sample.counts.original_bytes)}</p>
      <p>Oldest captured send time {sample.counts.oldest_sent_at === null ? "Unavailable" : dateTime(sample.counts.oldest_sent_at)}</p>
    </>}
  </section>;
}
