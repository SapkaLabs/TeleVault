import { useCallback, useEffect, useState, type FormEvent } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { administratorConfigured, configureAdministrator, recoverAdministrator, signIn, signInAsReader, HttpError, type ViewerSession } from "./protocol";
import { RecoveryCodes } from "./administrator-profile";
import { Reader } from "./reader";
import { registerViewerWorker } from "./media";
import { useViewerVersion } from "./viewer-version";
import { WorkspaceBrand } from "./workspace-navigation";

type Entry = "loading" | "setup" | "login" | "reader-login" | "recover" | "unavailable" | "desktop";

function ArchiveEntry({ open }: { open: (session: ViewerSession) => void }) {
  const [entry, setEntry] = useState<Entry>("loading");
  const [codes, setCodes] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const signingIn = entry === "login" || entry === "reader-login";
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
    if (!signingIn && password !== values.get("confirm")) {
      setError("The passwords do not match.");
      return;
    }
    setBusy(true);
    try {
      if (signingIn) {
        const session: ViewerSession = entry === "reader-login"
          ? { kind: "reader", ...await signInAsReader(String(values.get("reader") ?? ""), password) }
          : { kind: "administrator", bearer: await signIn(password) };
        if (form.isConnected) open(session);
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
        : entry === "reader-login" ? "Could not sign in. Check your reader name and password."
        : "Could not sign in. Check your password.");
    } finally { setBusy(false); }
  }

  const content = codes.length > 0 ? <RecoveryCodes codes={codes} dismiss={() => { setCodes([]); setEntry("login"); }} /> :
      entry === "loading" ? <p role="status">Opening your archive…</p> :
      entry === "desktop" ? <p>Choose Open browser in TeleVault to set up the administrator.</p> :
      entry === "unavailable" ? <p role="alert">The local service is unavailable. Reopen the reader from TeleVault.</p> :
      <form className="settings-form" key={entry} onSubmit={submit}>
        <h1>{entry === "setup" ? "Set administrator password" : entry === "recover" ? "Reset administrator password"
          : entry === "reader-login" ? "Reader sign-in" : "Administrator sign-in"}</h1>
        {entry === "login" && <p>Enter your TeleVault password to open this local workspace.</p>}
        {entry === "recover" && <label>Recovery code<input name="code" autoComplete="off" required /></label>}
        {entry === "reader-login" && <label>Reader name<input name="reader" autoComplete="username" required maxLength={40} /></label>}
        <label>{signingIn ? "Password" : "New password"}<input name="password" type="password" required
          autoComplete={signingIn ? "current-password" : "new-password"} minLength={signingIn ? 1 : 12} maxLength={256} /></label>
        {!signingIn && <>
          <p>Use 12 to 256 characters.</p>
          <label>Confirm password<input name="confirm" type="password" autoComplete="new-password" required /></label>
        </>}
        {error && <p className="error" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{entry === "setup" ? "Create administrator" : entry === "recover" ? "Reset password" : "Sign in"}</button>
        {entry === "login" && <button className="text-action" type="button" disabled={busy} onClick={() => {
          setError(""); setEntry("reader-login");
        }}>Sign in as a reader</button>}
        {entry !== "setup" && <button className="text-action" type="button" disabled={busy} onClick={() => {
          setError(""); setEntry(entry === "login" ? "recover" : "login");
        }}>{entry === "login" ? "Use a recovery code" : "Administrator sign-in"}</button>}
      </form>;

  return <main className="entry">
    <header className="masthead"><WorkspaceBrand /><span className="note">Local workspace</span></header>
    <div className="entry-layout">
      <div className="signin-art" aria-hidden="true" />
      <div className="entry-content"><div className="entry-panel">{content}</div></div>
    </div>
  </main>;
}

function App() {
  const [session, setSession] = useState<ViewerSession | null>(null);
  const [visit, setVisit] = useState(0);
  const updateAvailable = useViewerVersion();
  const lock = useCallback(() => setSession(null), []);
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
    {session ? <Reader session={session} lock={lock} /> : <ArchiveEntry key={visit} open={setSession} />}
  </>;
}

const container = document.getElementById("app");
if (container) createRoot(container).render(<App />);
