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
  total: z.optional(z.nullable(z.int().check(z.nonnegative()))),
  last_success_at: z.optional(z.nullable(z.int())),
  failures: z.int(),
  eligible_at: z.int(),
  condition: z.nullable(waits),
});
const page = z.array(job);
type Job = z.infer<typeof job>;
type WorkView = "current" | "all";

export async function loadArchiveWork(grant: BrowserGrant, account: Job["account"] | null, after: number, view: WorkView,
  signal: AbortSignal) {
  const filters = new URLSearchParams({ after: String(after) });
  if (account !== null) filters.set("account", String(account));
  filters.set("includeFinished", String(view === "all"));
  const response = await request(`/api/v1/work?${filters}`, { headers: auth(grant), signal });
  return page.parse(await response.json());
}

export function WorkJobProgress({ job }: { job: Pick<Job, "kind" | "progress" | "total" | "last_success_at" | "status"> }) {
  const { dateTime } = useDisplayTime();
  const completed = job.progress.toLocaleString();
  return <>
    {job.kind === "backfill" && <p>{completed} batches captured{job.status !== "complete" && " · Total unknown"}</p>}
    {job.kind === "media" && <p>{job.total == null ? `${completed} bytes saved · Total unknown`
      : `${completed} of ${job.total.toLocaleString()} bytes saved`}</p>}
    {job.kind === "recover_details" && job.status === "complete" && <p>{completed} messages checked</p>}
    <p className="note">{job.last_success_at == null ? "Last success not recorded" : `Last successful step ${dateTime(job.last_success_at)}`}</p>
  </>;
}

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
  const [view, setView] = useState<WorkView>("current");
  const [after, setAfter] = useState(0);
  const [refresh, setRefresh] = useState(0);
  const [retrying, setRetrying] = useState<number | null>(null);
  const [error, setError] = useState("");
  const [preview, setPreview] = useState<number | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    loadArchiveWork(grant, account, after, view, controller.signal)
      .then(results => {
        if (!controller.signal.aborted) { setJobs(results); setError(""); }
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not load archive work. Try opening this view again.");
      });
    return () => controller.abort();
  }, [grant, sequence, after, refresh, lock, account, view]);

  function openPage(cursor: number, nextView = view) {
    if (after === cursor && view === nextView) return;
    setJobs(null);
    setError("");
    setPreview(null);
    setAfter(cursor);
    setView(nextView);
  }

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
    <div className="work-heading">
      <h2>Capture work</h2>
      <div className="account-filters" role="group" aria-label="Work to show">
        <button type="button" aria-pressed={view === "current"} onClick={() => openPage(0, "current")}>Current work</button>
        <button type="button" aria-pressed={view === "all"} onClick={() => openPage(0, "all")}>All work</button>
      </div>
    </div>
    {!backendKnown && <p className="note" role="status">Current capture status is unknown. Showing the last loaded work.</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {!jobs ? !error && <p role="status">Loading archive work…</p> :
      jobs.length === 0 ? <p>{view === "current" && after === 0 ? "No current work." : "No work on this page."}</p> :
        <ul className="work-list">
          {jobs.map(item => <li key={item.id}>
            <strong>{jobLabels[item.kind]}</strong>
            <p>{item.account_name}</p>
            <p role="status">{statusLabels[item.status]}</p>
            <WorkJobProgress job={item} />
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
    {after > 0 && <button className="quiet" onClick={() => openPage(0)}>First page</button>}
    {jobs?.length === 100 && last &&
      <button className="quiet" onClick={() => openPage(last.id)}>More work</button>}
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
    case "audio/mpeg":
    case "audio/mp4":
      return <audio className="original-preview" src={source} controls preload="metadata" />;
    case "video/mp4":
    case "video/webm":
      return <video className="original-preview" src={source} controls preload="metadata" />;
  }
}
