import { useEffect, useRef, useState, type FormEvent } from "react";
import { createArchiveConnection, loadArchiveConnections, updateArchiveConnection,
  type ArchiveConnection, type ArchiveConnectionChat, type ArchiveConnectionSetup } from "./archive-connections-api";
import { ChatPicker } from "./local-reader-settings";
import { ArchiveTopicSettings } from "./archive-topic-settings";
import { HttpError, type BrowserGrant } from "./protocol";
import { loadAccounts, type ReaderAccount } from "./reader-api";

type Selection = { kind: "new" } | { kind: "edit"; connection: ArchiveConnection };
type Settings = { accounts: ReaderAccount[]; connections: ArchiveConnection[] };

export function ArchiveConnectionSettings({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [selection, setSelection] = useState<Selection | null>(null);
  const [setup, setSetup] = useState<ArchiveConnectionSetup | null>(null);
  const [reload, setReload] = useState(0);
  const [failed, setFailed] = useState(false);
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const request = new AbortController();
    setFailed(false);
    void Promise.all([loadAccounts(grant, request.signal), loadArchiveConnections(grant, request.signal)])
      .then(([accounts, connections]) => {
        if (!request.signal.aborted) setSettings({ accounts, connections });
      }).catch((error: unknown) => {
        if (request.signal.aborted) return;
        if (error instanceof HttpError && error.status === 401) lock();
        else setFailed(true);
      });
    return () => request.abort();
  }, [grant, lock, reload]);

  function saved(connection: ArchiveConnection, issued: ArchiveConnectionSetup | null) {
    setSettings(current => current && { ...current,
      connections: [...current.connections.filter(item => item.id !== connection.id), ...(connection.active ? [connection] : [])]
        .sort((first, second) => first.name.localeCompare(second.name)),
    });
    setSelection(connection.active ? { kind: "edit", connection } : null);
    setSetup(issued);
    setNotice(connection.active ? "Connection saved." : "Connection revoked.");
  }

  return <><section className="account-settings local-reader-settings">
    <header className="local-reader-heading">
      <div><h2>Archive connections</h2><p>Choose which archived chats an assistant may read through each connection.</p></div>
      <button type="button" disabled={!settings} onClick={() => { setSetup(null); setSelection({ kind: "new" }); }}>
        Add connection
      </button>
    </header>
    {failed && <p className="error" role="alert">Could not load archive connections.{" "}
      <button type="button" className="quiet" onClick={() => setReload(value => value + 1)}>Retry</button></p>}
    {!settings && !failed && <p role="status">Loading archive connections…</p>}
    {notice && <p role="status">{notice}</p>}
    {settings && <div className="local-reader-layout">
      <ul className="local-reader-list" aria-label="Archive connections">
        {settings.connections.map(connection => <li key={connection.id}>
          <button type="button" className="quiet" disabled={!connection.active}
            aria-pressed={selection?.kind === "edit" && selection.connection.id === connection.id}
            onClick={() => { setSetup(null); setSelection({ kind: "edit", connection }); }}>
            <span>{connection.name}</span><small>{connection.active ? "Active" : "Revoked"}</small>
          </button>
        </li>)}
      </ul>
      {selection && <ConnectionEditor
        key={selection.kind === "new" ? "new" : `${selection.connection.id}:${selection.connection.revision}`}
        grant={grant} lock={lock} accounts={settings.accounts}
        connection={selection.kind === "edit" ? selection.connection : null} saved={saved}
        reload={() => { setSelection(null); setReload(value => value + 1); }} />}
    </div>}
    {setup && <fieldset>
      <legend>Private plugin setup for {setup.connection.name}</legend>
      <p>Copy these values into the local plugin configuration. The credential is shown once.</p>
      <label>Archive ID <input readOnly value={setup.archive_id} /></label>
      <label>Connection credential <input readOnly value={setup.credential} autoComplete="off" /></label>
      <button type="button" className="quiet" onClick={() => setSetup(null)}>Done</button>
    </fieldset>}
  </section>
  {settings && <ArchiveTopicSettings grant={grant} lock={lock} connections={settings.connections} />}
  </>;
}

function ConnectionEditor({ grant, lock, accounts, connection, saved, reload }: {
  grant: BrowserGrant; lock: () => void; accounts: ReaderAccount[]; connection: ArchiveConnection | null;
  saved: (connection: ArchiveConnection, issued: ArchiveConnectionSetup | null) => void; reload: () => void;
}) {
  const [name, setName] = useState(connection?.name ?? "");
  const [chats, setChats] = useState(connection?.chats ?? []);
  const [account, setAccount] = useState<ReaderAccount | null>(accounts[0] ?? null);
  const [busy, setBusy] = useState(false);
  const [confirmRevoke, setConfirmRevoke] = useState(false);
  const [error, setError] = useState("");
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  async function submit(active: boolean) {
    if (pending.current) return;
    const request = pending.current = new AbortController();
    setBusy(true);
    setError("");
    try {
      if (connection) {
        const updated = await updateArchiveConnection(grant, connection, active ? name : connection.name,
          active ? chats : [], active, request.signal);
        if (!request.signal.aborted) saved(updated, null);
      } else {
        const issued = await createArchiveConnection(grant, name, chats, request.signal);
        if (!request.signal.aborted) saved(issued.connection, issued);
      }
    } catch (failure: unknown) {
      if (request.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409) setError("This name is in use, the connection changed, or the connection limit was reached.");
      else if (failure instanceof HttpError && failure.status === 404) setError("An account, chat or connection is unavailable.");
      else if (failure instanceof HttpError && failure.status === 400) setError("Check the name and select up to 200 chats.");
      else setError("Could not save the connection.");
    } finally {
      pending.current = null;
      if (!request.signal.aborted) setBusy(false);
    }
  }

  function toggle(target: ArchiveConnectionChat) {
    setChats(previous => previous.some(item => item.account === target.account && item.chat === target.chat)
      ? previous.filter(item => item.account !== target.account || item.chat !== target.chat)
      : [...previous, target]);
  }

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void submit(true);
  }

  return <form className="local-reader-editor" onSubmit={save}>
    <h3>{connection ? connection.name : "New connection"}</h3>
    <fieldset disabled={busy}>
      <div className="settings-form">
        <label>Connection name <input required maxLength={64} value={name} onChange={event => setName(event.target.value)} /></label>
        {account && <label>Telegram account
          <select value={account.id} onChange={event => setAccount(accounts.find(item => String(item.id) === event.target.value) ?? null)}>
            {accounts.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
          </select>
        </label>}
      </div>
      {account && <ChatPicker key={account.id} grant={grant} account={account.id} lock={lock}
        selected={chats.filter(item => item.account === account.id).map(item => item.chat)}
        toggle={chat => toggle({ account: account.id, chat })} />}
      <p>{chats.length} chats selected across accounts. Select only material you may share with the assistant.</p>
      <div className="settings-form">
        <button type="submit">{busy ? "Saving…" : connection ? "Save connection" : "Create connection"}</button>
        {connection && !confirmRevoke && <button type="button" className="quiet" onClick={() => setConfirmRevoke(true)}>Revoke connection</button>}
        {confirmRevoke && <>
          <button type="button" onClick={() => void submit(false)}>Permanently revoke</button>
          <button type="button" className="quiet" onClick={() => setConfirmRevoke(false)}>Cancel</button>
        </>}
      </div>
    </fieldset>
    {error && <p className="error" role="alert">{error}{" "}
      <button type="button" className="quiet" onClick={reload}>Reload connections</button></p>}
  </form>;
}
