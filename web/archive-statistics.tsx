import { useEffect, useRef, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadStatistics, type Statistics, type StatisticsRefreshMinutes } from "./reader-api";
import { viewerKey } from "./viewer-keys";
import { formattedBytes } from "./format-bytes";
import { coalescedReaderRead } from "./reader-requests";

export function scheduleStatisticsRefresh(minutes: StatisticsRefreshMinutes, refresh: () => void,
  scheduler: Pick<Window, "setInterval" | "clearInterval">, visible: () => boolean) {
  if (minutes === 0) return;
  const timer = scheduler.setInterval(() => { if (visible()) refresh(); }, minutes * 60_000);
  return () => scheduler.clearInterval(timer);
}

export function observeStatistics<T>(load: (force: boolean, signal: AbortSignal) => Promise<T>, publish: (value: T) => void,
  failed: (failure: unknown) => void, busy: (loading: boolean) => void, deadline?: () => AbortSignal) {
  let forceNext = false;
  const read = coalescedReaderRead(signal => {
    const force = forceNext;
    forceNext = false;
    busy(true);
    return load(force, signal);
  }, value => {
    busy(false);
    publish(value);
  }, failure => {
    busy(false);
    failed(failure);
  }, deadline);
  return { refresh(force = false) { forceNext ||= force; read.refresh(); }, close: read.close };
}

export function ArchiveStatistics({ grant, account, chat, lock, navigate, back, revision, refreshMinutes }: {
  grant: BrowserGrant; account: ChatScope["account"]; chat: ChatScope["chat"] | null; lock: () => void;
  navigate: Navigate; back: string; revision: number; refreshMinutes: StatisticsRefreshMinutes;
}) {
  const [sample, setSample] = useState<Statistics | null>(null);
  const [error, setError] = useState(false);
  const [loading, setLoading] = useState(true);
  const refreshStatistics = useRef<((force?: boolean) => void) | null>(null);
  useEffect(() => scheduleStatisticsRefresh(refreshMinutes, () => refreshStatistics.current?.(true), window, () => !document.hidden), [refreshMinutes]);
  useEffect(() => {
    setSample(null);
    setError(false);
    const reader = observeStatistics(
      (force, signal) => loadStatistics(grant, account, chat, force, signal),
      result => { setSample(result); setError(false); },
      failure => {
        if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
        if (failure instanceof HttpError && failure.status === 404) setSample(null);
        setError(true);
      },
      setLoading,
    );
    refreshStatistics.current = reader.refresh;
    return () => { refreshStatistics.current = null; reader.close(); };
  }, [grant, account, chat, lock]);
  useEffect(() => { refreshStatistics.current?.(); }, [grant, account, chat, lock, revision]);

  return <section className="search-panel statistics-panel" aria-label="Archive statistics" onKeyDown={event => {
    if (event.key === "Escape" && viewerKey(event)) { event.preventDefault(); navigate(back); }
  }}>
    <Follow to={back} className="quiet" navigate={navigate}>Back to archive</Follow>
    <h1 tabIndex={-1} data-page-heading>{chat === null ? "Account statistics" : "Chat statistics"}</h1>
    <div className="statistics-controls">
      <button className="quiet" disabled={loading} onClick={() => refreshStatistics.current?.(true)}>Refresh statistics</button>
      {sample?.can_view_storage && <Follow to="/configuration/storage" className="quiet" navigate={navigate}>Storage details</Follow>}
    </div>
    <StatisticsSample sample={sample} loading={loading} error={error} />
  </section>;
}

export function StatisticsSample({ sample, loading, error }: { sample: Statistics | null; loading: boolean; error: boolean }) {
  const { dateTime, zone } = useDisplayTime();
  return <>
    {loading && <p role="status">{sample ? "Refreshing statistics…" : "Calculating statistics…"}</p>}
    {error && <p role="alert" className="error">Current archive statistics are unavailable.{sample && " Showing the last sample."}</p>}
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
  </>;
}
