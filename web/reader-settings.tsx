import { useEffect, useState } from "react";
import { HttpError, type BrowserGrant } from "./protocol";
import { loadSqliteRuntime, loadStorage, type SqliteRuntime, type Storage } from "./reader-api";
import { TelegramSettings } from "./telegram-settings";

export function ReaderSettings({ grant, sequence, lock, discover }: {
  grant: BrowserGrant; sequence?: number;
  lock: () => void; discover: () => void;
}) {
  const [storage, setStorage] = useState<Storage | null>(null);
  const [storageError, setStorageError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    void loadStorage(grant, controller.signal).then(result => {
      if (!controller.signal.aborted) setStorage(result);
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setStorageError("Could not read local storage status.");
    });
    return () => controller.abort();
  }, [grant, lock, sequence]);

  const [showRuntime, setShowRuntime] = useState(false);
  const [runtime, setRuntime] = useState<SqliteRuntime | null>(null);
  const [runtimeError, setRuntimeError] = useState(false);

  useEffect(() => {
    if (!showRuntime) return;
    const controller = new AbortController();
    setRuntimeError(false);
    void loadSqliteRuntime(grant, controller.signal).then(result => {
      if (!controller.signal.aborted) setRuntime(result);
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setRuntimeError(true);
    });
    return () => controller.abort();
  }, [grant, lock, showRuntime]);

  return <div className="reader-settings">
    <section className="account-settings" aria-label="Settings">
      <h1>Settings</h1>
      <div className="settings-section">
        <h2>Capture and storage</h2>
        <button className="quiet" onClick={discover}>Review chat selection</button>
        {storageError && <p role="alert">{storageError}</p>}
        {storage ? <>
          <p>Data folder <code>{storage.folder}</code></p>
          <p>{storage.free_bytes === null ? "Archive drive unavailable" : `${(storage.free_bytes / 2 ** 30).toFixed(1)} GiB free`}</p>
          {storage.low_space && <p role="status">Storage pressure. Original downloads may wait for free space.</p>}
          <p>To move your data, exit TeleVault, move the entire folder, then start TeleVault with <code>--data-dir</code> and its new path.</p>
          <p>TeleVault version {storage.version}</p>
        </> : !storageError && <p role="status">Checking archive storage…</p>}
        <details onToggle={event => setShowRuntime(event.currentTarget.open)}>
          <summary>SQLite runtime</summary>
          {runtimeError && <p role="alert">Could not read SQLite runtime settings.</p>}
          {showRuntime && !runtime && !runtimeError && <p role="status">Checking SQLite…</p>}
          {runtime && !runtimeError && <>
            <p>{`SQLite ${runtime.version}`}</p>
            <p>{`Journal mode ${runtime.journal_mode.toUpperCase()}`}</p>
            <p>{`Synchronous ${["OFF", "NORMAL", "FULL", "EXTRA"][runtime.synchronous] ?? "unknown"}`}</p>
            <p>{`Foreign keys ${runtime.foreign_keys ? "enabled" : "disabled"}`}</p>
            <p>{`FTS5 ${runtime.fts5 ? "available" : "unavailable"}`}</p>
            <ul aria-label="SQLite compile options">
              {runtime.compile_options.map(option => <li key={option}><code>{option}</code></li>)}
            </ul>
          </>}
        </details>
      </div>
    </section>
    <TelegramSettings grant={grant} cursor={sequence} lock={lock} />
  </div>;
}
