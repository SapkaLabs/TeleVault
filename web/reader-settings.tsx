import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEventHandler, type ReactNode } from "react";
import { activateModal, cancelModal, handleModalKeys } from "./viewer-keys";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant } from "./protocol";
import { loadPreferences, loadSqliteRuntime, loadStorage, savePreference, statisticsRefreshMinutes, theme, writeReaderPersonalSetting,
  type Preferences, type SqliteRuntime, type StatisticsPreference, type Storage } from "./reader-api";
import { formattedBytes } from "./format-bytes";

export function ReaderSettingsDialog({ title, close, trigger, children, onKeyDown }: {
  title: string; close: () => void; trigger: HTMLButtonElement | null; children: ReactNode;
  onKeyDown?: KeyboardEventHandler<HTMLDialogElement>;
}) {
  const frame = useRef<HTMLDialogElement>(null);
  const closer = useRef<HTMLButtonElement>(null);
  const headingId = useId();
  useLayoutEffect(() => {
    const dialog = frame.current;
    const button = closer.current;
    if (dialog && button) return activateModal(dialog, button, trigger);
  }, [trigger]);
  return <dialog className="chat-export-dialog reader-settings-dialog" ref={frame} aria-labelledby={headingId} onKeyDown={event => {
    onKeyDown?.(event);
    handleModalKeys(event);
  }}
    onCancel={event => cancelModal(event, close)}>
    <header><h2 id={headingId}>{title}</h2><button ref={closer} className="quiet" type="button" onClick={close}>Close</button></header>
    {children}
  </dialog>;
}

export function ThemeControl({ grant, preferences, onPreference, lock }: {
  grant: BrowserGrant; preferences: Preferences | null; onPreference: (value: Preferences) => void; lock: () => void;
}) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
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



  return <div className="theme-control">
    <label>Theme <select value={preferences?.theme ?? "system"} disabled={saving || !preferences}
      onChange={event => void changeTheme(theme.parse(event.currentTarget.value))}>
      <option value="system">System</option>
      <option value="light">Light</option>
      <option value="dark">Dark</option>
    </select></label>
    {error && <p className="error" role="alert">{error}</p>}
  </div>;
}


export function ArchiveStorage({ grant, sequence, lock, statistics, onStatisticsPreference }: {
  grant: BrowserGrant; sequence?: number; lock: () => void; statistics: StatisticsPreference;
  onStatisticsPreference: (value: Partial<StatisticsPreference>) => void;
}) {
  const { dateTime } = useDisplayTime();
  const [storage, setStorage] = useState<Storage | null>(null);
  const [storageError, setStorageError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    void loadStorage(grant, controller.signal, true).then(result => {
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
  const [preferenceSaving, setPreferenceSaving] = useState(false);
  const [preferenceError, setPreferenceError] = useState(false);

  async function changeStatisticsPreference(value: Partial<StatisticsPreference>) {
    setPreferenceError(false);
    setPreferenceSaving(true);
    try {
      await writeReaderPersonalSetting(grant, { kind: "statistics-preference", value });
      onStatisticsPreference(value);
    } catch (failure: unknown) {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setPreferenceError(true);
    } finally { setPreferenceSaving(false); }
  }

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


  return <section className="account-settings reader-options" aria-label="Storage">
    <h1>Archive storage</h1>
    {storageError && <p role="alert">{storageError}</p>}
    {storage ? <>
      {storage.folder !== null && <p>Data folder <code>{storage.folder}</code></p>}
      <p>{storage.free_bytes === null ? "Archive drive unavailable" : `${(storage.free_bytes / 2 ** 30).toFixed(1)} GiB free`}</p>
      {storage.low_space && <p role="status">Storage pressure. Original downloads may wait for free space.</p>}
      {storage.folder !== null && <>
        <p>SQLite database and journal {storage.database_bytes == null ? "Unknown" : formattedBytes(storage.database_bytes)}</p>
        <p>Verified media {storage.verified_media_bytes == null ? "Unknown" : formattedBytes(storage.verified_media_bytes)}</p>
        {storage.details_sampled_at && <p className="note">Storage totals sampled {dateTime(Date.parse(storage.details_sampled_at) / 1000)}</p>}
        <p>To move your data, exit TeleVault, move the entire folder, then start TeleVault with <code>--data-dir</code> and its new path.</p>
      </>}
      <p>TeleVault version {storage.version}</p>
    </> : !storageError && <p role="status">Checking archive storage…</p>}
    <div className="reader-options">
      <label><input type="checkbox" checked={statistics.hide_menu} disabled={preferenceSaving}
        onChange={event => void changeStatisticsPreference({ hide_menu: event.currentTarget.checked })} /> Hide statistics in Viewer menus</label>
      <label>Refresh an open Statistics page <select value={statistics.refresh_minutes} disabled={preferenceSaving} onChange={event => {
        const minutes = statisticsRefreshMinutes.safeParse(Number(event.currentTarget.value));
        if (minutes.success) void changeStatisticsPreference({ refresh_minutes: minutes.data });
      }}>
        <option value={0}>After capture or manually</option>
        <option value={5}>Every 5 minutes</option>
        <option value={15}>Every 15 minutes</option>
        <option value={30}>Every 30 minutes</option>
      </select></label>
      {preferenceError && <p className="error" role="alert">Could not save the statistics preference.</p>}
    </div>
    {storage?.folder != null && <details onToggle={event => setShowRuntime(event.currentTarget.open)}>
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
    </details>}
  </section>;
}
