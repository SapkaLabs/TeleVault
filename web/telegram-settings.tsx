import { useEffect, useRef, useState, type FormEvent } from "react";

import { AccountIdentity, Follow, type Navigate } from "./dashboard";
import { HttpError, type BrowserGrant } from "./protocol";
import { configurationPath } from "./reader-route";
import { ReaderSettingsDialog } from "./reader-settings";
import {
  addAccount, advanceLogin, beginLogin, controlAccount, eraseArchive, loadSetup, saveRegistration,
  type Control, type Delivery, type LoginAction, type Setup, type TelegramAccount, type TelegramProblem,
} from "./telegram";

function field(form: HTMLFormElement, name: string) {
  const value = new FormData(form).get(name);
  form.reset();
  return typeof value === "string" ? value : "";
}

const delivery: Record<Delivery, string> = { telegram: "Telegram", sms: "SMS", call: "phone call" };

function problemMessage(problem: TelegramProblem | null, now: number) {
  if (!problem) return null;
  switch (problem.kind) {
    case "invalid_code": return "Telegram rejected this code. Check it and try again.";
    case "code_expired": return "This code has expired. Request another when available or cancel this attempt.";
    case "wrong_password": return "Telegram rejected this password. Try again.";
    case "unsupported_challenge": return "This Telegram login method is unavailable here. Cancel the attempt to continue.";
    case "service_unavailable": return "The account service is unavailable. Check the connection and try again.";
    case "outcome_unknown": return "TeleVault could not confirm what Telegram did. Check authorization or cancel the attempt.";
    case "fresh_login_required": return "Sign in again to restore access to this account. Its archive is still available.";
    case "identity_mismatch": return "This Telegram identity cannot be attached to this account. TeleVault is closing the new session.";
    case "revocation_unconfirmed": return "Telegram has not confirmed revocation. Source work is stopped and the archive is still available.";
    case "wait": {
      const seconds = Math.max(0, problem.retry_at - now);
      return seconds ? `Telegram asked you to wait ${seconds} seconds.` : "You can retry now.";
    }
  }
}

function inlineError(failure: unknown) {
  if (failure instanceof HttpError) {
    if (failure.status === 400) return "Check the values and try again.";
    if (failure.status === 404) return "This account or login attempt changed. Use the current account status.";
    if (failure.status === 409) return "This action is unavailable in the current account state.";
  }
  return "TeleVault could not save this change. Try again.";
}

const captureConnection = {
  connecting: "Connecting for live capture…",
  receiving: "Receiving Telegram updates",
  interrupted: "Live capture interrupted",
};

function accountState(phase: TelegramAccount["phase"]): string {
  switch (phase.kind) {
    case "connected": return phase.paused ? "Capture paused" : "Telegram connected";
    case "disconnected": return "Disconnected";
    case "interrupted": return "Authorization interrupted";
    case "revoking": return "Revocation pending";
    case "checking": return "Checking authorization";
    case "requesting": return "Requesting login code";
    case "code": return "Login code required";
    case "password": return "Two-factor password required";
  }
}

export function TelegramSettings({
  grant, cursor, lock, selected, navigate,
}: {
  grant: BrowserGrant;
  cursor: number | undefined;
  lock: () => void;
  selected?: TelegramAccount["id"];
  navigate: Navigate;
}) {
  const [view, setView] = useState<Setup | null>(null);
  const [error, setError] = useState("");
  const [loadError, setLoadError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState("");
  const [now, setNow] = useState(Math.floor(Date.now() / 1_000));

  useEffect(() => {
    const controller = new AbortController();
    void loadSetup(grant, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setView(result);
      setLoadError("");
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setLoadError("Could not load Telegram account settings.");
    });
    return () => controller.abort();
  }, [grant, cursor, refresh, lock]);

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Math.floor(Date.now() / 1_000)), 1_000);
    return () => window.clearInterval(timer);
  }, []);

  async function send(action: () => Promise<void>, conflict?: string) {
    setSaving(true);
    setError("");
    setNotice("");
    try {
      await action();
      setRefresh(value => value + 1);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409 && conflict) setError(conflict);
      else setError(inlineError(failure));
    } finally {
      setSaving(false);
    }
  }

  function registration(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const data = new FormData(form);
    form.reset();
    const apiId = data.get("apiId");
    const apiHash = data.get("apiHash");
    if (typeof apiId === "string" && typeof apiHash === "string") {
      void send(() => saveRegistration(grant, Number(apiId), apiHash.trim()),
        "Disconnect accounts and finish pending login or revocation before changing registration.");
    }
  }

  const accounts = view?.accounts.filter(account => selected === undefined || account.id === selected) ?? [];
  const registrationSection = view && selected === undefined && <section className="settings-section">
    <h3>Telegram application registration</h3>
    {view.registered ? <p>Telegram application registration is configured.</p> : <>
      <p>{view.registration_unavailable
        ? "Windows could not unlock the saved registration. Enter your Telegram application credentials again."
        : "Enter your Telegram application credentials to connect accounts."}</p>
      <RegistrationForm save={registration} saving={saving} />
    </>}
    {view.registered && <details><summary>Change registration</summary>
      <RegistrationForm save={registration} saving={saving} /></details>}
  </section>;
  return (
    <section className="account-settings" aria-label="Telegram accounts">
      <h1>{selected === undefined ? "Telegram accounts" : "Telegram account settings"}</h1>
      {selected !== undefined && <Follow to={configurationPath("telegram-accounts")} navigate={navigate}>All Telegram accounts</Follow>}
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status">{notice}</p>}
      {loadError && <p role="alert" className="error">{loadError}{" "}
        <button type="button" className="quiet" onClick={() => setRefresh(value => value + 1)}>Retry</button></p>}
      {!view && !loadError && <p role="status">Loading accounts…</p>}
      {view && <>
        {!view.registered && registrationSection}
        <section className="settings-section telegram-accounts">
          {selected === undefined && <div className="account-list-heading"><h2>Accounts</h2>
            {view.registered && <form className="settings-form" onSubmit={event => {
              event.preventDefault();
              const name = field(event.currentTarget, "name").trim();
              void send(() => addAccount(grant, name));
            }}>
              <label>Account label<input name="name" required maxLength={96} /></label>
              <button className="primary" type="submit" disabled={saving}>Add account</button>
            </form>}</div>}
          {selected === undefined && accounts.length === 0 && <p>No Telegram accounts yet.</p>}
          {selected !== undefined && accounts.length === 0 && <p role="status">This archive is unavailable.</p>}
          {accounts.map(account => <AccountCard
            key={account.id}
            account={account}
            configured={view.registered}
            now={now}
            disabled={saving}
            navigate={navigate}
            login={phone => send(() => beginLogin(grant, account, phone))}
            advance={action => {
              if (account.attempt) {
                const attempt = account.attempt;
                return send(() => advanceLogin(grant, account, attempt, action));
              }
              return Promise.resolve();
            }}
            control={action => send(() => controlAccount(grant, account, action))}
            erase={(revision, confirmation) => send(async () => {
              const state = await eraseArchive(grant, account.id, revision, confirmation);
              setNotice(state === "complete" ? `Archive deleted for ${account.name}.`
                : `File cleanup is pending for ${account.name}. Close open files or reconnect the archive drive, then retry.`);
            }, "This archive changed or an export is still running. Check the account status and try again.")}
          />)}
        </section>
        {view.registered && registrationSection}
      </>}
    </section>
  );
}

function RegistrationForm({
  save, saving,
}: {
  save: (event: FormEvent<HTMLFormElement>) => void;
  saving: boolean;
}) {
  return <form className="settings-form" onSubmit={save}>
    <label>Application API ID<input name="apiId" inputMode="numeric" pattern="[0-9]+" required autoComplete="off" /></label>
    <label>Application API hash<input name="apiHash" type="password" pattern="[A-Fa-f0-9]{32}" required autoComplete="off" /></label>
    <button className="primary" type="submit" disabled={saving}>Save registration</button>
  </form>;
}

export function AccountCard({
  account, configured, now, disabled, login, advance, control, erase, navigate,
}: {
  account: TelegramAccount;
  configured: boolean;
  now: number;
  disabled: boolean;
  login: (phone: string) => Promise<void>;
  advance: (action: LoginAction) => Promise<void>;
  control: (action: Control) => Promise<void>;
  erase: (revision: number, confirmation: string) => Promise<void>;
  navigate: Navigate;
}) {
  const phase = account.phase;
  const problem = "problem" in phase ? phase.problem : null;
  const waiting = problem?.kind === "wait" && problem.retry_at > now;
  const deletion = phase.kind === "disconnected" ? account.archive_erasure : undefined;
  const [confirmedView, setConfirmedView] = useState<TelegramAccount["archive_erasure"]>();
  const [confirmation, setConfirmation] = useState("");
  const eraseButton = useRef<HTMLButtonElement>(null);
  const showLogin = configured && !deletion?.cleanup_pending && (phase.kind === "disconnected" ||
    (phase.kind === "interrupted" && phase.problem.kind === "fresh_login_required"));
  const cancel = account.attempt && (
    phase.kind === "code" || phase.kind === "password" || phase.kind === "requesting" ||
    (phase.kind === "interrupted" && phase.problem.kind !== "fresh_login_required")
  );

  return <article className="account-card" aria-label={account.name}>
    <header className="account-card-heading">
      <h3><AccountIdentity account={account} /></h3>
      <span className="account-phase" data-phase={phase.kind === "connected" && phase.paused ? "paused" : phase.kind}>{accountState(phase)}</span>
      <Follow to={configurationPath("capture-policy", account.id)} navigate={navigate} className="quiet"
        focusKey={`capture-policy-${account.id}`}>Review chat selection</Follow>
    </header>
    {problem && <p role="status">{problemMessage(problem, now)}</p>}
    {showLogin && <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      void login(field(event.currentTarget, "phone").trim());
    }}>
      <label>Telegram phone number<input name="phone" type="tel" placeholder="+ country code and number" required autoComplete="off" /></label>
      <button type="submit" className="primary" disabled={disabled}>Request login code</button>
    </form>}
    {phase.kind === "requesting" && <p role="status">Waiting for Telegram…</p>}
    {phase.kind === "checking" && <p role="status">Checking Telegram authorization…</p>}
    {phase.kind === "code" && <>
      <p>Enter the code from {delivery[phase.prompt.delivery]}.</p>
      <form className="settings-form" onSubmit={event => {
        event.preventDefault();
        void advance({ kind: "code", code: field(event.currentTarget, "code").trim() });
      }}>
        <label>Login code<input name="code" inputMode="numeric" pattern={`[0-9]{${phase.prompt.digits}}`} required autoComplete="one-time-code" /></label>
        <button className="primary" type="submit" disabled={disabled || waiting || problem?.kind === "code_expired"}>Verify code</button>
      </form>
      {phase.prompt.next_delivery && phase.prompt.resend_at !== null && <button className="quiet"
        disabled={disabled || waiting || phase.prompt.resend_at > now}
        onClick={() => void advance({ kind: "resend" })}>
        Resend by {delivery[phase.prompt.next_delivery]}{phase.prompt.resend_at > now ? ` in ${phase.prompt.resend_at - now}s` : ""}
      </button>}
    </>}
    {phase.kind === "password" && <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      void advance({ kind: "password", password: field(event.currentTarget, "password") });
    }}>
      <label>Telegram two-factor password<input name="password" type="password" required autoComplete="off" /></label>
      <button className="primary" type="submit" disabled={disabled || waiting}>Verify password</button>
    </form>}
    {phase.kind === "connected" && <>
      {account.capture && <div role="status">
        <p>{captureConnection[account.capture.connection]}</p>
        <p>{account.capture.known_gap
          ? "Archive coverage includes gaps or unresolved updates."
          : "Archive coverage is unverified. Some Telegram changes may be missed."}</p>
      </div>}
      <div className="account-actions">
        <button className="quiet" disabled={disabled} onClick={() => void control(phase.paused ? "resume" : "pause")}>
          {phase.paused ? "Resume capture" : "Pause capture"}
        </button>
        <button className="quiet" disabled={disabled} onClick={() => {
          if (window.confirm("Disconnect this Telegram account? TeleVault will keep its archive.")) void control("disconnect");
        }}>Disconnect</button>
      </div>
    </>}
    {phase.kind === "interrupted" && !waiting && <>
      {phase.problem.kind === "outcome_unknown" || phase.problem.kind === "service_unavailable"
        ? <button className="quiet" disabled={disabled} onClick={() => void control("retry_verification")}>Check authorization</button>
        : null}
      {phase.problem.kind === "wait" && account.attempt &&
        <button className="quiet" disabled={disabled} onClick={() => void advance({ kind: "retry_send" })}>Retry code request</button>}
    </>}
    {phase.kind === "revoking" && <>
      <p role="status">Waiting for Telegram to revoke this session.</p>
      {problem && <button className="quiet" disabled={disabled || waiting}
        onClick={() => void control("retry_revocation")}>Retry revocation</button>}
    </>}
    {cancel && <button className="quiet" disabled={disabled} onClick={() => void advance({ kind: "cancel" })}>
      Cancel login
    </button>}
    {deletion && <div className="account-actions">
      {deletion.cleanup_pending && <p role="status">Archive file cleanup is pending. Finish cleanup to reconnect.</p>}
      <button type="button" className="quiet danger" ref={eraseButton} disabled={disabled} onClick={() => {
        setConfirmation("");
        setConfirmedView(deletion);
      }}>{deletion.cleanup_pending ? "Retry file cleanup" : "Delete archive…"}</button>
    </div>}
    {deletion && confirmedView?.revision === deletion.revision && <ReaderSettingsDialog
      title={deletion.cleanup_pending ? `Finish deleting archive for ${account.name}` : `Delete archive for ${account.name}`}
      trigger={eraseButton.current} close={() => setConfirmedView(undefined)}>
      <p>This permanently removes the captured history and files used only by this archive. The account remains available to reconnect.</p>
      <form className="settings-form" onSubmit={event => {
        event.preventDefault();
        if (disabled || confirmation !== account.name) return;
        setConfirmedView(undefined);
        void erase(confirmedView.revision, confirmation);
      }}>
        <label>Type the account name to confirm<input value={confirmation} onChange={event => setConfirmation(event.currentTarget.value)}
          autoComplete="off" required /></label>
        <button className="quiet danger" type="submit" disabled={disabled || confirmation !== account.name}>
          {deletion.cleanup_pending ? "Finish deleting archive" : "Permanently delete archive"}
        </button>
      </form>
    </ReaderSettingsDialog>}
  </article>;
}
