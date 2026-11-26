import { useEffect, useRef, useState } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { verifyOriginal, type OriginalCheck } from "./reader-api";

export type OriginalVerificationAccess = {
  grant: BrowserGrant; scope: ChatScope; message: number; lock: () => void; onChecked?: () => void;
};

const checkLabels: Record<OriginalCheck["state"], string> = {
  verified: "Original verified.",
  missing_object: "The original is missing from the archive volume.",
  volume_unavailable: "The archive volume is unavailable.",
  integrity_failed: "The original failed its integrity check.",
  changed: "The original changed during verification. Try again.",
  unreadable: "The original could not be read. Try again.",
};

export function VerifyOriginal({ access, media, label }: { access: OriginalVerificationAccess; media: number; label: string }) {
  const { grant, lock, scope, message, onChecked } = access;
  const [running, setRunning] = useState(false);
  const [status, setStatus] = useState("");
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function run() {
    if (active.current && !active.current.signal.aborted) return;
    const operation = new AbortController();
    active.current = operation;
    setRunning(true);
    setStatus("");
    try {
      const checked = await verifyOriginal(grant, scope, message, media, operation.signal);
      if (operation.signal.aborted) return;
      const dimensions = checked.width && checked.height ? ` ${checked.width} × ${checked.height}.` : "";
      setStatus(checkLabels[checked.state] + dimensions);
      if (checked.state === "verified" || checked.state === "missing_object" || checked.state === "integrity_failed") onChecked?.();
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setStatus("Could not verify this original.");
    } finally {
      if (!operation.signal.aborted) {
        active.current = null;
        setRunning(false);
      }
    }
  }

  return <div className="verify-original">
    <button type="button" className="quiet" aria-label={`Verify original ${label}`} aria-disabled={running}
      onClick={() => void run()}>{running ? "Verifying original…" : "Verify original"}</button>
    {status && <p className="note" role="status">{status}</p>}
  </div>;
}
