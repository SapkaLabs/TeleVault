import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadTranscript, type Anchor, type Media, type TranscriptPage, type TranscriptRevision, type TranscriptSummary } from "./reader-api";

export type TranscriptAccess = {
  grant: BrowserGrant;
  anchor: Anchor;
  lock: () => void;
  expandAll?: boolean;
  openRecording?: (recording: number) => void;
};

const stateLabels: Record<TranscriptSummary["state"], string> = {
  processing: "Processing", available: "Available", unavailable: "Unavailable",
};

export function TranscriptVersions({ revisions }: { revisions: TranscriptRevision[] }) {
  const { dateTime } = useDisplayTime();
  return <ol className="transcript-versions" aria-label="Transcript observations">{revisions.map((version, index) => {
    const { source, state, observed_at, language, id } = version.summary;
    return <li key={id}>
      <p className="note">{index === 0 ? "Latest observation" : "Earlier observation"} · {stateLabels[state]} · {source}
        {" · "}<time dateTime={new Date(observed_at * 1000).toISOString()}>{dateTime(observed_at)}</time>
        {language && ` · ${language}`}</p>
      {version.text && <p className="transcript-text">{version.text}</p>}
    </li>;
  })}</ol>;
}

export function TranscriptPanel({ access, account, recording, summary, renderRecording }: {
  access: TranscriptAccess; account: ChatScope["account"]; recording: number; summary?: number;
  renderRecording?: (item: Media) => ReactNode;
}) {
  const { grant, anchor, lock } = access;
  const [page, setPage] = useState<TranscriptPage | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(true);
  const [after, setAfter] = useState<number | null>(null);
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setBusy(true);
    setError("");
    void loadTranscript(grant, account, anchor, recording, after, controller.signal).then(result => {
      if (controller.signal.aborted || result.recording.id !== recording) return;
      setPage(prior => {
        if (after === null || !prior) return result;
        const known = new Set(prior.revisions.map(item => item.summary.id));
        return { ...result, revisions: [...prior.revisions, ...result.revisions.filter(item => !known.has(item.summary.id))] };
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(failure instanceof HttpError && failure.status === 404
        ? "This recording is unavailable in the current archive." : "Could not load the transcript.");
    }).finally(() => { if (!controller.signal.aborted) setBusy(false); });
    return () => controller.abort();
  }, [grant, account, anchor.chat, anchor.message, lock, recording, summary, after, retry]);

  return <div className="transcript-panel" aria-busy={busy}>
    {busy && <p className="note" role="status">Loading transcript…</p>}
    {error && <p className="error" role="alert">{error}{" "}
      <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {page && <>
      {renderRecording?.(page.recording)}
      {page.revisions.length === 0 ? <p className="note">No retained transcript observations.</p>
        : <TranscriptVersions revisions={page.revisions} />}
      {page.next !== null && <button className="quiet" disabled={busy} onClick={() => setAfter(page.next)}>Earlier transcript observations</button>}
    </>}
  </div>;
}

export function TranscriptDisclosure({ access, account, recording, summary }: {
  access: TranscriptAccess; account: ChatScope["account"]; recording: number; summary: TranscriptSummary;
}) {
  const id = useId();
  const automatic = access.expandAll ?? false;
  const [choice, setChoice] = useState<{ automatic: boolean; open: boolean } | null>(null);
  const [visible, setVisible] = useState(false);
  const slot = useRef<HTMLDivElement>(null);
  const explicit = choice?.automatic === automatic ? choice.open : undefined;
  const open = explicit ?? automatic;
  useEffect(() => { setChoice(null); }, [automatic]);
  useEffect(() => {
    setVisible(false);
    const element = slot.current;
    if (!element || !open || explicit !== undefined) return;
    if (typeof IntersectionObserver !== "function") {
      setVisible(true);
      return;
    }
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) {
        setVisible(true);
        observer.disconnect();
      }
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, [open, explicit]);

  return <div className="transcript-disclosure">
    <button className="quiet" type="button" aria-expanded={open} aria-controls={open ? id : undefined}
      onClick={() => setChoice({ automatic, open: !open })}>
      {open ? "Hide transcript" : "Show transcript"} · {stateLabels[summary.state]}
    </button>
    {access.openRecording && <button className="quiet" type="button" onClick={() => access.openRecording?.(recording)}>Open recording</button>}
    {open && <div id={id} ref={slot} className="transcript-slot">
      {(explicit || visible) && <TranscriptPanel key={summary.id} access={access} account={account} recording={recording} summary={summary.id} />}
    </div>}
  </div>;
}
