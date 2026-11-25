import { useEffect, useRef, useState } from "react";
import { copyArchiveLink } from "./message-link";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { requestDesktopFileAction, type DesktopFileAction, type Media } from "./reader-api";

export type DesktopFileAccess = { grant: BrowserGrant; lock: () => void; scope: ChatScope; message: number };

export function DesktopFileControls({ access, media }: { access: DesktopFileAccess; media: Media }) {
  const { grant, lock, scope, message } = access;
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState("");
  const [error, setError] = useState("");
  const [path, setPath] = useState("");
  const active = useRef<AbortController | null>(null);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => { if (path) { input.current?.focus(); input.current?.select(); } }, [path]);

  async function run(action: DesktopFileAction) {
    if (active.current) return;
    const operation = new AbortController();
    active.current = operation;
    setBusy(true);
    setPath("");
    setNote("");
    setError("");
    try {
      const result = await requestDesktopFileAction(grant, scope, message, media.id, action, operation.signal);
      if (operation.signal.aborted) return;
      if (action === "copy_path") {
        if (!result.path) throw new Error("The archive path is unavailable.");
        const copied = await copyArchiveLink(result.path, navigator.clipboard);
        if (operation.signal.aborted) return;
        if (copied.kind === "select") setPath(copied.link);
        else setNote("Archive path copied.");
      } else setNote(action === "open" ? "Sent to the Windows default app." : "Revealed in Windows Explorer.");
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && (failure.status === 404 || failure.status === 409)) setError("This local original is unavailable.");
      else setError("Windows could not complete the file action.");
    } finally {
      if (!operation.signal.aborted) {
        active.current = null;
        setBusy(false);
      }
    }
  }

  return <div className="desktop-file-controls">
    <div className="peer-info-actions">
      <button type="button" className="quiet" aria-disabled={busy} onClick={() => void run("copy_path")}>Copy archive path</button>
      {media.preview && <button type="button" className="quiet" aria-disabled={busy} onClick={() => void run("open")}>Open on desktop</button>}
      <button type="button" className="quiet" aria-disabled={busy} onClick={() => void run("reveal")}>Show in folder</button>
    </div>
    {note && <p role="status" className="note">{note}</p>}
    {error && <p role="alert" className="error">{error}</p>}
    {path && <input ref={input} aria-label="Managed archive path" readOnly value={path} />}
  </div>;
}
