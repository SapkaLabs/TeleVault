import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { appendChatRoster } from "./chat-roster";
import { loadLocalReaders, saveLocalReader, type LocalReader, type LocalReaderGrant } from "./local-readers-api";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadAccounts, loadRoster, type ReaderAccount, type Roster } from "./reader-api";

type Account = ChatScope["account"];
type Chat = ChatScope["chat"];
type Access = { kind: "none" } | { kind: "all" } | { kind: "chats"; selected: Chat[] };
type Settings = { readers: LocalReader[]; accounts: ReaderAccount[] };
type Editor = { kind: "closed" } | { kind: "create" } | { kind: "edit"; reader: LocalReader };

export function LocalReaderSettings({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [failed, setFailed] = useState(false);
  const [reload, setReload] = useState(0);
  const [editor, setEditor] = useState<Editor>({ kind: "closed" });
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const request = new AbortController();
    setFailed(false);
    void Promise.all([loadLocalReaders(grant, request.signal), loadAccounts(grant, request.signal)])
      .then(([readers, accounts]) => {
        if (!request.signal.aborted) setSettings({ readers, accounts });
      }).catch((error: unknown) => {
        if (request.signal.aborted) return;
        if (error instanceof HttpError && error.status === 401) lock();
        else setFailed(true);
      });
    return () => request.abort();
  }, [grant, lock, reload]);

  function saved(reader: LocalReader) {
    setSettings(current => current && {
      ...current, readers: [...current.readers.filter(item => item.id !== reader.id), reader]
        .sort((first, second) => first.name.localeCompare(second.name)),
    });
    setNotice(reader.active ? "Reader settings saved." : "Reader access disabled.");
    setEditor({ kind: "edit", reader });
  }

  return <section className="account-settings local-reader-settings">
    <header className="local-reader-heading">
      <div><h2>Local readers</h2><p>Choose which Telegram accounts or chats each reader may open.</p></div>
      <button type="button" disabled={!settings} onClick={() => { setNotice(""); setEditor({ kind: "create" }); }}>Add reader</button>
    </header>
    <p className="note">Reader sign-in is pending.</p>
    {failed ? <p className="error" role="alert">Could not load reader settings.{" "}
      <button type="button" className="quiet" onClick={() => setReload(value => value + 1)}>Retry</button>
    </p> : !settings && <p role="status">Loading readers…</p>}
    {settings && <div className="local-reader-layout">
      <div>
        {settings.readers.length === 0 ? <p>No local readers yet.</p> :
          <ul className="local-reader-list" aria-label="Local readers">
            {settings.readers.map(reader => <li key={reader.id}>
              <button type="button" className="quiet"
                aria-pressed={editor.kind === "edit" && editor.reader.id === reader.id}
                onClick={() => { setNotice(""); setEditor({ kind: "edit", reader }); }}>
                <span>{reader.name}</span><small>{reader.active ? "Enabled" : "Disabled"}</small>
              </button>
            </li>)}
          </ul>}
      </div>
      {editor.kind !== "closed" && <ReaderEditor
        key={editor.kind === "create" ? "new" : `${editor.reader.id}:${editor.reader.revision}`}
        grant={grant} accounts={settings.accounts} reader={editor.kind === "edit" ? editor.reader : null}
        saved={saved} refresh={() => { setEditor({ kind: "closed" }); setReload(value => value + 1); }}
        close={() => setEditor({ kind: "closed" })} lock={lock} />}
    </div>}
    {notice && <p role="status" className="note">{notice}</p>}
  </section>;
}

function startingAccess(grants: LocalReaderGrant[]) {
  const access = new Map<Account, Access>();
  for (const grant of grants) {
    const current = access.get(grant.account);
    if (grant.chat === null) access.set(grant.account, { kind: "all" });
    else if (current?.kind !== "all") access.set(grant.account, {
      kind: "chats", selected: [...(current?.kind === "chats" ? current.selected : []), grant.chat],
    });
  }
  return access;
}

function ReaderEditor({ grant, accounts, reader, saved, close, refresh, lock }: {
  grant: BrowserGrant; accounts: ReaderAccount[]; reader: LocalReader | null; saved: (reader: LocalReader) => void;
  close: () => void; refresh: () => void; lock: () => void;
}) {
  const [name, setName] = useState(reader?.name ?? "");
  const [password, setPassword] = useState("");
  const [active, setActive] = useState(reader?.active ?? true);
  const [scope, setScope] = useState(() => startingAccess(reader?.grants ?? []));
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending.current) return;
    const grants = Array.from(scope.entries()).flatMap(([account, access]): LocalReaderGrant[] =>
      access.kind === "all" ? [{ account, chat: null }]
        : access.kind === "chats" ? access.selected.map(chat => ({ account, chat })) : []);
    const request = pending.current = new AbortController();
    setSaving(true);
    setError("");
    try {
      const result = await saveLocalReader(grant, reader
        ? { kind: "update", id: reader.id, revision: reader.revision, active, password: password || undefined, grants }
        : { kind: "create", name, password, grants }, request.signal);
      if (!request.signal.aborted) saved(result);
    } catch (failure: unknown) {
      if (request.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409) setError(reader
        ? "Reader settings changed. Reload readers before editing again." : "This reader name is already in use.");
      else if (failure instanceof HttpError && failure.status === 404) setError("An account, chat or reader is no longer available.");
      else if (failure instanceof HttpError && failure.status === 400) setError("Check the reader name, password and selected chats.");
      else setError("Could not save reader settings. Try again.");
    } finally {
      pending.current = null;
      if (!request.signal.aborted) setSaving(false);
    }
  }

  return <form className="local-reader-editor" onSubmit={save}>
    <h3>{reader ? reader.name : "New reader"}</h3>
    <fieldset disabled={saving}>
      <div className="settings-form">
        {!reader && <label>Reader name
          <input required minLength={3} maxLength={40} autoComplete="off" value={name}
            onChange={event => setName(event.target.value)} />
        </label>}
        <label>{reader ? "New password (optional)" : "Password"}
          <input type="password" required={!reader} minLength={12} maxLength={256} autoComplete="new-password"
            value={password} onChange={event => setPassword(event.target.value)} />
        </label>
      </div>
      {reader && <label className="local-reader-check"><input type="checkbox" checked={active}
        onChange={event => setActive(event.target.checked)} /> Enable reader access</label>}
      {accounts.length === 0 && <p>No Telegram accounts are available for sharing.</p>}
      {accounts.map(account => {
        const access = scope.get(account.id) ?? { kind: "none" };
        function change(updated: Access) {
          setScope(previous => new Map(previous).set(account.id, updated));
        }
        return <fieldset className="local-reader-account" key={account.id}>
          <legend>{account.name}</legend>
          <label>Access
            <select value={access.kind} onChange={event => {
              const value = event.target.value;
              if (value === "none" || value === "all") change({ kind: value });
              if (value === "chats") change({ kind: "chats", selected: [] });
            }}>
              <option value="none">No access</option><option value="all">Entire account</option>
              <option value="chats">Selected chats</option>
            </select>
          </label>
          {access.kind === "chats" && <ChatPicker grant={grant} account={account.id} selected={access.selected} lock={lock}
            toggle={chat => change({ kind: "chats", selected: access.selected.includes(chat)
              ? access.selected.filter(item => item !== chat) : [...access.selected, chat] })} />}
        </fieldset>;
      })}
      <div className="settings-form">
        <button type="submit">{saving ? "Saving…" : reader ? "Save reader" : "Create reader"}</button>
        <button type="button" className="quiet" onClick={close}>Cancel</button>
      </div>
    </fieldset>
    {error && <p className="error" role="alert">{error} {reader && <button type="button" className="quiet" onClick={refresh}>Reload readers</button>}</p>}
  </form>;
}

function ChatPicker({ grant, account, selected, toggle, lock }: {
  grant: BrowserGrant; account: Account; selected: Chat[]; toggle: (chat: Chat) => void; lock: () => void;
}) {
  const [archived, setArchived] = useState(false);
  return <div className="local-reader-chat-list">
    <label className="local-reader-check"><input type="checkbox" checked={archived}
      onChange={event => setArchived(event.target.checked)} /> Telegram Archived chats</label>
    <ChatGrantPage key={archived ? "archived" : "ordinary"} grant={grant} account={account} archived={archived}
      selected={selected} toggle={toggle} lock={lock} />
    <p>{selected.length} selected</p>
  </div>;
}

function ChatGrantPage({ grant, account, archived, selected, toggle, lock }: {
  grant: BrowserGrant; account: Account; archived: boolean; selected: Chat[]; toggle: (chat: Chat) => void; lock: () => void;
}) {
  const [page, setPage] = useState<Roster | null>(null);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const request = useRef<AbortController | null>(null);
  const load = useCallback((after: Roster["next"]) => {
    request.current?.abort();
    const active = request.current = new AbortController();
    setBusy(true);
    setFailed(false);
    void loadRoster(grant, account, after, active.signal, archived ? "archived" : null)
      .then(result => {
        if (!active.signal.aborted) setPage(current => after && current ? appendChatRoster(current, result) : result);
      }).catch((error: unknown) => {
        if (active.signal.aborted) return;
        if (error instanceof HttpError && error.status === 401) lock();
        else setFailed(true);
      }).finally(() => { if (!active.signal.aborted) setBusy(false); });
  }, [grant, account, archived, lock]);
  useEffect(() => {
    load(null);
    return () => request.current?.abort();
  }, [load]);

  return <>
    {page?.chats.map(chat => <label key={chat.chat} className="local-reader-check">
      <input type="checkbox" checked={selected.includes(chat.chat)} onChange={() => toggle(chat.chat)} /> {chat.name}
    </label>)}
    {page?.chats.length === 0 && <p>No chats in this list.</p>}
    {busy && <p role="status">Loading chats…</p>}
    {failed && <p role="alert" className="error">Could not load chats.</p>}
    {!busy && (failed || page?.next) && <button type="button" className="quiet" onClick={() => load(page?.next ?? null)}>
      {failed ? "Retry" : "Load more chats"}
    </button>}
  </>;
}
