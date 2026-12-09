import { useEffect, useRef, useState, type FormEvent } from "react";
import { issueArchiveToken, loadArchiveSettings, revokeArchiveToken, saveArchiveSource, setDefaultSource,
  type ArchiveMcpSettings, type ArchiveMcpSetup, type ArchiveSource, type ArchiveSourceChat } from "./archive-connections-api";
import { ChatPicker } from "./local-reader-settings";
import { ArchiveTopicSettings } from "./archive-topic-settings";
import { HttpError, type BrowserGrant } from "./protocol";
import { loadAccounts, type ReaderAccount } from "./reader-api";

type Selection = { kind: "new" } | { kind: "edit"; source: ArchiveSource };
type Settings = { accounts: ReaderAccount[]; mcp: ArchiveMcpSettings };
type TokenAction = "issue" | "revoke";

export function ArchiveConnectionSettings({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [selection, setSelection] = useState<Selection | null>(null);
  const [setup, setSetup] = useState<ArchiveMcpSetup | null>(null);
  const [reload, setReload] = useState(0);
  const [failed, setFailed] = useState(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState<TokenAction | null>(null);
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  useEffect(() => {
    const request = new AbortController();
    setFailed(false);
    void Promise.all([loadAccounts(grant, request.signal), loadArchiveSettings(grant, request.signal)])
      .then(([accounts, mcp]) => {
        if (!request.signal.aborted) setSettings({ accounts, mcp });
      }).catch((failure: unknown) => {
        if (request.signal.aborted) return;
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setFailed(true);
      });
    return () => request.abort();
  }, [grant, lock, reload]);

  function updateSettings(update: (previous: ArchiveMcpSettings) => ArchiveMcpSettings) {
    setSettings(current => current && { ...current, mcp: update(current.mcp) });
  }

  async function changeSettings(operation: (signal: AbortSignal) => Promise<void>, message: string) {
    if (pending.current) return;
    const request = pending.current = new AbortController();
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await operation(request.signal);
    } catch (failure: unknown) {
      if (request.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(message);
    } finally {
      pending.current = null;
      if (!request.signal.aborted) setBusy(false);
    }
  }

  function changeToken(action: TokenAction) {
    void changeSettings(async signal => {
      let issued: ArchiveMcpSetup | null = null;
      if (action === "issue") issued = await issueArchiveToken(grant, signal);
      else await revokeArchiveToken(grant, signal);
      if (signal.aborted) return;
      setSetup(issued);
      setConfirm(null);
      updateSettings(previous => ({ ...previous, has_token: issued !== null }));
      setNotice(issued ? "API token issued." : "API token revoked.");
    }, "Could not update the API token.");
  }

  function updateDefault(enabled: boolean) {
    void changeSettings(async signal => {
      const saved = await setDefaultSource(grant, enabled, signal);
      if (signal.aborted) return;
      updateSettings(previous => ({ ...previous, default_enabled: saved }));
      setNotice(saved ? "Default enabled." : "Default disabled.");
    }, "Could not update Default.");
  }

  function saved(source: ArchiveSource) {
    updateSettings(previous => ({ ...previous,
      sources: [...previous.sources.filter(item => item.id !== source.id), source]
        .sort((first, second) => first.name.localeCompare(second.name)),
    }));
    setSelection({ kind: "edit", source });
    setNotice("Data source saved.");
  }

  const topicSources = settings?.mcp.default_enabled
    ? [{ id: settings.mcp.default_source_id, name: "Default" }, ...settings.mcp.sources]
    : settings?.mcp.sources;
  return <><section className="account-settings local-reader-settings">
    <header className="local-reader-heading">
      <div><h2>MCP</h2><p>Connect a local MCP client to the data sources you select.</p></div>
    </header>
    {failed && <p className="error" role="alert">Could not load MCP settings.{" "}
      <button type="button" className="quiet" onClick={() => setReload(value => value + 1)}>Retry</button></p>}
    {!settings && !failed && <p role="status">Loading MCP settings…</p>}
    {settings && <>
      <label>MCP endpoint <input readOnly value={settings.mcp.endpoint} onFocus={event => event.currentTarget.select()} /></label>
      <fieldset disabled={busy}>
        <legend>API tokens</legend>
        {!confirm && <div className="settings-form">
          {settings.mcp.has_token ? <>
            <button type="button" onClick={() => setConfirm("issue")}>Replace API token</button>
            <button type="button" className="quiet" onClick={() => setConfirm("revoke")}>Revoke API token</button>
          </> : <button type="button" onClick={() => changeToken("issue")}>Issue API token</button>}
        </div>}
        {confirm && <div className="settings-form">
          <p>The current token will stop working.</p>
          <button type="button" onClick={() => changeToken(confirm)}>{confirm === "issue" ? "Replace token" : "Revoke token"}</button>
          <button type="button" className="quiet" onClick={() => setConfirm(null)}>Cancel</button>
        </div>}
        {setup && <div className="settings-form">
          <p>Copy this API token now. It is shown once.</p>
          <label>API token <input readOnly value={setup.token} autoComplete="off" spellCheck={false}
            onFocus={event => event.currentTarget.select()} /></label>
          <button type="button" className="quiet" onClick={() => setSetup(null)}>Done</button>
        </div>}
      </fieldset>
      <details>
        <summary>Client configuration</summary>
        <p>Use an MCP 2026-07-28 client with Streamable HTTP. Pass the API token in the Authorization header.</p>
        <label>MCP configuration
          <textarea readOnly rows={11} value={JSON.stringify({
            mcpServers: {
              "televault-archive": {
                type: "http",
                url: settings.mcp.endpoint,
                headers: { Authorization: "Bearer <your API token>" },
              },
            },
          }, null, 2)} onFocus={event => event.currentTarget.select()} />
        </label>
      </details>
      <header className="local-reader-heading">
        <h3>Named data sources</h3>
        <button type="button" onClick={() => { setNotice(""); setSelection({ kind: "new" }); }}>Add data source</button>
      </header>
      <label className="local-reader-check">
        <input type="checkbox" disabled={busy} checked={settings.mcp.default_enabled}
          onChange={event => updateDefault(event.target.checked)} /> Enable Default
      </label>
      <p>Default shares every chat in your archive, including chats added later.</p>
      <div className="local-reader-layout">
        <ul className="local-reader-list" aria-label="Custom data sources">
          {settings.mcp.sources.map(source => <li key={source.id}>
            <button type="button" className="quiet" aria-pressed={selection?.kind === "edit" && selection.source.id === source.id}
              onClick={() => { setNotice(""); setSelection({ kind: "edit", source }); }}>{source.name}</button>
          </li>)}
        </ul>
        {selection && <SourceEditor key={selection.kind === "new" ? "new" : `${selection.source.id}:${selection.source.revision}`}
          grant={grant} lock={lock} accounts={settings.accounts}
          source={selection.kind === "edit" ? selection.source : null} saved={saved}
          reload={() => { setSelection(null); setReload(value => value + 1); }} />}
      </div>
    </>}
    {notice && <p role="status">{notice}</p>}
    {error && <p className="error" role="alert">{error}</p>}
  </section>
  {topicSources && <ArchiveTopicSettings grant={grant} lock={lock} connections={topicSources} />}
  </>;
}

function SourceEditor({ grant, lock, accounts, source, saved, reload }: {
  grant: BrowserGrant; lock: () => void; accounts: ReaderAccount[]; source: ArchiveSource | null;
  saved: (source: ArchiveSource) => void; reload: () => void;
}) {
  const [name, setName] = useState(source?.name ?? "");
  const [chats, setChats] = useState(source?.chats ?? []);
  const [account, setAccount] = useState<ReaderAccount | null>(accounts[0] ?? null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const pending = useRef<AbortController | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending.current) return;
    const request = pending.current = new AbortController();
    setBusy(true);
    setError("");
    try {
      const updated = await saveArchiveSource(grant, source, name, chats, request.signal);
      if (!request.signal.aborted) saved(updated);
    } catch (failure: unknown) {
      if (request.signal.aborted) return;
      const status = failure instanceof HttpError ? failure.status : null;
      if (status === 401) lock();
      else if (status === 409) setError("The name is in use, the source changed, or the source limit was reached.");
      else if (status === 404) setError("An account, chat or data source is unavailable.");
      else if (status === 400) setError("Enter a custom name other than Default and select up to 200 chats.");
      else setError("Could not save the data source.");
    } finally {
      pending.current = null;
      if (!request.signal.aborted) setBusy(false);
    }
  }

  function toggle(target: ArchiveSourceChat) {
    setChats(previous => previous.some(item => item.account === target.account && item.chat === target.chat)
      ? previous.filter(item => item.account !== target.account || item.chat !== target.chat)
      : [...previous, target]);
  }

  return <form className="local-reader-editor" onSubmit={save}>
    <h3>{source ? source.name : "New data source"}</h3>
    <fieldset disabled={busy}>
      <div className="settings-form">
        <label>Data source name <input required maxLength={64} value={name} onChange={event => setName(event.target.value)} /></label>
        {account && <label>Telegram account
          <select value={account.id} onChange={event => setAccount(accounts.find(item => String(item.id) === event.target.value) ?? null)}>
            {accounts.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
          </select>
        </label>}
      </div>
      {account && <ChatPicker key={account.id} grant={grant} account={account.id} lock={lock}
        selected={chats.filter(item => item.account === account.id).map(item => item.chat)}
        toggle={chat => toggle({ account: account.id, chat })} />}
      <p>{chats.length} chats selected across accounts.</p>
      <button type="submit">{busy ? "Saving…" : source ? "Save data source" : "Create data source"}</button>
    </fieldset>
    {error && <p className="error" role="alert">{error}{" "}
      <button type="button" className="quiet" onClick={reload}>Reload sources</button></p>}
  </form>;
}
