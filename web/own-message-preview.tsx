import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { z } from "zod/mini";
import { auth, HttpError, request, type BrowserGrant, type ChatScope } from "./protocol";
import { activateModal, cancelModal, handleModalKeys } from "./viewer-keys";

type Selection = { kind: "all" } | { kind: "now"; from: string } | { kind: "range"; from: string; to: string };
const timeScope = z.enum(["all", "range", "now"]);
const problem = z.enum(["session_unavailable", "membership_unconfirmed", "unsupported_group", "telegram_refused", "try_again_later", "channel_rights_required"]);
const coverage = z.enum(["accessible_history", "limited_history", "interrupted", "scan_limit"]);
const backup = z.enum(["backed_up", "missing", "incomplete"]);
const target = z.object({ id: z.int(), name: z.string() });
const previewResponse = z.discriminatedUnion("kind", [
  z.object({ kind: z.literal("unavailable"), problem }),
  z.object({ kind: z.literal("results"), account: target, group: target,
    window: z.object({ mode: timeScope, from: z.nullable(z.int()), before: z.int(), requested_to: z.nullable(z.int()) }),
    coverage, problem: z.nullable(problem), cleanup: z.optional(z.nullable(z.uuid())),
    messages: z.array(z.object({ id: z.int(), sent_at: z.int(), text: z.string(), has_attachments: z.boolean(), backup })) }),
]);
type Preview = z.infer<typeof previewResponse>;
const progressFrame = z.object({
  kind: z.literal("progress"), checked: z.int().check(z.nonnegative()), matches: z.int().check(z.nonnegative()),
});
const previewFrame = z.discriminatedUnion("kind", [
  progressFrame, z.object({ kind: z.literal("complete"), preview: previewResponse }),
]);
type DiscoveryProgress = z.infer<typeof progressFrame>;
const cleanupStatus = z.object({
  id: z.uuid(), phase: z.enum(["discovering", "awaiting_confirmation", "removing", "completed", "stopped", "canceled"]),
  total: z.int(), removed: z.int(), already_absent: z.int(), skipped: z.int(), remaining: z.int(), unverified: z.int(),
  issue: z.nullable(z.enum(["interrupted", "access_changed", "telegram_refused", "unverified", "rate_limited"])),
  retry_after: z.nullable(z.string()), cancel_requested: z.boolean(),
});
type Cleanup = z.infer<typeof cleanupStatus>;
const problemText: Record<z.infer<typeof problem>, string> = {
  session_unavailable: "The Telegram account needs a connected session. Check its connection under Configuration.",
  membership_unconfirmed: "TeleVault could not confirm current membership in this group.",
  channel_rights_required: "Telegram did not confirm permission to remove your posts in this channel.",
  unsupported_group: "TeleVault could not resolve this Telegram chat.",
  telegram_refused: "Telegram did not return the requested chat history.",
  try_again_later: "The Telegram history check could not finish. Try again later.",
};
const coverageText: Record<z.infer<typeof coverage>, string> = {
  accessible_history: "Read the requested time scope in the history Telegram made available.",
  limited_history: "Results may be incomplete. Telegram can limit earlier history, and coverage across forum topics is unverified.",
  interrupted: "Results are incomplete. The history read stopped before TeleVault could verify the end.",
  scan_limit: "Results are incomplete. The preview reached its scan limit.",
};
const backupText: Record<z.infer<typeof backup>, string> = {
  backed_up: "Backed up",
  incomplete: "Backup incomplete",
  missing: "No backup",
};

function utcInput(value: string) {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2})?$/.test(value) || value.startsWith("0000")) return null;
  const seconds = value.length === 16 ? `${value}:00` : value;
  const timestamp = new Date(`${seconds}Z`);
  return Number.isFinite(timestamp.getTime()) && timestamp.toISOString().slice(0, 19) === seconds ? `${seconds}Z` : null;
}

export function ownMessageSelection(mode: z.infer<typeof timeScope>, from: string, to: string): Selection | null {
  if (mode === "all") return { kind: "all" };
  const start = utcInput(from);
  if (!start) return null;
  if (mode === "now") return { kind: "now", from: start };
  const end = utcInput(to);
  return end && start < end ? { kind: "range", from: start, to: end } : null;
}

async function loadPreview(grant: BrowserGrant, scope: ChatScope, selection: Selection, signal: AbortSignal,
  report: (progress: DiscoveryProgress) => void, cleanup: boolean): Promise<Preview> {
  const query = cleanup ? "?cleanup=true" : "";
  const result = await request(`/api/v1/reader/accounts/${scope.account}/chats/${scope.chat}/own-message-preview${query}`, {
    method: "POST", headers: { ...auth(grant), "Content-Type": "application/json", Accept: "application/x-ndjson" },
    body: JSON.stringify(selection), signal,
  });
  const preview = result.headers.get("Content-Type")?.startsWith("application/x-ndjson")
    ? await readPreviewStream(result, signal, report)
    : previewResponse.parse(await result.json());
  if (preview.kind === "results" && (preview.account.id !== scope.account || preview.group.id !== scope.chat))
    throw new Error("The preview response belongs to a different chat or account.");
  return preview;
}

async function readPreviewStream(response: Response, signal: AbortSignal,
  report: (progress: DiscoveryProgress) => void): Promise<Preview> {
  const body = response.body;
  if (!body) throw new Error("The preview response has no stream.");
  const reader = body.pipeThrough(new TextDecoderStream()).getReader();
  // A complete frame may contain up to 10,000 messages with escaped excerpts.
  const frameLimit = 20 * 1024 * 1024;
  let buffer = "";
  try {
    while (true) {
      signal.throwIfAborted();
      const chunk = await reader.read();
      signal.throwIfAborted();
      if (chunk.done) throw new Error("The preview stream ended without results.");
      buffer += chunk.value;
      let boundary = buffer.indexOf("\n");
      while (boundary !== -1) {
        if (boundary > frameLimit) throw new Error("The preview frame is too large.");
        const frame = previewFrame.parse(JSON.parse(buffer.slice(0, boundary)));
        if (frame.kind === "complete") return frame.preview;
        report(frame);
        buffer = buffer.slice(boundary + 1);
        boundary = buffer.indexOf("\n");
      }
      if (buffer.length > frameLimit) throw new Error("The preview frame is too large.");
    }
  } finally {
    await reader.cancel().catch(() => undefined);
  }
}

const utcTime = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "medium", timeZone: "UTC" });
const displayUtc = (seconds: number) => `${utcTime.format(seconds * 1000)} UTC`;

function cleanupPath(scope: ChatScope, id?: string) {
  return `/api/v1/reader/accounts/${scope.account}/chats/${scope.chat}/own-message-cleanup${id ? `/${id}` : ""}`;
}

async function readCleanup(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal, id?: string): Promise<Cleanup | null> {
  const response = await request(cleanupPath(scope, id), { headers: auth(grant), signal });
  return response.status === 204 ? null : cleanupStatus.parse(await response.json());
}

export function OwnMessagePreview({ grant, scope, group, account, lock }: {
  grant: BrowserGrant; scope: ChatScope; group: string; account: string; lock: () => void;
}) {
  const [open, setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  return <>
    <button className="quiet" type="button" ref={trigger} aria-haspopup="dialog" onClick={() => setOpen(true)}>Preview own messages for removal</button>
    {open && <PreviewDialog grant={grant} scope={scope} group={group} account={account} lock={lock}
      close={() => setOpen(false)} trigger={trigger.current} />}
  </>;
}

export function PreviewDialog({ grant, scope, group, account, lock, trigger, close, cleanup = false }: {
  grant: BrowserGrant; scope: ChatScope; group: string; account: string; lock: () => void;
  trigger: HTMLButtonElement | null; close: () => void; cleanup?: boolean;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const closer = useRef<HTMLButtonElement>(null);
  const pending = useRef<AbortController | null>(null);
  const prepared = useRef<string | null>(null);
  const [mode, setMode] = useState<z.infer<typeof timeScope>>("all");
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [loading, setLoading] = useState(false);
  const [progress, setProgress] = useState<DiscoveryProgress | null>(null);
  const [error, setError] = useState("");
  const [preview, setPreview] = useState<Preview | null>(null);
  const [run, setRun] = useState<Cleanup | null>(null);
  const [findingRun, setFindingRun] = useState(cleanup);
  const [submitting, setSubmitting] = useState(false);
  const matches = preview?.kind === "results" ? preview : null;
  const ready = matches?.cleanup;
  const removing = run?.phase === "removing";
  const awaiting = run?.phase === "awaiting_confirmation" || Boolean(ready && run === null);
  const selection = ownMessageSelection(mode, from, to);

  useLayoutEffect(() => {
    const restoreFocus = dialog.current && activateModal(dialog.current, closer.current, trigger);
    return () => {
      pending.current?.abort();
      restoreFocus?.();
    };
  }, [trigger]);

  useEffect(() => () => {
    if (prepared.current)
      void request(cleanupPath(scope, prepared.current), { method: "DELETE", headers: auth(grant) }).catch(() => undefined);
  }, [grant, scope.account, scope.chat]);

  useEffect(() => {
    if (!cleanup) return;
    const controller = new AbortController();
    void readCleanup(grant, scope, controller.signal).then(current => {
      if (!controller.signal.aborted) setRun(current);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted && failure instanceof HttpError && failure.status === 401) lock();
    }).finally(() => {
      if (!controller.signal.aborted) setFindingRun(false);
    });
    return () => controller.abort();
  }, [cleanup, grant, scope.account, scope.chat, lock]);

  useEffect(() => {
    if (!removing || !run) return;
    const id = run.id;
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    async function poll() {
      try {
        const current = await readCleanup(grant, scope, controller.signal, id);
        if (controller.signal.aborted || !current) return;
        setRun(current);
        setError("");
        if (current.phase === "removing") timer = setTimeout(() => void poll(), 350);
      } catch (failure: unknown) {
        if (controller.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
        setError("Could not refresh removal progress. Retrying…");
        timer = setTimeout(() => void poll(), 1000);
      }
    }
    void poll();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [removing, run?.id, grant, scope.account, scope.chat, lock]);

  function clearResult() {
    setPreview(null);
    setProgress(null);
    setError("");
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!selection || pending.current) return;
    const controller = new AbortController();
    pending.current = controller;
    clearResult();
    setRun(null);
    setLoading(true);
    try {
      const result = await loadPreview(grant, scope, selection, controller.signal, setProgress, cleanup);
      if (!controller.signal.aborted) {
        prepared.current = result.kind === "results" ? result.cleanup ?? null : null;
        setPreview(result);
      }
    } catch (failure: unknown) {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      const message = failure instanceof HttpError && failure.status === 400
        ? "Enter a start time earlier than the end and the current UTC time."
        : failure instanceof HttpError && failure.status === 409
          ? "This account is busy or waiting for Telegram. Try again later."
          : "TeleVault could not load the preview. Try again.";
      setError(message);
    } finally {
      pending.current = null;
      if (!controller.signal.aborted) setLoading(false);
    }
  }

  async function changeRun(action: "confirm" | "cancel") {
    const id = ready ?? run?.id;
    if (!id || submitting) return;
    prepared.current = null;
    setSubmitting(true);
    setError("");
    try {
      const response = await request(cleanupPath(scope, id) + (action === "confirm" ? "/confirm" : ""),
        action === "confirm" ? { method: "POST", headers: { ...auth(grant), "Content-Type": "application/json" },
          body: JSON.stringify({ acknowledge_missing_backups: true }) } : { method: "DELETE", headers: auth(grant) });
      setRun(cleanupStatus.parse(await response.json()));
      setPreview(null);
    } catch (failure: unknown) {
      if (failure instanceof HttpError && failure.status === 401) { lock(); return; }
      // The request might have reached the worker. Reopen progress rather than sending another confirmation.
      try {
        const current = await readCleanup(grant, scope, new AbortController().signal, id);
        if (current && current.phase !== "awaiting_confirmation") {
          setRun(current);
          setPreview(null);
          return;
        }
      } catch { /* The original request error is displayed below. */ }
      if (ready) prepared.current = ready;
      setError(action === "confirm" ? "Could not confirm removal. Check whether the cleanup is still available."
        : "Could not cancel cleanup. Try again.");
    } finally {
      setSubmitting(false);
    }
  }

  function dismiss() {
    if (awaiting && !submitting) {
      const id = ready ?? run?.id;
      prepared.current = null;
      if (id) void request(cleanupPath(scope, id), { method: "DELETE", headers: auth(grant) }).catch(() => undefined);
    }
    close();
  }

  return <dialog ref={dialog} className="own-message-preview-dialog" aria-labelledby="own-message-preview-title"
    onKeyDown={handleModalKeys} onCancel={event => cancelModal(event, dismiss)}>
    <header>
      <h2 id="own-message-preview-title">{cleanup ? "Delete messages from the chat" : "Preview own-message removal"}</h2>
      <button ref={closer} type="button" className="quiet" onClick={dismiss}>{loading ? "Cancel" : "Close"}</button>
    </header>
    <p><strong>{preview?.kind === "results" ? preview.group.name : group}</strong> · {preview?.kind === "results" ? preview.account.name : account}</p>
    {!awaiting && !removing && <form className="settings-form" onSubmit={event => void submit(event)}>
      <label>Time scope<select value={mode} disabled={loading} onChange={event => {
        const parsed = timeScope.safeParse(event.currentTarget.value);
        if (parsed.success) { setMode(parsed.data); clearResult(); }
      }}>
        <option value="all">All</option>
        <option value="range">From a date and time to a date and time</option>
        <option value="now">From a date and time to Now</option>
      </select></label>
      {mode !== "all" && <div className="own-message-preview-dates">
        <label>From (UTC, inclusive)<input type="datetime-local" step="1" required value={from} disabled={loading}
          onChange={event => { setFrom(event.currentTarget.value); clearResult(); }} /></label>
        {mode === "range" && <label>To (UTC, exclusive)<input type="datetime-local" step="1" required value={to}
          disabled={loading} onChange={event => { setTo(event.currentTarget.value); clearResult(); }} /></label>}
      </div>}
      {mode === "range" && from && to && !selection && <p className="error" role="alert">Enter an end date and time after From.</p>}
      <p className="note">Preview uses the chat’s history up to the last full second before it starts.</p>
      <button className="primary" type="submit" disabled={!selection || loading || findingRun || run?.phase === "discovering"}>
        {cleanup ? "Start" : "Preview messages"}
      </button>
    </form>}
    {loading && <p role="status">{progress === null ? "Checking Telegram history…" :
      `${progress.checked.toLocaleString()} history entries checked · ${progress.matches.toLocaleString()} eligible messages found`}</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {preview?.kind === "unavailable" && <p className="error" role="alert">{problemText[preview.problem]}</p>}
    {awaiting && <section className="own-message-preview-results">
      {matches && ready ? <>
        <h3>Confirm removing {matches.messages.length.toLocaleString()} messages?</h3>
        <p>Remove these messages from Telegram for everyone. TeleVault keeps its existing backups.</p>
        {matches.messages.some(message => message.backup !== "backed_up") && <p className="error">
          <BackupCounts messages={matches.messages} />. Confirm to remove them anyway.
        </p>}
        {matches.coverage !== "accessible_history" && <p className="note">{coverageText[matches.coverage]}</p>}
        <button className="primary" type="button" disabled={submitting} onClick={() => void changeRun("confirm")}>Yes, remove</button>{" "}
      </> : <p>Start again to confirm a cleanup whose preview was closed.</p>}
      <button className="quiet" type="button" disabled={submitting} onClick={() => void changeRun("cancel")}>Cancel cleanup</button>
    </section>}
    {matches && (ready ? <details className="own-message-preview-results">
      <summary>Messages and backups</summary><PreviewResults preview={matches} checked={progress?.checked} />
    </details> : <PreviewResults preview={matches} checked={progress?.checked} />)}
    {run && !awaiting && run.phase !== "discovering" && <section className="own-message-preview-results" aria-label="Removal progress">
      <h3 aria-live="polite">Removed {run.removed.toLocaleString()} of {run.total.toLocaleString()}</h3>
      {run.total > 0 && <progress aria-label="Messages removed" max={run.total} value={run.removed} />}
      {run.already_absent > 0 && <p>{run.already_absent.toLocaleString()} already absent</p>}
      {run.skipped > 0 && <p>{run.skipped.toLocaleString()} no longer eligible</p>}
      {run.remaining > 0 && <p>{run.remaining.toLocaleString()} remaining</p>}
      {run.unverified > 0 && <p>{run.unverified.toLocaleString()} could not be verified</p>}
      {run.phase === "completed" && <p>Removal completed.</p>}
      {run.phase === "canceled" && <p>Cleanup canceled.</p>}
      {run.phase === "stopped" && <p className="error">
        {run.issue === "rate_limited" && run.retry_after ? `Telegram rate-limited cleanup. Try again after ${displayUtc(Date.parse(run.retry_after) / 1000)}.`
          : run.issue === "access_changed" ? "Cleanup stopped because Telegram membership or account access changed."
          : run.issue === "telegram_refused" ? "Telegram refused to remove some messages."
          : "Cleanup stopped before all removals could be confirmed."}
      </p>}
      {removing && <button className="quiet" type="button" disabled={submitting || run.cancel_requested}
        onClick={() => void changeRun("cancel")}>{run.cancel_requested ? "Stopping…" : "Stop cleanup"}</button>}
    </section>}
  </dialog>;
}

function BackupCounts({ messages }: { messages: Extract<Preview, { kind: "results" }>["messages"] }) {
  const missing = messages.filter(message => message.backup === "missing").length;
  const incomplete = messages.filter(message => message.backup === "incomplete").length;
  return <>{missing.toLocaleString()} without a backup · {incomplete.toLocaleString()} with an incomplete backup</>;
}

function PreviewResults({ preview, checked }: { preview: Extract<Preview, { kind: "results" }>; checked?: number }) {
  const { messages, window } = preview;
  const [visible, setVisible] = useState(50);
  return <section className="own-message-preview-results" aria-label="Preview results">
    <h3 aria-live="polite">{messages.length.toLocaleString()} {messages.length === 1 ? "match" : "matches"}</h3>
    {checked !== undefined && <p className="note">{checked.toLocaleString()} history entries checked</p>}
    <p>{window.from === null ? "All messages before" : `From ${displayUtc(window.from)} to before`} {displayUtc(window.before)}</p>
    {window.requested_to !== null && window.before < window.requested_to && <p className="note">Requested end {displayUtc(window.requested_to)}</p>}
    <p className={preview.coverage === "accessible_history" ? "note" : "error"}>{coverageText[preview.coverage]}</p>
    {preview.problem && <p className="error" role="alert">{problemText[preview.problem]}</p>}
    {messages.length > 0 && <>
      <p><BackupCounts messages={messages} /></p>
      <ul>
        {messages.slice(0, visible).map(message => <li key={message.id}>
          <div><span>{displayUtc(message.sent_at)} · #{message.id}</span>
            <strong className={message.backup === "backed_up" ? undefined : "error"}>{backupText[message.backup]}</strong></div>
          {message.text && <p dir="auto">{message.text}</p>}
          {message.has_attachments && <span>Includes media</span>}
        </li>)}
      </ul>
      {visible < messages.length && <button className="quiet" type="button" onClick={() => setVisible(count => count + 50)}>Show more matches</button>}
    </>}
  </section>;
}
