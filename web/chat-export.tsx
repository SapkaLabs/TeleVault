import { useEffect, useLayoutEffect, useMemo, useRef, useState, type FormEvent } from "react";
import { z } from "zod/mini";
import { useDisplayTime } from "./display-time";
import { auth, HttpError, request, type BrowserGrant, type ChatScope } from "./protocol";
import { readerRequests } from "./reader-requests";
import { activateModal, cancelModal, handleModalKeys } from "./viewer-keys";

const formatType = z.enum(["json", "html_zip"]);
type ExportFormat = z.infer<typeof formatType>;
const mediaOptions = [
  { value: "images", label: "Images and animations" }, { value: "video", label: "Video" },
  { value: "audio", label: "Audio" }, { value: "files", label: "Other files" },
] as const;
type MediaCategory = typeof mediaOptions[number]["value"];
type ZipOptions = { media: MediaCategory[]; max_file_bytes: number | null; embed_playback: boolean };
const exportOptions = z.object({ first_sent_at: z.nullable(z.int()), message_limit: z.int(), formats: z.array(formatType),
  zip_byte_limit: z.optional(z.nullable(z.int().check(z.positive()))) });
const exportReceipt = z.object({ id: z.uuid(), file_name: z.string(), length: z.int() });
type ExportReceipt = z.infer<typeof exportReceipt>;
type Dates = { from: string; through: string };

export function exportLimitNote(format: ExportFormat, { message_limit, zip_byte_limit }:
  Pick<z.infer<typeof exportOptions>, "message_limit" | "zip_byte_limit">) {
  const messages = message_limit.toLocaleString("en");
  if (format !== "html_zip" || zip_byte_limit == null) return `Up to ${messages} messages per export.`;
  const gibibyte = 1024 ** 3;
  const size = zip_byte_limit % gibibyte === 0 ? `${(zip_byte_limit / gibibyte).toLocaleString("en")} GiB`
    : `${zip_byte_limit.toLocaleString("en")} bytes`;
  return `Up to ${messages} messages and ${size} per ZIP.`;
}

export function chatExportDefaults(first: number | null, now: number, day: (seconds: number) => string): Dates {
  return { from: first === null ? "" : day(first), through: day(now / 1000) };
}

export function validChatExportDates({ from, through }: Dates) {
  return (!from || validDate(from)) && (!through || validDate(through)) && (!from || !through || from <= through);
}

function validDate(value: string) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value < "0002-01-01" || value > "9998-12-31") return false;
  const date = new Date(value + "T00:00:00Z");
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === value;
}

export function chatExportPath(scope: ChatScope, id?: string) {
  const root = `/api/v1/reader/accounts/${scope.account}/chats/${scope.chat}/exports`;
  return id === undefined ? root : root + "/" + encodeURIComponent(id);
}

async function loadOptions(grant: BrowserGrant, scope: ChatScope, signal: AbortSignal) {
  const response = await request(chatExportPath(scope), { headers: auth(grant), signal });
  return exportOptions.parse(await response.json());
}

async function stageExport(grant: BrowserGrant, scope: ChatScope, format: ExportFormat, dates: Dates, zone: string,
  signal: AbortSignal, zip?: ZipOptions) {
  const response = await request(chatExportPath(scope), {
    method: "POST", headers: { ...auth(grant), "Content-Type": "application/json" }, signal,
    body: JSON.stringify({ format, from: dates.from || null, through: dates.through || null, zone, ...zip }),
  });
  return exportReceipt.parse(await response.json());
}

export function createChatExportWorkflow(grant: BrowserGrant, scope: ChatScope) {
  const requests = readerRequests();
  let held: ExportReceipt | null = null;

  function release(receipt: ExportReceipt) {
    void request(chatExportPath(scope, receipt.id), { method: "DELETE", headers: auth(grant) }).catch(() => {});
  }

  function discard() {
    const receipt = held;
    held = null;
    if (receipt) release(receipt);
  }

  return {
    begin: requests.tryBegin,
    finish: requests.finish,
    async generate(format: ExportFormat, dates: Dates, zone: string, signal: AbortSignal, zip?: ZipOptions) {
      const receipt = await stageExport(grant, scope, format, dates, zone, signal, zip);
      if (signal.aborted) release(receipt);
      signal.throwIfAborted();
      held = receipt;
      return receipt;
    },
    async checkDownload(receipt: ExportReceipt, signal: AbortSignal) {
      const path = chatExportPath(scope, receipt.id);
      await request(path, { method: "HEAD", headers: auth(grant), signal });
      signal.throwIfAborted();
      return path;
    },
    handoff() { held = null; },
    discard,
    close() { requests.close(); discard(); },
  };
}

export async function generationError(failure: unknown, format: ExportFormat) {
  if (failure instanceof HttpError && failure.status === 413) {
    const problem = await failure.response?.json().catch(() => null);
    const detail = z.object({ detail: z.string() }).safeParse(problem);
    if (detail.success) return detail.data.detail;
    return format === "html_zip" ? "The export exceeds a supported limit. Narrow the date range or media selection."
      : "The export exceeds the message limit. Narrow the date range.";
  }
  return exportError(failure, "stage");
}

function exportError(failure: unknown, operation: "options" | "stage" | "download") {
  if (failure instanceof HttpError) {
    if (failure.status === 401) return "Sign in again to export this chat.";
    if (failure.status === 404 || failure.status === 403) return operation === "download"
      ? "This export has expired or is unavailable. Generate a new export."
      : "Export is unavailable for this chat.";
    if (failure.status === 429) return "Other archive work is using the export slots. Try again shortly.";
    if (failure.status === 400) return "Check the date range, display time zone, and format.";
  }
  return operation === "download" ? "Could not start the download. Generate a new export."
    : "Could not contact the archive worker. Try again.";
}

export function ChatExportDialog({ grant, scope, mediaReady, close, signIn, trigger, now = Date.now }: {
  grant: BrowserGrant; scope: ChatScope; mediaReady: boolean; close: () => void; signIn: () => void;
  trigger: HTMLButtonElement; now?: () => number;
}) {
  const { zone, day } = useDisplayTime();
  const dialog = useRef<HTMLDialogElement>(null);
  const closer = useRef<HTMLButtonElement>(null);
  const { account, chat } = scope;
  const workflow = useMemo(() => createChatExportWorkflow(grant, { account, chat }), [grant, account, chat]);
  const [options, setOptions] = useState<Awaited<ReturnType<typeof loadOptions>> | null>(null);
  const [dates, setDates] = useState<Dates>(() => chatExportDefaults(null, now(), day));
  const [format, setFormat] = useState<ExportFormat>("json");
  const [media, setMedia] = useState<MediaCategory[]>(() => mediaOptions.map(option => option.value));
  const [maxMiB, setMaxMiB] = useState("");
  const [embed, setEmbed] = useState(true);
  const [receipt, setReceipt] = useState<ExportReceipt | null>(null);
  const [pending, setPending] = useState(false);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);
  const valid = validChatExportDates(dates);
  const fileCap = maxMiB === "" ? null : Number(maxMiB) * 1024 * 1024;
  const validFileCap = format === "json" || fileCap === null ||
    (/^[1-9][0-9]*$/.test(maxMiB) && Number.isSafeInteger(fileCap));

  useLayoutEffect(() => {
    const element = dialog.current;
    if (element) return activateModal(element, closer.current, trigger);
  }, [trigger]);

  useEffect(() => {
    const controller = new AbortController();
    setError("");
    void loadOptions(grant, scope, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setOptions(result);
      setDates(chatExportDefaults(result.first_sent_at, now(), day));
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted) setError(exportError(failure, "options"));
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, day, now, retry]);

  useLayoutEffect(() => workflow.close, [workflow]);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!valid || !validFileCap || receipt || pending || !options?.formats.includes(format)) return;
    const signal = workflow.begin();
    if (!signal) return;
    setPending(true);
    setStatus("Generating export…");
    setError("");
    try {
      const result = await workflow.generate(format, dates, zone, signal,
        format === "html_zip" ? { media, max_file_bytes: fileCap, embed_playback: embed } : undefined);
      if (!signal.aborted) {
        setReceipt(result);
        setStatus("Export ready to download.");
      }
    } catch (failure) {
      const message = await generationError(failure, format);
      if (!signal.aborted) {
        setStatus("");
        setError(message);
      }
    } finally { if (workflow.finish(signal)) setPending(false); }
  }

  async function download() {
    if (!receipt || !mediaReady || pending) return;
    const signal = workflow.begin();
    if (!signal) return;
    setPending(true);
    setError("");
    try {
      const path = await workflow.checkDownload(receipt, signal);
      if (signal.aborted) return;
      const link = document.createElement("a");
      link.href = path;
      link.download = receipt.file_name;
      document.body.append(link);
      try { link.click(); }
      finally { link.remove(); }
      workflow.handoff();
      setReceipt(null);
      setStatus("Download requested.");
    } catch (failure) {
      if (!signal.aborted) {
        setStatus("");
        setError(exportError(failure, "download"));
      }
    } finally { if (workflow.finish(signal)) setPending(false); }
  }

  function clearReceipt() {
    workflow.discard();
    setReceipt(null);
    setStatus("");
    setError("");
  }

  function dismiss() {
    workflow.close();
    close();
  }

  return <dialog ref={dialog} className="chat-export-dialog" aria-labelledby="chat-export-title" onKeyDown={handleModalKeys}
    onCancel={event => cancelModal(event, dismiss)}>
    <header><h2 id="chat-export-title">Export chat</h2><button ref={closer} type="button" className="quiet" onClick={dismiss}>{pending ? "Cancel" : "Close"}</button></header>
    {!options && !error && <p role="status">Loading export options…</p>}
    {error && <p className="error" role="alert">{error}</p>}
    {error && !options && <button type="button" className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button>}
    {error.startsWith("Sign in") && <button type="button" className="quiet" onClick={signIn}>Sign in again</button>}
    {options && <form className="settings-form" onSubmit={event => void submit(event)}>
      <label>Format<select value={format} disabled={pending || !!receipt} onChange={event => {
        const parsed = formatType.safeParse(event.currentTarget.value);
        if (parsed.success) setFormat(parsed.data);
      }}>
        <option value="json" disabled={!options.formats.includes("json")}>JSON</option>
        <option value="html_zip" disabled={!options.formats.includes("html_zip")}>Offline HTML ZIP</option>
      </select></label>
      <p className="note">{exportLimitNote(format, options)}</p>
      <p className="note">Inclusive dates in {zone}. Clear a date to leave that end open.</p>
      <div className="chat-export-dates">
        <label>From<input type="date" value={dates.from} disabled={pending || !!receipt} onChange={event => {
          const from = event.currentTarget.value;
          setDates(prior => ({ ...prior, from }));
        }} /></label>
        <label>Through<input type="date" value={dates.through} disabled={pending || !!receipt} onChange={event => {
          const through = event.currentTarget.value;
          setDates(prior => ({ ...prior, through }));
        }} /></label>
      </div>
      {!valid && <p className="error" role="alert">Enter a valid start date on or before the end date.</p>}
      {format === "html_zip" && <fieldset className="chat-export-media" disabled={pending || !!receipt}>
        <legend>Offline media</legend>
        {mediaOptions.map(option => <label key={option.value} className="chat-export-toggle">
          <input type="checkbox" checked={media.includes(option.value)} onChange={event => {
            const checked = event.currentTarget.checked;
            setMedia(prior => checked ? [...prior, option.value] : prior.filter(value => value !== option.value));
          }} />{option.label}
        </label>)}
        <label>Maximum size per file (MiB)<input type="number" min="1" step="1" value={maxMiB}
          onChange={event => setMaxMiB(event.currentTarget.value)} placeholder="No per-file limit" /></label>
        <label className="chat-export-toggle"><input type="checkbox" checked={embed}
          onChange={event => setEmbed(event.currentTarget.checked)} />Embed preview and playback</label>
        {!validFileCap && <p className="error" role="alert">Enter a positive whole number or clear the file limit.</p>}
      </fieldset>}
      {!receipt && <button className="primary" disabled={!valid || !validFileCap || pending}>Generate export</button>}
    </form>}
    {status && <p role="status">{status}</p>}
    {receipt && <div className="chat-export-download">
      <button type="button" className="primary" disabled={pending || !mediaReady} onClick={() => void download()}>Download {receipt.file_name}</button>
      <button type="button" className="quiet" disabled={pending} onClick={clearReceipt}>Change options</button>
      {!mediaReady && <p className="note">The tab download worker is unavailable. Reload and sign in before downloading.</p>}
    </div>}
  </dialog>;
}
