import { useEffect, useRef, useState } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadDetailRecovery, queueDetailRecovery, type RecoveryReport } from "./reader-api";

const outcomes: Record<RecoveryReport["items"][number]["outcome"], string> = {
  recovered: "Details recovered",
  no_additional_details: "No additional details in Telegram",
  unavailable: "Source unavailable",
  source_changed: "Source revision changed",
  edit_unverified: "Edit classification could not be confirmed",
};

const active = (report: RecoveryReport | null) => report !== null &&
  (["ready", "running", "waiting", "retry_scheduled", "paused"] as const).some(status => status === report.status);

export function DetailRecovery({ grant, scope, lock }: { grant: BrowserGrant; scope: ChatScope; lock: () => void }) {
  const [report, setReport] = useState<RecoveryReport | null>(null);
  const [canRun, setCanRun] = useState(false);
  const [running, setRunning] = useState(false);
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const command = useRef<AbortController | null>(null);

  useEffect(() => () => command.current?.abort(), []);
  useEffect(() => {
    const request = new AbortController();
    let retry: ReturnType<typeof setTimeout> | undefined;
    function update() {
      void loadDetailRecovery(grant, scope, request.signal).then(status => {
        if (request.signal.aborted) return;
        setCanRun(status.can_run);
        setReport(status.report);
        setError("");
        if (active(status.report)) retry = setTimeout(update, 5000);
      }).catch((failure: unknown) => {
        if (request.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not read the report.");
      });
    }
    update();
    return () => { request.abort(); clearTimeout(retry); };
  }, [grant, scope.account, scope.chat, lock, refresh]);

  async function queue(before: number | null) {
    const request = new AbortController();
    command.current = request;
    setRunning(true);
    setError("");
    try {
      const result = await queueDetailRecovery(grant, scope, before, request.signal);
      if (!request.signal.aborted) {
        setReport(result);
        setRefresh(value => value + 1);
      }
    } catch (failure: unknown) {
      if (request.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not queue detail recovery.");
    } finally {
      if (!request.signal.aborted) setRunning(false);
    }
  }

  if (!canRun && report === null && !error) return null;
  return <section aria-label="Recover older message details" className="peer-information">
    {canRun && <button className="quiet" type="button" disabled={running || active(report)}
      onClick={() => void queue(report?.next_before ?? null)}>
      {report?.next_before ? "Check the next older batch" : "Recover older message details"}
    </button>}
    {report && <RecoveryResult report={report} />}
    {error && <p className="error" role="alert">{error} <button type="button" className="quiet"
      onClick={() => setRefresh(value => value + 1)}>Refresh report</button></p>}
  </section>;
}

export function RecoveryResult({ report }: { report: RecoveryReport }) {
  const checked = report.items.length;
  const count = report.items.filter(item => item.outcome === "recovered").length;
  const note = active(report) ? `Waiting to finish checking ${report.requested} messages.`
    : report.status !== "complete" ? "The recovery job needs attention in Archive work."
    : checked === 0 ? "No older messages in this batch needed checking."
    : `${checked} checked · ${count} with recovered details`;
  return <>
    <p role="status" className="note">{note}</p>
    {checked > 0 && <details><summary>Results by message</summary>
      <ul>{report.items.map(item => <li key={item.message}>Message {item.message} · {outcomes[item.outcome]}</li>)}</ul>
    </details>}
  </>;
}
