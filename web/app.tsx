import { useCallback, useEffect, useState, type FormEvent } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { administratorConfigured, configureAdministrator, recoverAdministrator, signIn, HttpError, type BrowserGrant } from "./protocol";
import { RecoveryCodes } from "./administrator-profile";
import { Reader } from "./reader";
import { registerViewerWorker } from "./media";
import { useViewerVersion } from "./viewer-version";

type Entry = "loading" | "setup" | "login" | "recover" | "unavailable" | "desktop";

function AdministratorEntry({ open }: { open: (grant: BrowserGrant) => void }) {
  const [entry, setEntry] = useState<Entry>("loading");
  const [codes, setCodes] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const setupToken = new URLSearchParams(location.hash.slice(1)).get("setup");
  useEffect(() => {
    const controller = new AbortController();
    void administratorConfigured(controller.signal).then(configured => {
      if (!controller.signal.aborted) setEntry(configured ? "login" : setupToken ? "setup" : "desktop");
    }).catch(() => { if (!controller.signal.aborted) setEntry("unavailable"); });
    return () => controller.abort();
  }, [setupToken]);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const form = event.currentTarget;
    const values = new FormData(form);
    const password = String(values.get("password") ?? "");
    setError("");
    if (entry !== "login" && password !== values.get("confirm")) {
      setError("The passwords do not match.");
      return;
    }
    setBusy(true);
    try {
      if (entry === "login") {
        const grant = await signIn(password);
        if (form.isConnected) open(grant);
      } else {
        const next = entry === "setup" && setupToken
          ? await configureAdministrator(password, setupToken)
          : await recoverAdministrator(password, String(values.get("code") ?? ""));
        if (!form.isConnected) return;
        form.reset();
        history.replaceState(history.state, "", location.pathname + location.search);
        setCodes(next);
      }
    } catch (failure) {
      setError(failure instanceof HttpError && failure.status === 429 ? "Too many attempts. Try again in 30 seconds."
        : entry === "recover" ? "Could not reset the password. Check the recovery code."
        : entry === "setup" ? "Could not set the password. Reopen the reader from TeleVault."
        : "Could not sign in. Check your password.");
    } finally { setBusy(false); }
  }

  return <main className="entry">
    <div className="wordmark">TeleVault</div>
    {codes.length > 0 ? <RecoveryCodes codes={codes} dismiss={() => { setCodes([]); setEntry("login"); }} /> :
      entry === "loading" ? <p role="status">Opening your archive…</p> :
      entry === "desktop" ? <p>Choose Open browser in TeleVault to set up the administrator.</p> :
      entry === "unavailable" ? <p role="alert">The local service is unavailable. Reopen the reader from TeleVault.</p> :
      <form className="settings-form" key={entry} onSubmit={submit}>
        <h1>{entry === "setup" ? "Set administrator password" : entry === "recover" ? "Reset administrator password" : "Administrator sign-in"}</h1>
        {entry === "recover" && <label>Recovery code<input name="code" autoComplete="off" required /></label>}
        <label>{entry === "login" ? "Password" : "New password"}<input name="password" type="password" required
          autoComplete={entry === "login" ? "current-password" : "new-password"} minLength={entry === "login" ? 1 : 12} maxLength={256} /></label>
        {entry !== "login" && <>
          <p>Use 12 to 256 characters.</p>
          <label>Confirm password<input name="confirm" type="password" autoComplete="new-password" required /></label>
        </>}
        {error && <p role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{entry === "setup" ? "Create administrator" : entry === "recover" ? "Reset password" : "Sign in"}</button>
        {entry !== "setup" && <button className="quiet" type="button" disabled={busy} onClick={() => {
          setError(""); setEntry(entry === "login" ? "recover" : "login");
        }}>{entry === "login" ? "Use a recovery code" : "Back to sign-in"}</button>}
      </form>}
  </main>;
}

function App() {
  const [grant, setGrant] = useState<BrowserGrant | null>(null);
  const [visit, setVisit] = useState(0);
  const updateAvailable = useViewerVersion();
  const lock = useCallback(() => setGrant(null), []);
  useEffect(() => {
    void registerViewerWorker()?.catch(() => undefined);
    const leave = () => flushSync(() => { lock(); setVisit(value => value + 1); });
    addEventListener("pagehide", leave);
    return () => removeEventListener("pagehide", leave);
  }, [lock]);
  return <>
    {updateAvailable && <div className="viewer-update" role="status">A new Viewer version is ready.
      <button className="quiet" type="button" onClick={() => location.reload()}>Reload Viewer</button>
    </div>}
    {grant ? <Reader grant={grant} lock={lock} /> : <AdministratorEntry key={visit} open={setGrant} />}
  </>;
}

const container = document.getElementById("app");
if (container) createRoot(container).render(<App />);
