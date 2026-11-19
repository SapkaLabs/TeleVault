import { useEffect, useState } from "react";
import { z } from "zod/mini";

import { HttpError, auth, request, type BrowserGrant } from "./protocol";

const kinds = z.enum(["projection", "reconciliation", "media", "backfill"]);
const states = z.enum([
  "ready", "running", "retry_scheduled", "waiting", "paused", "needs_attention",
  "source_unavailable", "complete", "cancelled",
]);
const waits = z.enum([
  "offline", "telegram", "storage_pressure", "storage_missing", "authorization", "historical_bytes", "integrity_repair",
]);
const job = z.object({
  id: z.int(),
  account_name: z.string(),
  kind: kinds,
  status: states,
  progress: z.int(),
  failures: z.int(),
  condition: z.nullable(waits),
});
const page = z.array(job);
type Job = z.infer<typeof job>;

const jobLabels: Record<Job["kind"], string> = {
  projection: "Update archive view",
  reconciliation: "Check capture coverage",
  media: "Save original media",
  backfill: "Capture earlier messages",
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
};

export function WorkPanel({
  grant, sequence, lock,
}: {
  grant: BrowserGrant;
  sequence: number | undefined;
  lock: () => void;
}) {
  const [jobs, setJobs] = useState<Job[] | null>(null);
  const [after, setAfter] = useState(0);
  const [refresh, setRefresh] = useState(0);
  const [retrying, setRetrying] = useState<number | null>(null);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    request(`/api/v1/work?after=${after}`, { headers: auth(grant), signal: controller.signal })
      .then(async response => {
        const results = page.parse(await response.json());
        if (!controller.signal.aborted) setJobs(results);
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not load archive work. Try opening this view again.");
      });
    return () => controller.abort();
  }, [grant, sequence, after, refresh, lock]);

  async function retry(item: Job) {
    setError("");
    setRetrying(item.id);
    try {
      await request(`/api/v1/work/${item.id}/retry`, { method: "POST", headers: auth(grant) });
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
  return <section className="work-panel" aria-label="Archive work">
    <h1>Archive work</h1>
    {error && <p className="error" role="alert">{error}</p>}
    {!jobs ? <p role="status">Loading archive work…</p> :
      jobs.length === 0 ? <p>No work on this page.</p> :
        <ul className="work-list">
          {jobs.map(item => <li key={item.id}>
            <strong>{jobLabels[item.kind]}</strong>
            <p>{item.account_name}</p>
            <p role="status">{statusLabels[item.status]}</p>
            {item.condition && <p>{conditionLabels[item.condition]}</p>}
            {(item.status === "needs_attention" || item.status === "source_unavailable") &&
              item.condition !== "integrity_repair" &&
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
