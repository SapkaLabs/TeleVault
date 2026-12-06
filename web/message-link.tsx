import { useEffect, useRef, useState } from "react";
import { archivedMessageLink, messageInTopic, observationPath, viewerMessagePath, type MessageLinkSelection } from "./reader-route";
import { HttpError, type BrowserGrant, type ChatScope, type MessageLinkHandle } from "./protocol";
import { issueArchivedMessageLink, loadHistory, resolveArchivedMessageLink } from "./reader-api";
import { mediaUrl } from "./media";

export async function copyArchiveLink(link: string, clipboard: Pick<Clipboard, "writeText"> | undefined) {
  if (clipboard) {
    try { await clipboard.writeText(link); return { kind: "copied" } as const; }
    catch { /* Select the URL in the reader. */ }
  }
  return { kind: "select", link } as const;
}

export function CopyMessageLink({ grant, scope, message, lock }: {
  grant: BrowserGrant; scope: ChatScope; message: number; lock: () => void;
}) {
  const [result, setResult] = useState<Awaited<ReturnType<typeof copyArchiveLink>> | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);
  useEffect(() => {
    if (result?.kind === "select") {
      input.current?.focus();
      input.current?.select();
    }
  }, [result]);

  async function copy() {
    if (request.current !== null) return;
    const pending = new AbortController();
    request.current = pending;
    setBusy(true);
    setError("");
    setResult(null);
    try {
      const { handle } = await issueArchivedMessageLink(grant, scope, message, pending.signal);
      if (pending.signal.aborted) return;
      const outcome = await copyArchiveLink(archivedMessageLink(location.origin, handle), navigator.clipboard);
      if (!pending.signal.aborted) setResult(outcome);
    } catch (failure) {
      if (pending.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(failure instanceof HttpError && failure.status === 404
        ? "This archived message is unavailable." : "Could not create a message link. Try again.");
    } finally {
      request.current = null;
      if (!pending.signal.aborted) setBusy(false);
    }
  }

  return <div className="copy-message-link">
    <button type="button" className="quiet" aria-disabled={busy} onClick={() => void copy()}>Copy message link</button>
    {busy && <span role="status">Creating message link…</span>}
    {error && <span role="alert" className="error">{error}</span>}
    {result?.kind === "copied" && <span role="status">Message link copied</span>}
    {result?.kind === "select" && <input ref={input} aria-label="Archived message link" value={result.link} readOnly />}
  </div>;
}

export function OpenMessageLink({ grant, handle, open, lock, selection, mediaReady }: {
  grant: BrowserGrant; handle: MessageLinkHandle; open: (handle: MessageLinkHandle, path: string) => void; lock: () => void;
  selection?: MessageLinkSelection; mediaReady: boolean;
}) {
  const [error, setError] = useState<"missing" | "retry" | null>(null);
  const [original, setOriginal] = useState<{ filename: string; source: string; url: string | null } | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const pending = new AbortController();
    setError(null);
    setOriginal(null);
    void resolveArchivedMessageLink(grant, handle, pending.signal).then(async target => {
      if (pending.signal.aborted) return;
      const source = viewerMessagePath(target.account, target, null, target.topic ?? undefined);
      if (!selection) {
        open(handle, source);
        return;
      }
      const historyPath = messageInTopic(observationPath(target.account, target.chat, target.message, selection.observation),
        target.topic ?? undefined);
      if (selection.kind === "observation") {
        open(handle, historyPath);
        return;
      }
      const history = await loadHistory(grant, target.account, target, { around: selection.observation }, pending.signal);
      if (pending.signal.aborted) return;
      const attachment = history.revisions.find(row => row.id === selection.observation)?.media
        .find(item => item.id === selection.media);
      if (!attachment) {
        setError("missing");
        return;
      }
      setOriginal({ filename: attachment.name ?? "Archived attachment", source: historyPath,
        url: attachment.state === "available" ? mediaUrl(target.account, attachment.id) : null });
    }).catch((failure: unknown) => {
      if (pending.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(failure instanceof HttpError && failure.status === 404 ? "missing" : "retry");
    });
    return () => pending.abort();
  }, [attempt, grant, handle, lock, open, selection]);

  if (original) return <div className="unavailable-viewer">
    <h1 tabIndex={-1} data-page-heading>{original.filename}</h1>
    {mediaReady && original.url ? <a href={original.url}>Save original</a> : <p>Original download unavailable in this tab.</p>}
    <p><button className="quiet" type="button" onClick={() => open(handle, original.source)}>Open source message history</button></p>
  </div>;

  return <div className="unavailable-viewer">
    {error === null ? <p role="status">{selection?.kind === "original" ? "Opening archived attachment…" : "Opening archived message…"}</p>
      : error === "missing" ? <h1 tabIndex={-1} data-page-heading>
        {selection?.kind === "original" ? "Archived attachment unavailable" : "Archived message unavailable"}</h1>
        : <p role="alert">Could not open this archived message.{" "}
          <button className="quiet" type="button" onClick={() => setAttempt(value => value + 1)}>Retry</button></p>}
  </div>;
}
