import { useEffect, useState } from "react";
import { z } from "zod/mini";
import { auth, chatView, HttpError, request, setSelection, type BrowserGrant, type Chat } from "./protocol";
import { loadSetup, type TelegramAccount } from "./telegram";

const revisions = z.object({ desired: z.int(), applied: z.int() });
const catalog = z.object({ revisions, chats: z.array(chatView), next: z.nullable(z.int()) });
const pageResult = z.object({ more: z.boolean() });
const discoveryFailure = z.object({
  problem: z.enum([
    "session_unavailable", "session_expired", "session_storage", "rate_limited", "transport",
    "rpc_rejected", "client_failure", "unexpected_reply", "cursor_unavailable", "catalog_write",
  ]),
  rpc_code: z.nullable(z.int()),
  retry_after_seconds: z.nullable(z.int()),
});

function discoveryMessage(failure: z.infer<typeof discoveryFailure>): string {
  switch (failure.problem) {
    case "session_expired": return "Telegram says this session has expired. Reconnect the account in Settings.";
    case "session_unavailable": return "TeleVault could not open this account’s saved Telegram session. Check the diagnostics log.";
    case "session_storage": return "TeleVault could not save the Telegram session. Check access to the data folder and available space.";
    case "rate_limited": return failure.retry_after_seconds === null
      ? "Telegram is limiting chat requests. Try again later."
      : `Telegram is limiting chat requests. Try again in ${failure.retry_after_seconds} seconds.`;
    case "transport": return "The connection to Telegram failed while finding chats. Check the connection and try again.";
    case "cursor_unavailable": return "Telegram did not provide a usable position for the next page. Chats already saved are shown below.";
    case "catalog_write": return "TeleVault received chats but could not save them to the local catalog. Check the diagnostics log.";
    case "unexpected_reply": return "Telegram returned an unexpected chat list response. Check the diagnostics log.";
    case "rpc_rejected": return `Telegram rejected the chat list request (RPC ${failure.rpc_code ?? "unknown"}). Check the diagnostics log.`;
    case "client_failure": return "The Telegram client could not read the chat list. Check the diagnostics log.";
  }
}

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

export function Discovery({ grant, sequence, lock, initialAccount }: {
  grant: BrowserGrant; sequence: number | undefined; lock: () => void; initialAccount: Chat["account"] | null;
}) {
  const [accounts, setAccounts] = useState<TelegramAccount[]>([]);
  const [account, setAccount] = useState<Chat["account"] | null>(initialAccount);
  const [view, setView] = useState<Catalog | null>(null);
  const [after, setAfter] = useState(0);
  const [search, setSearch] = useState("");
  const [more, setMore] = useState(false);
  const [discoveryStatus, setDiscoveryStatus] = useState("");
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const [reload, setReload] = useState(0);

  type Edit = { chat: Chat["chat"]; name: string; selected: boolean };
  type Draft = { expected: number; edits: Edit[]; conflict: boolean };
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [saving, setSaving] = useState(false);
  const draft = account === null ? undefined : drafts[account];

  function edit(item: Chat) {
    if (!view) return;
    const revision = view.revisions.desired;
    setDrafts(current => {
      const base = current[item.account] ?? { expected: revision, edits: [], conflict: false };
      const prior = base.edits.find(change => change.chat === item.chat);
      const edits = base.edits.filter(change => change.chat !== item.chat);
      if (!prior) edits.push({ chat: item.chat, name: item.name, selected: !item.selected });
      return { ...current, [item.account]: edits.length ? { ...base, edits } : { expected: revision, edits, conflict: false } };
    });
  }

  function discard() {
    if (account === null) return;
    setDrafts(current => {
      const next = { ...current };
      delete next[account];
      return next;
    });
    setError("");
  }

  async function save(reapply: boolean) {
    if (account === null || !draft?.edits.length) return;
    setError("");
    setSaving(true);
    try {
      const expected = reapply ? (await loadCatalog(grant, account, 0, "")).revisions.desired : draft.expected;
      await request(`/api/v1/telegram/accounts/${account}/selection`, {
        method: "PUT", headers: { ...auth(grant), "Content-Type": "application/json" },
        body: JSON.stringify({ expected_revision: expected, edits: draft.edits.map(({ chat, selected }) => ({ chat, selected })) }),
      });
      discard();
      setReload(value => value + 1);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409) {
        setDrafts(current => ({ ...current, [account]: { ...draft, conflict: true } }));
        setError("Selection changed in another tab. Your draft is still available.");
        setReload(value => value + 1);
      } else setError("Could not save your selection. Your draft is still available.");
    } finally {
      setSaving(false);
    }
  }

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
    setDiscoveryStatus("");
    try {
      const response = await request(`/api/v1/telegram/accounts/${account}/discovery`, {
        method: "POST", headers: { ...auth(grant), "Content-Type": "application/json" },
        body: JSON.stringify({ restart }),
      });
      const result = pageResult.parse(await response.json());
      setMore(result.more);
      setDiscoveryStatus(result.more ? "Chat list updated. More chats are available from Telegram." : "Chat list updated.");
      if (restart) setAfter(0);
      setReload(value => value + 1);
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) {
        lock();
        return;
      }
      if (failure instanceof HttpError && failure.status === 409) {
        setError("The account changed or is busy. Check its connection and try again.");
        return;
      }
      const body: unknown = failure instanceof HttpError && failure.status === 503
        ? await failure.response?.json().catch(() => null) : null;
      const detail = discoveryFailure.safeParse(body);
      if (detail.success && detail.data.problem === "cursor_unavailable") {
        setMore(false);
        if (restart) setAfter(0);
        setReload(value => value + 1);
      }
      setError(detail.success ? discoveryMessage(detail.data) : "Could not refresh chats. Check the TeleVault diagnostics log.");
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
        <select value={account ?? ""} disabled={loading || saving} onChange={event => {
          const next = accounts.find(item => String(item.id) === event.currentTarget.value)?.id ?? null;
          if (next === account) return;
          setAccount(next);
          setView(null); setAfter(0); setMore(false); setError(""); setDiscoveryStatus("");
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
    {loading && <p role="status">Requesting chats from Telegram…</p>}
    {discoveryStatus && <p role="status">{discoveryStatus}</p>}
    {view && <>
      <p className="policy-status" role="status">
        Desired {view.revisions.desired} · Applied {view.revisions.applied}
        {view.revisions.desired !== view.revisions.applied && " · Applying"}
      </p>
      {Boolean(draft?.edits.length) && draft && <div className="draft-review" aria-label="Selection draft">
        <p role="status">{draft.edits.length} unsaved {draft.edits.length === 1 ? "change" : "changes"}</p>
        <details>
          <summary>Review draft</summary>
          <ul>{draft.edits.map(change => <li key={change.chat}>
            {change.selected ? "Select " : "Stop capturing "}{change.name}
          </li>)}</ul>
        </details>
        <div className="account-actions">
          {draft.conflict ? <button className="primary" disabled={saving} onClick={() => void save(true)}>Reapply selection</button>
            : <button className="primary" disabled={saving} onClick={() => void save(false)}>Save selection</button>}
          <button className="quiet" disabled={saving} onClick={discard}>Discard draft</button>
        </div>
      </div>}
      <ul className="work-list discovery-list">
        {view.chats.map(item => <li key={`${item.account}:${item.chat}`}>
          <div>
            <h2>{item.name}</h2>
            <p>{item.account_name} · {item.peer_kind ?? "Chat"} · Chat {item.chat}</p>
          </div>
          <button className="quiet" disabled={saving || draft?.conflict || (draft?.edits.length === 256 && !draft.edits.some(change => change.chat === item.chat))}
            aria-pressed={draft?.edits.some(change => change.chat === item.chat) ?? false} onClick={() => edit(item)}>
            {draft?.edits.some(change => change.chat === item.chat) ? "Undo draft change"
              : item.selected ? "Stop capturing this chat" : "Select for capture"}
          </button>
        </li>)}
      </ul>
      {view.chats.length === 0 && <p>No discovered chats match.</p>}
      {after > 0 && <button className="quiet" onClick={() => setAfter(0)}>First page</button>}
      {view.next !== null && <button className="quiet" onClick={() => setAfter(view.next ?? 0)}>More saved chats</button>}
    </>}
  </section>;
}
