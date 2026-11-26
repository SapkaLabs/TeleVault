import { useState } from "react";
import { HttpError, rotateRecoveryCodes, type BrowserGrant } from "./protocol";

export function RecoveryCodes({ codes, dismiss }: { codes: string[]; dismiss: () => void }) {
  return <section aria-label="Recovery codes">
    <h2>Save your recovery codes</h2>
    <p>Each code can reset your password. Save this set somewhere private before continuing. You can create a new set from Profile.</p>
    <ul>{codes.map(code => <li key={code}><code>{code}</code></li>)}</ul>
    <button className="primary" onClick={dismiss}>I saved my codes</button>
  </section>;
}

export function AdministratorProfile({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const [codes, setCodes] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function rotate() {
    setBusy(true);
    setError("");
    try { setCodes(await rotateRecoveryCodes(grant)); }
    catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not replace recovery codes.");
    } finally { setBusy(false); }
  }
  return <section className="account-settings reader-options">
    <h1 tabIndex={-1} data-page-heading>Administrator profile</h1>
    {codes.length ? <RecoveryCodes codes={codes} dismiss={() => setCodes([])} /> : <>
      <p>Replacing the recovery codes immediately invalidates the previous set.</p>
      <button className="quiet" disabled={busy} onClick={rotate}>Replace recovery codes</button>
    </>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
