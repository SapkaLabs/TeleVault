import { useEffect, useRef, useState } from "react";
import { archivedMessageLink, viewerMessagePath } from "./reader-route";
import { HttpError, type BrowserGrant, type ChatScope, type MessageLinkHandle } from "./protocol";
import { issueArchivedMessageLink, resolveArchivedMessageLink } from "./reader-api";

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

export function OpenMessageLink({ grant, handle, open, lock }: {
  grant: BrowserGrant; handle: MessageLinkHandle; open: (handle: MessageLinkHandle, path: string) => void; lock: () => void;
}) {
  const [error, setError] = useState<"missing" | "retry" | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const pending = new AbortController();
    setError(null);
    void resolveArchivedMessageLink(grant, handle, pending.signal).then(target => {
      if (!pending.signal.aborted) open(handle, viewerMessagePath(target.account, target, null, target.topic ?? undefined));
    }).catch((failure: unknown) => {
      if (pending.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(failure instanceof HttpError && failure.status === 404 ? "missing" : "retry");
    });
    return () => pending.abort();
  }, [attempt, grant, handle, lock, open]);

  return <div className="unavailable-viewer">
    {error === null ? <p role="status">Opening archived message…</p>
      : error === "missing" ? <h1 tabIndex={-1} data-page-heading>Archived message unavailable</h1>
        : <p role="alert">Could not open this archived message.{" "}
          <button className="quiet" type="button" onClick={() => setAttempt(value => value + 1)}>Retry</button></p>}
  </div>;
}
