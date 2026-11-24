import { useEffect, useState } from "react";
import { z } from "zod/mini";

import { HttpError, accountId, auth, request, type BrowserGrant } from "./protocol";
import { mediaUrl } from "./media";
import { useDisplayTime } from "./display-time";

const kinds = z.enum(["projection", "reconciliation", "media", "backfill", "recover_details"]);
const states = z.enum([
  "ready", "running", "retry_scheduled", "waiting", "paused", "needs_attention",
  "source_unavailable", "complete", "cancelled",
]);
const waits = z.enum([
  "offline", "telegram", "storage_pressure", "storage_missing", "authorization", "historical_bytes", "integrity_repair", "original_missing",
]);
const job = z.object({
  id: z.int(),
  account: accountId,
  original: z.nullable(z.object({
    id: z.int(),
    mime: z.nullable(z.enum(["image/jpeg", "image/png", "image/gif", "image/webp", "audio/wav", "audio/ogg", "audio/mpeg",
      "audio/mp4", "video/mp4", "video/webm"])),
  })),
  account_name: z.string(),
  kind: kinds,
  status: states,
  progress: z.int(),
  failures: z.int(),
  eligible_at: z.int(),
  condition: z.nullable(waits),
});
const page = z.array(job);
type Job = z.infer<typeof job>;

const jobLabels: Record<Job["kind"], string> = {
  projection: "Update archive view",
  reconciliation: "Check capture coverage",
  media: "Save original media",
  backfill: "Capture earlier messages",
  recover_details: "Recover older message details",
};

const statusLabels: Record<Job["status"], string> = {
  ready: "Ready",
  running: "Running",
  retry_scheduled: "Retry scheduled",
  waiting: "Waiting for condition",
  paused: "Paused",
  needs_attention: "Needs attention",
  source_unavailable: "Source unavailable",
  complete: "Complete",
  cancelled: "Cancelled",
};

const conditionLabels: Record<NonNullable<Job["condition"]>, string> = {
  offline: "Waiting for connectivity",
  telegram: "Waiting for Telegram",
  storage_pressure: "Waiting for free disk space",
  storage_missing: "Archive drive unavailable",
  authorization: "Telegram authorization required",
  historical_bytes: "Historical bytes are unavailable",
  integrity_repair: "Verified storage requires repair",
  original_missing: "Original missing from the archive volume",
};

export function WorkPanel({
  grant, sequence, lock, mediaReady, account, backendKnown,
}: {
  grant: BrowserGrant;
  sequence: number | undefined;
  lock: () => void;
  mediaReady: boolean;
  backendKnown: boolean;
  account: Job["account"] | null;
}) {
  const { dateTime } = useDisplayTime();
  const [jobs, setJobs] = useState<Job[] | null>(null);
  const [after, setAfter] = useState(0);
  const [refresh, setRefresh] = useState(0);
  const [retrying, setRetrying] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [preview, setPreview] = useState<number | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    request(`/api/v1/work?after=${after}${account === null ? "" : `&account=${account}`}`, { headers: auth(grant), signal: controller.signal })
      .then(async response => {
        const results = page.parse(await response.json());
        if (!controller.signal.aborted) { setJobs(results); setError(""); }
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not load archive work. Try opening this view again.");
      });
    return () => controller.abort();
  }, [grant, sequence, after, refresh, lock, account]);

  async function retry(item: Job, recheck = false) {
    setError("");
    setRetrying(item.id);
    try {
      const action = recheck ? "recheck-storage" : "retry";
      await request(`/api/v1/work/${item.id}/${action}`, { method: "POST", headers: auth(grant) });
      setRefresh(value => value + 1);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409) {
        setError("This job needs its account or storage condition resolved before it can retry.");
      } else setError("Could not retry this job. Check the work status and try again.");
    } finally {
      setRetrying(null);
    }
  }

  const last = jobs?.at(-1);
  return <section className="work-panel" aria-label="Capture status">
    <h1>Capture status</h1>
    {!backendKnown && <p className="note" role="status">Current capture status is unknown. Showing the last loaded work.</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {!jobs ? <p role="status">Loading archive work…</p> :
      jobs.length === 0 ? <p>No work on this page.</p> :
        <ul className="work-list">
          {jobs.map(item => <li key={item.id}>
            <strong>{jobLabels[item.kind]}</strong>
            <p>{item.account_name}</p>
            <p role="status">{statusLabels[item.status]}</p>
            {item.kind === "backfill" && <p>{item.progress.toLocaleString()} batches captured · Total unknown</p>}
            {item.kind === "media" && <p>{item.progress.toLocaleString()} bytes saved · Total unknown</p>}
            {item.failures > 0 && <p>{item.failures} {item.failures === 1 ? "failed attempt" : "failed attempts"} in this retry episode</p>}
            {item.status === "retry_scheduled" && item.eligible_at > 0 && <p>Eligible to retry {dateTime(item.eligible_at)}</p>}
            {item.condition && <p>{conditionLabels[item.condition]}</p>}
            {item.original && mediaReady && <>
              <a href={mediaUrl(item.account, item.original.id)}>Save original</a>
              {item.original.mime && <button className="quiet" onClick={() =>
                setPreview(current => current === item.id ? null : item.id)}>
                {preview === item.id ? "Hide preview" : "Preview original"}
              </button>}
              {preview === item.id && item.original.mime && <OriginalPreview
                source={mediaUrl(item.account, item.original.id, true)} mime={item.original.mime} />}
            </>}
            {item.kind === "media" && item.status === "waiting" &&
              (item.condition === "storage_pressure" || item.condition === "storage_missing") &&
              <button className="quiet" disabled={retrying !== null} onClick={() => void retry(item, true)}>
                {retrying === item.id ? "Checking storage…" : "Recheck storage"}
              </button>}
            {(item.status === "needs_attention" || item.status === "source_unavailable") &&
              item.condition !== "integrity_repair" && item.condition !== "original_missing" &&
              <button className="quiet" disabled={retrying !== null} onClick={() => void retry(item)}>
                {retrying === item.id ? "Retrying…" : "Retry"}
              </button>}
          </li>)}
        </ul>
    }
    {after > 0 && <button className="quiet" onClick={() => setAfter(0)}>First page</button>}
    {jobs?.length === 100 && last &&
      <button className="quiet" onClick={() => setAfter(last.id)}>More work</button>}
  </section>;
}


function OriginalPreview({ source, mime }: {
  source: string;
  mime: NonNullable<NonNullable<Job["original"]>["mime"]>;
}) {
  switch (mime) {
    case "image/jpeg":
    case "image/png":
    case "image/gif":
    case "image/webp":
      return <img className="original-preview" src={source} alt="Retained original" />;
    case "audio/wav":
    case "audio/ogg":
      return <audio className="original-preview" src={source} controls preload="metadata" />;
    case "video/mp4":
      return <video className="original-preview" src={source} controls preload="metadata" />;
  }
}
