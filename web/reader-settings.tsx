import { useEffect, useState } from "react";
import { HttpError, type BrowserGrant } from "./protocol";
import { loadPreferences, loadSqliteRuntime, loadStorage, savePreference, theme, type Preferences, type SqliteRuntime, type Storage } from "./reader-api";
import { TelegramSettings } from "./telegram-settings";

export function ReaderSettings({ grant, sequence, preferences, onPreference, lock, discover }: {
  grant: BrowserGrant; sequence?: number; preferences: Preferences | null; onPreference: (value: Preferences) => void;
  lock: () => void; discover: () => void;
}) {
  const [storage, setStorage] = useState<Storage | null>(null);
  const [error, setError] = useState("");
  const [storageError, setStorageError] = useState("");
  const [saving, setSaving] = useState(false);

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

  async function changeTheme(value: Preferences["theme"]) {
    if (!preferences) return;
    setSaving(true);
    setError("");
    try {
      onPreference(await savePreference(grant, { kind: "theme", theme: value, expected_revision: preferences.theme_revision }));
    } catch (failure) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else if (failure instanceof HttpError && failure.status === 409) {
        const updated = await loadPreferences(grant).catch(() => null);
        if (updated) onPreference(updated);
        setError("Appearance changed in another tab. Choose the theme again to apply it here.");
      } else setError("Could not save appearance.");
    } finally {
      setSaving(false);
    }
  }

  return <div className="reader-settings">
    <section className="account-settings reader-options" aria-label="Settings">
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
      <div className="settings-section">
        <h2>Appearance</h2>
        <label className="chat-search">Theme <select value={preferences?.theme ?? "system"} disabled={saving || !preferences}
          onChange={event => void changeTheme(theme.parse(event.currentTarget.value))}>
          <option value="system">System (default)</option>
          <option value="light">Light</option>
          <option value="dark">Dark</option>
        </select></label>
        {error && <p className="error" role="alert">{error}</p>}
      </div>
    </section>
    <TelegramSettings grant={grant} cursor={sequence} lock={lock} />
  </div>;
}
