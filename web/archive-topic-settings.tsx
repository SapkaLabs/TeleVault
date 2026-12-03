import { useEffect, useRef, useState, type FormEvent } from "react";
import { type ArchiveConnection } from "./archive-connections-api";
import {
  createArchiveTopic, forgetArchiveTopic, loadArchiveTopics, parseDeliveredAnswer, recordDeliveredAnswer, type ArchiveTopic,
} from "./archive-topics-api";
import { HttpError, type BrowserGrant } from "./protocol";

type Selection = { kind: "new" } | { kind: "topic"; topic: ArchiveTopic };
type TopicAction = "create" | "record" | "forget";

const actionErrors: Record<TopicAction, string> = {
  create: "Could not create the topic.",
  record: "Could not record the delivered answer.",
  forget: "Could not forget the topic.",
};

export function ArchiveTopicSettings({ grant, lock, connections }: {
  grant: BrowserGrant; lock: () => void; connections: ArchiveConnection[];
}) {
  const [topics, setTopics] = useState<ArchiveTopic[] | null>(null);
  const [selection, setSelection] = useState<Selection | null>(null);
  const [loadError, setLoadError] = useState(false);
  const [reload, setReload] = useState(0);
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const load = new AbortController();
    setLoadError(false);
    void loadArchiveTopics(grant, load.signal).then(saved => {
      if (!load.signal.aborted) setTopics(saved);
    }).catch((failure: unknown) => {
      if (load.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setLoadError(true);
    });
    return () => load.abort();
  }, [grant, lock, reload]);

  function created(topic: ArchiveTopic) {
    setTopics(current => current && [...current, topic].sort((first, second) => first.name.localeCompare(second.name)));
    setSelection({ kind: "topic", topic });
    setNotice("Topic created.");
  }

  function forgotten(topic: ArchiveTopic) {
    setTopics(current => current && current.filter(item => item.id !== topic.id));
    setSelection(null);
    setNotice("Topic forgotten.");
  }

  const activeConnections = connections.filter(connection => connection.active);
  return <section className="account-settings local-reader-settings">
    <header className="local-reader-heading">
      <div><h2>Tracked topics</h2><p>Keep a private comparison point for answers you choose to track.</p></div>
      <button type="button" disabled={!topics || activeConnections.length === 0}
        onClick={() => { setNotice(""); setSelection({ kind: "new" }); }}>Track topic</button>
    </header>
    {loadError && <p className="error" role="alert">Could not load tracked topics.{" "}
      <button type="button" className="quiet" onClick={() => setReload(value => value + 1)}>Retry</button></p>}
    {!topics && !loadError && <p role="status">Loading tracked topics…</p>}
    {notice && <p role="status">{notice}</p>}
    {topics?.length === 0 && activeConnections.length === 0 && <p>Create an archive connection to track a topic.</p>}
    {topics && <div className="local-reader-layout">
      <ul className="local-reader-list" aria-label="Tracked topics">
        {topics.map(topic => <li key={topic.id}>
          <button type="button" className="quiet"
            aria-pressed={selection?.kind === "topic" && selection.topic.id === topic.id}
            onClick={() => { setNotice(""); setSelection({ kind: "topic", topic }); }}>{topic.name}</button>
        </li>)}
      </ul>
      {selection && <TopicEditor key={selection.kind === "topic" ? selection.topic.id : selection.kind}
        selection={selection} grant={grant} lock={lock} connections={activeConnections} created={created}
        recorded={() => setNotice("Delivered answer recorded.")} forgotten={forgotten} />}
    </div>}
  </section>;
}

function TopicEditor({ selection, grant, lock, connections, created, recorded, forgotten }: {
  selection: Selection; grant: BrowserGrant; lock: () => void; connections: ArchiveConnection[];
  created: (topic: ArchiveTopic) => void; recorded: () => void; forgotten: (topic: ArchiveTopic) => void;
}) {
  const [name, setName] = useState("");
  const [selected, setSelected] = useState<string[]>([]);
  const [payload, setPayload] = useState("");
  const [confirmForget, setConfirmForget] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const pending = useRef<AbortController | null>(null);
  const receipt = useRef<{ payload: string; id: string } | null>(null);
  useEffect(() => () => pending.current?.abort(), []);

  async function submit(action: TopicAction, change: (signal: AbortSignal) => Promise<void>) {
    if (pending.current) return;
    const operation = pending.current = new AbortController();
    setBusy(true);
    setError("");
    try {
      await change(operation.signal);
    } catch (failure: unknown) {
      if (operation.signal.aborted) return;
      const status = failure instanceof HttpError ? failure.status : null;
      if (status === 401) lock();
      else if (action === "record" && (status === 400 || status === 409))
        setError("Check the recording format or ask the assistant to resume the topic for a new checkpoint.");
      else if (status === 404) setError("A topic, connection, or supporting archive reference is unavailable.");
      else if (action === "create" && status === 409) setError("The maximum number of tracked topics has been reached.");
      else setError(actionErrors[action]);
    } finally {
      pending.current = null;
      if (!operation.signal.aborted) setBusy(false);
    }
  }

  function track(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    void submit("create", async signal => {
      const saved = await createArchiveTopic(grant, name, selected, signal);
      if (!signal.aborted) created(saved);
    });
  }

  function record(event: FormEvent<HTMLFormElement>, topic: ArchiveTopic) {
    event.preventDefault();
    let sources;
    try {
      sources = parseDeliveredAnswer(payload);
    } catch {
      setError("Paste the sources JSON provided for the delivered answer.");
      return;
    }
    const confirmation = receipt.current?.payload === payload ? receipt.current.id : crypto.randomUUID();
    receipt.current = { payload, id: confirmation };
    void submit("record", async signal => {
      await recordDeliveredAnswer(grant, topic.id, confirmation, sources, signal);
      if (signal.aborted) return;
      setPayload("");
      receipt.current = null;
      recorded();
    });
  }

  const errorMessage = error && <p className="error" role="alert">{error}</p>;
  if (selection.kind === "new") return <form className="local-reader-editor" onSubmit={track}>
    <h3>Track a topic</h3>
    <fieldset disabled={busy}>
      <label>Topic name <input required maxLength={100} value={name} onChange={event => setName(event.target.value)} /></label>
      <fieldset><legend>Named connections</legend>
        {connections.map(connection => <div key={connection.id}>
          <label><input type="checkbox" checked={selected.includes(connection.id)}
            disabled={selected.length === 8 && !selected.includes(connection.id)}
            onChange={event => {
              const checked = event.target.checked;
              setSelected(current => checked ? [...current, connection.id] : current.filter(id => id !== connection.id));
            }} /> {connection.name}</label>
        </div>)}
      </fieldset>
      <button type="submit" disabled={selected.length === 0}>Create topic</button>
    </fieldset>
    {errorMessage}
  </form>;

  const topic = selection.topic;
  return <form className="local-reader-editor" onSubmit={event => record(event, topic)}>
    <h3>{topic.name}</h3>
    <fieldset disabled={busy}>
      <p>{topic.connections.map(source => connections.find(connection => connection.id === source.id)?.name
        ?? `${source.name} (unavailable)`).join(", ")}</p>
      <div className="settings-form">
        <label>Topic ID <input readOnly value={topic.id} onFocus={event => event.currentTarget.select()} /></label>
      </div>
      <p>Give the assistant this ID and name the connections to use. Ask it to resume the topic, deliver the answer
        and provide the source checkpoints and claims as JSON. Check that the claims match the answer you received before recording.</p>
      <details>
        <summary>Recording format</summary>
        <p>Use a sources array with one checkpoint and claims array per connection. Each claim needs its text and
          evidence array with quoted account, chat, message and observation IDs. Include mediaRevision for attachment evidence.</p>
      </details>
      <div className="settings-form">
        <label>Delivered answer JSON <textarea required rows={6} maxLength={128 * 1024} value={payload}
          onChange={event => setPayload(event.target.value)} spellCheck={false} autoComplete="off" /></label>
      </div>
      <div className="settings-form">
        <button type="submit" disabled={!payload.trim()}>Record delivered answer</button>
        {!confirmForget && <button type="button" className="quiet" onClick={() => setConfirmForget(true)}>Forget topic</button>}
        {confirmForget && <>
          <button type="button" onClick={() => void submit("forget", async signal => {
            await forgetArchiveTopic(grant, topic.id, signal);
            if (!signal.aborted) forgotten(topic);
          })}>Delete comparison record</button>
          <button type="button" className="quiet" onClick={() => setConfirmForget(false)}>Cancel</button>
        </>}
      </div>
    </fieldset>
    {errorMessage}
  </form>;
}
