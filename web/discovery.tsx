import { useEffect, useState } from "react";
import { z } from "zod/mini";
import { auth, chatView, HttpError, request, setSelection, type BrowserGrant, type Chat } from "./protocol";
import { loadSetup, type TelegramAccount } from "./telegram";

const revisions = z.object({ desired: z.int(), applied: z.int() });
const catalog = z.object({ revisions, chats: z.array(chatView), next: z.nullable(z.int()) });
const pageResult = z.object({ more: z.boolean() });
type Catalog = z.infer<typeof catalog>;

async function loadCatalog(grant: BrowserGrant, account: Chat["account"], after: number, search: string, signal?: AbortSignal) {
  const query = new URLSearchParams({ after: String(after), search });
  const response = await request(`/api/v1/telegram/accounts/${account}/policy?${query}`, {
    headers: auth(grant), signal,
  });
  return catalog.parse(await response.json());
}

export function SelectionControl({ grant, item, lock, changed }: {
  grant: BrowserGrant;
  item: Chat;
  lock: () => void;
  changed?: () => void;
}) {
  const [pending, setPending] = useState(false);
  const [draft, setDraft] = useState<{ selected: boolean } | null>(null);
  const [error, setError] = useState("");

  async function save(selected: boolean, revision: number) {
    setPending(true);
    setError("");
    try {
      await setSelection(grant, item, selected, revision);
      setDraft(null);
      changed?.();
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) {
        lock();
      } else if (failure instanceof HttpError && failure.status === 409) {
        setDraft({ selected });
        setError("Selection changed in another tab. Your choice is saved as a draft.");
        changed?.();
      } else {
        setError("Could not save the selection. Try again.");
      }
    } finally {
      setPending(false);
    }
  }

  async function reapply() {
    if (!draft) return;
    try {
      const latest = await loadCatalog(grant, item.account, 0, "");
      await save(draft.selected, latest.revisions.desired);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not check the current selection. Your draft is still available.");
    }
  }

  return <div className="selection-control">
    <button className="primary" disabled={pending || draft !== null}
      onClick={() => void save(!item.selected, item.desired_revision)}>
      {item.selected ? "Stop capturing this chat" : "Select for capture"}
    </button>
    {error && <p className="error" role="alert">{error}</p>}
    {draft && <div className="selection-draft">
      <p>{draft.selected ? "Draft choice: select this chat." : "Draft choice: stop capturing this chat."}</p>
      <button className="quiet" disabled={pending} onClick={() => void reapply()}>Reapply selection</button>
      <button className="quiet" disabled={pending} onClick={() => { setDraft(null); setError(""); }}>Discard draft</button>
    </div>}
  </div>;
}

export function Discovery({ grant, sequence, lock }: {
  grant: BrowserGrant; sequence: number | undefined; lock: () => void;
}) {
  const [accounts, setAccounts] = useState<TelegramAccount[]>([]);
  const [account, setAccount] = useState<Chat["account"] | null>(null);
  const [view, setView] = useState<Catalog | null>(null);
  const [after, setAfter] = useState(0);
  const [search, setSearch] = useState("");
  const [more, setMore] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const [reload, setReload] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    loadSetup(grant, controller.signal).then(setup => {
      if (!controller.signal.aborted) setAccounts(setup.accounts);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted) {
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not load Telegram accounts.");
      }
    });
    return () => controller.abort();
  }, [grant, sequence, lock]);

  useEffect(() => {
    if (account === null) return;
    const controller = new AbortController();
    loadCatalog(grant, account, after, search, controller.signal).then(result => {
      if (!controller.signal.aborted) setView(result);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted) {
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setError("Could not load the saved list of chats.");
      }
    });
    return () => controller.abort();
  }, [grant, account, sequence, search, after, reload, lock]);

  async function discover(restart: boolean) {
    if (account === null) return;
    setLoading(true);
    setError("");
    try {
      const response = await request(`/api/v1/telegram/accounts/${account}/discovery`, {
        method: "POST", headers: { ...auth(grant), "Content-Type": "application/json" },
        body: JSON.stringify({ restart }),
      });
      const result = pageResult.parse(await response.json());
      setMore(result.more);
      if (restart) setAfter(0);
      setReload(value => value + 1);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Telegram could not refresh this account’s chats. Confirm that it is connected and try again.");
    } finally {
      setLoading(false);
    }
  }

  const openAccount = accounts.find(item => item.id === account);
  const canDiscover = openAccount?.phase.kind === "connected" && !openAccount.phase.paused;

  return <section className="account-settings" aria-label="Discover chats">
    <h1>Discover chats</h1>
    <div className="settings-form">
      <label>Telegram account
        <select value={account ?? ""} disabled={loading} onChange={event => {
          setAccount(accounts.find(item => String(item.id) === event.currentTarget.value)?.id ?? null);
          setView(null); setAfter(0); setMore(false); setError("");
        }}>
          <option value="">Choose an account</option>
          {accounts.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select>
      </label>
      <button className="primary" disabled={!canDiscover || loading} onClick={() => void discover(true)}>Find chats</button>
      {more && <button className="quiet" disabled={!canDiscover || loading} onClick={() => void discover(false)}>Load more from Telegram</button>}
    </div>
    {account !== null && <label className="chat-search">Find by name<input value={search} maxLength={96}
      onChange={event => { setAfter(0); setSearch(event.currentTarget.value); }} /></label>}
    {error && <p className="error" role="alert">{error}</p>}
    {loading && <p role="status">Finding chats…</p>}
    {view && <>
      <p className="policy-status" role="status">
        Desired {view.revisions.desired} · Applied {view.revisions.applied}
        {view.revisions.desired !== view.revisions.applied && " · Applying"}
      </p>
      <ul className="work-list discovery-list">
        {view.chats.map(item => <li key={`${item.account}:${item.chat}`}>
          <div>
            <h2>{item.name}</h2>
            <p>{item.account_name} · {item.peer_kind ?? "Chat"} · Chat {item.chat}</p>
          </div>
          <SelectionControl grant={grant} item={item} lock={lock} changed={() => setReload(value => value + 1)} />
        </li>)}
      </ul>
      {view.chats.length === 0 && <p>No discovered chats match.</p>}
      {after > 0 && <button className="quiet" onClick={() => setAfter(0)}>First page</button>}
      {view.next !== null && <button className="quiet" onClick={() => setAfter(view.next ?? 0)}>More saved chats</button>}
    </>}
  </section>;
}
