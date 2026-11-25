import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ArchiveSearch } from "./archive-search";
import { Conversation } from "./conversation";
import { Discovery } from "./discovery";
import { useMediaClient } from "./media";
import { chatId, HttpError, followChanges, loadSnapshot, ReplayReset, revoke, type BrowserGrant, type ChatScope, type ReplayCursor } from "./protocol";
import { loadChatGroups, loadDashboard, loadNotifications, loadPreferences, loadRoster, loadStatisticsPreference, loadWallpaper, mediaCategory, writeReaderPersonalSetting,
  type Anchor, type ChatGroups, type DashboardSample, type Hit, type Preferences, type Roster, type RosterCursor,
  type StatisticsPreference, type StatisticsRefreshMinutes, type Wallpaper } from "./reader-api";
import { AdministratorProfile } from "./administrator-profile";
import { ArchiveStorage, ReaderSettingsDialog, ThemeControl } from "./reader-settings";
import { TelegramSettings } from "./telegram-settings";
import { AccountIdentity, CaptureStatus, Dashboard, Follow, type Navigate } from "./dashboard";
import { changeFeedPath, changedMessagesPath, dashboardPath, messageInTopic, readerNavigation, readRoute, recordingPath, sharedMediaPath, tagSearchPath, viewerPath, viewerSearchPath, type ChatFolder } from "./reader-route";
import { readerEntries, restoreReaderFocus } from "./reader-history";
import { type TagSearch } from "./search-tag";
import { PaneResize } from "./pane-resize";
import { fitPanes, overlayDetailsWidth, paneLimits, readPaneWidths, savePaneWidths, type ViewerPane } from "./pane-widths";
import { DisplayTimeProvider, useDisplayTime } from "./display-time";
import { peerKind } from "./timeline-groups";
import { ChangedMessageMenuLinks, ChangedMessages } from "./changed-messages";
import { ActionMenu, MenuCommand } from "./action-menu";
import { ArchiveStatistics } from "./archive-statistics";
import { ArchiveAudio } from "./archive-audio";
import { ArchiveChanges } from "./archive-changes";
import { ChatExportDialog } from "./chat-export";
import { plainWallpaper, WallpaperSettings } from "./reader-wallpaper";
import { browserNotificationService, readerNotifications, requestReaderNotifications } from "./reader-notifications";
import { appendChatRoster, refreshChatRoster } from "./chat-roster";
import { readerRequests } from "./reader-requests";
import { rememberDeletedExpansion, type DeletedMessageExpansions } from "./deleted-message-expansion";
import { type GalleryPosition } from "./shared-media";

type Connection = "Connecting" | "Connected" | "Reconnecting" | "Refresh needed";

function isLocked(error: unknown) { return error instanceof HttpError && error.status === 401; }

type EntryPosition = { focus: string | undefined; scroll: number; chats: number; rosterDepth: number; gallery?: GalleryPosition;
  anchor?: { chat: ChatScope["chat"]; message: number; offset: number } };
type ChangeFeedView = { chat: ChatScope["chat"] | null; folder: ChatFolder };

function useNavigation() {
  const [navigation] = useState(() => readerNavigation(location, history));
  const [entries] = useState(() => readerEntries<EntryPosition>(history));
  const returning = useRef(false);
  const [destination, setDestination] = useState<{ route: ReturnType<typeof readRoute>; position?: EntryPosition; focus?: string }>(
    () => ({ route: navigation.current() }));

  const remember = useCallback(() => {
    const body = document.querySelector(".workspace-body, .reader-body");
    const chats = document.querySelector(".chat-roster");
    const trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const focus = trigger?.dataset.routeFocus
      ?? trigger?.closest(".action-menu")?.querySelector<HTMLElement>("button[data-route-focus]")?.dataset.routeFocus;
    const position: EntryPosition = { focus, scroll: body?.scrollTop ?? 0, chats: chats?.scrollTop ?? 0,
      rosterDepth: chats?.querySelectorAll("[data-roster-chat]").length ?? 0 };
    const gallery = document.querySelector<HTMLElement>("[data-gallery]");
    if (gallery?.clientHeight) {
      const category = mediaCategory.safeParse(gallery.dataset.galleryCategory);
      position.gallery = { category: category.success ? category.data : null, filter: gallery.dataset.galleryFilter ?? "",
        depth: Number(gallery.dataset.galleryDepth ?? 0), scroll: gallery.closest(".reader-context")?.scrollTop ?? 0 };
    }
    const frame = document.querySelector<HTMLElement>(".timeline");
    if (frame?.clientHeight) {
      const top = frame.getBoundingClientRect().top;
      const row = Array.from(frame.querySelectorAll<HTMLElement>("[data-message]"))
        .find(item => item.getBoundingClientRect().bottom > top);
      if (row?.dataset.message) {
        const [chat, message] = row.dataset.message.split(":").map(Number);
        const parsed = chatId.safeParse(chat);
        if (parsed.success && parsed.data > 0 && message && Number.isSafeInteger(message)) {
          position.anchor = { chat: parsed.data, message, offset: row.getBoundingClientRect().top - top };
        }
      }
    }
    entries.remember(position);
  }, [entries]);

  useLayoutEffect(() => {
    entries.attach(history.state);
    const scrollRestoration = history.scrollRestoration;
    history.scrollRestoration = "manual";
    const pop = (event: PopStateEvent) => {
      returning.current = false;
      remember();
      setDestination({ route: navigation.current(), position: entries.attach(event.state) });
    };
    window.addEventListener("popstate", pop);
    return () => {
      window.removeEventListener("popstate", pop);
      history.scrollRestoration = scrollRestoration;
    };
  }, [entries, navigation, remember]);

  const navigate = useCallback((path: string, focus?: string) => {
    const current = location.pathname + location.search;
    if (current === path) return;
    remember();
    setDestination({ route: navigation.open(path, entries.next(current)), focus });
  }, [entries, navigation, remember]);

  const returnTo = useCallback((path: string, focus: string) => {
    if (returning.current) return;
    if (!entries.canReturnTo(path)) { navigate(path, focus); return; }
    returning.current = true;
    history.back();
  }, [entries, navigate]);

  useEffect(() => {
    const body = document.querySelector(".workspace-body, .reader-body");
    if (body) body.scrollTop = destination.position?.scroll ?? 0;
    const route = destination.route;
    const focus = destination.focus ?? destination.position?.focus ?? (route.kind === "viewer" && route.search ? "search-entry" : undefined);
    return restoreReaderFocus(document, focus);
  }, [destination]);

  return { route: destination.route, position: destination.position, navigate, returnTo };
}

export function Reader({ grant, lock }: { grant: BrowserGrant; lock: () => void }) {
  return <DisplayTimeProvider>{zoneControl => <ReaderSession grant={grant} lock={lock} zoneControl={zoneControl} />}</DisplayTimeProvider>;
}

function ReaderSession({ grant, lock, zoneControl }: { grant: BrowserGrant; lock: () => void; zoneControl: ReactNode }) {
  const mediaClient = useMediaClient(grant);
  const mediaReady = mediaClient === "ready";
  const { route, position, navigate, returnTo } = useNavigation();
  const [dashboard, setDashboard] = useState<DashboardSample | null>(null);
  const [dashboardError, setDashboardError] = useState("");
  const [dashboardHeartbeat, setDashboardHeartbeat] = useState(0);
  const [preferences, setPreferences] = useState<Preferences | null>(null);
  const [connection, setConnection] = useState<Connection>("Connecting");
  const [sequence, setSequence] = useState<number>();
  const [tick, setTick] = useState(0);
  const [viewerChanges, setViewerChanges] = useState<{ global: number; accounts: ReadonlyMap<ChatScope["account"], number> }>({
    global: 0, accounts: new Map(),
  });
  const [openedDeletions, setOpenedDeletions] = useState<ReadonlySet<string>>(() => new Set());
  const rememberDeletion = useCallback((account: ChatScope["account"], anchor: Anchor, expanded: boolean) =>
    setOpenedDeletions(current => rememberDeletedExpansion(current, account, anchor, expanded)), []);
  const [retry, setRetry] = useState(0);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [wallpaper, setWallpaper] = useState<Wallpaper | null>(null);
  const [notifications, setNotifications] = useState<boolean | null>(null);
  const [statisticsPreference, setStatisticsPreference] = useState<StatisticsPreference>({ hide_menu: false, refresh_minutes: 0 });
  const [settings, setSettings] = useState<"wallpaper" | "notifications" | null>(null);
  const [settingsSave, setSettingsSave] = useState(false);
  const [settingsLoadError, setSettingsLoadError] = useState("");
  const [settingsError, setSettingsError] = useState("");
  const [notificationUnavailable, setNotificationUnavailable] = useState(false);
  const [notificationService] = useState(browserNotificationService);
  const notificationDelivery = useMemo(() => readerNotifications(notificationService, () => setNotificationUnavailable(true)), [notificationService]);
  const settingsTrigger = useRef<HTMLButtonElement | null>(null);

  useEffect(() => {
    const operation = new AbortController();
    void loadStatisticsPreference(grant, operation.signal).then(value => {
      if (!operation.signal.aborted) setStatisticsPreference(value);
    }).catch((failure: unknown) => {
      if (!operation.signal.aborted && failure instanceof HttpError && failure.status === 401) lock();
    });
    return () => operation.abort();
  }, [grant, lock, retry]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    let timer: number | undefined;
    let position: ReplayCursor | null = null;
    let failures = 0;
    let resnapshot = false;

    async function synchronize() {
      try {
        if (!position) {
          const snapshot = await loadSnapshot(grant, null, signal);
          if (signal.aborted) return;
          position = snapshot.cursor;
          setSequence(position.sequence);
          setTick(value => value + 1);
          setViewerChanges(previous => ({
            global: Math.max(previous.global, ...previous.accounts.values()) + 1, accounts: new Map(),
          }));
          if (resnapshot) {
            setNotice("The archive view refreshed after a gap in live updates.");
            resnapshot = false;
          }
        }
        let heartbeats = 0;
        await followChanges({
          grant, mark: position, signal, connected: () => setConnection("Connected"),
          heartbeat: () => {
            if (signal.aborted) return;
            if (++heartbeats > 1) failures = 0;
            setDashboardHeartbeat(value => value + 1);
          },
          changed: async event => {
            if (signal.aborted) return;
            position = event.cursor;
            failures = 0;
            setSequence(event.cursor.sequence);
            setTick(value => value + 1);
            notificationDelivery.committed(event);
            if (event.resource !== "work") {
              const account = event.account;
              setViewerChanges(previous => ({
                global: account === null ? Math.max(previous.global, ...previous.accounts.values()) + 1 : previous.global,
                accounts: account === null ? new Map() : new Map(previous.accounts).set(account,
                  Math.max(previous.global, previous.accounts.get(account) ?? 0) + 1),
              }));
            }
          },
        });
      } catch (failure) {
        if (signal.aborted) return;
        if (isLocked(failure)) { lock(); return; }
        if (failure instanceof ReplayReset) {
          position = null;
          resnapshot = true;
        }
      }
      if (!signal.aborted) {
        failures += 1;
        setConnection(failures < 3 ? "Reconnecting" : "Refresh needed");
        timer = window.setTimeout(synchronize, Math.min(8_000, resnapshot && failures === 1 ? 0 : 500 * 2 ** failures));
      }
    }

    void synchronize();
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [grant, lock, retry, notificationDelivery]);

  useEffect(() => {
    const controller = new AbortController();
    void loadPreferences(grant, controller.signal).then(saved => {
      if (!controller.signal.aborted) setPreferences(saved);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted && isLocked(failure)) lock();
    });
    return () => controller.abort();
  }, [grant, lock, retry]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    setSettingsLoadError("");
    void Promise.all([loadWallpaper(grant, signal), loadNotifications(grant, signal)]).then(([wallpaper, notifications]) => {
      if (signal.aborted) return;
      setWallpaper(wallpaper);
      setNotifications(notifications.enabled);
    }).catch((failure: unknown) => {
      if (signal.aborted) return;
      if (isLocked(failure)) lock();
      else setSettingsLoadError("Could not load the saved settings.");
    });
    return () => controller.abort();
  }, [grant, lock, retry]);

  useEffect(() => {
    const controller = new AbortController();
    void loadDashboard(grant, controller.signal).then(sample => {
      if (controller.signal.aborted) return;
      setDashboard(sample);
      setDashboardError("");
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (isLocked(failure)) lock();
      else setDashboardError("Could not refresh account status.");
    });
    return () => controller.abort();
  }, [grant, lock, retry, tick, dashboardHeartbeat]);

  async function lockTab() {
    try {
      await revoke(grant);
      lock();
    } catch (failure) {
      if (isLocked(failure)) lock();
      else setError("Could not sign out. Close this tab to clear access here.");
    }
  }

  const account = route.kind === "viewer" ? dashboard?.accounts.find(item => item.id === route.account) : undefined;
  const viewerTick = route.kind === "viewer" ? viewerChanges.accounts.get(route.account) ?? viewerChanges.global : 0;
  const viewer = route.kind === "viewer";
  const notificationAccount = account?.id ?? null;
  useLayoutEffect(() => {
    notificationDelivery.configure(notificationAccount, notifications === true && !notificationUnavailable);
    return () => notificationDelivery.configure(null, false);
  }, [notificationAccount, notificationDelivery, notifications, notificationUnavailable]);
  useEffect(() => { if (!viewer) setSettings(null); }, [viewer]);

  function openSettings(section: "wallpaper" | "notifications", item: HTMLButtonElement) {
    settingsTrigger.current = item.closest(".action-menu")?.querySelector<HTMLButtonElement>("button[aria-haspopup='menu']") ?? null;
    setSettingsError("");
    setSettings(section);
  }

  async function saveWallpaper(value: Wallpaper) {
    setSettingsSave(true);
    setSettingsError("");
    try {
      await writeReaderPersonalSetting(grant, { kind: "wallpaper", value });
      setWallpaper(value);
      setSettings(null);
    } catch (failure: unknown) {
      if (isLocked(failure)) lock();
      else setSettingsError("Could not save the conversation wallpaper.");
    } finally { setSettingsSave(false); }
  }

  async function chooseNotifications(enabled: boolean) {
    setSettingsSave(true);
    setSettingsError("");
    try {
      if (enabled) {
        const permission = await requestReaderNotifications(notificationService);
        if (permission !== "granted") {
          setSettingsError(permission === "denied" ? "Notifications are blocked in this browser. In-app updates are still on."
            : permission === "default" ? "Browser permission was skipped."
              : "Browser notifications are unavailable. In-app updates are still on.");
          return;
        }
      }
      await writeReaderPersonalSetting(grant, { kind: "notifications", value: { enabled } });
      setNotifications(enabled);
      setNotificationUnavailable(false);
    } catch (failure: unknown) {
      if (isLocked(failure)) lock();
      else setSettingsError("Could not save the notification preference.");
    } finally { setSettingsSave(false); }
  }

  const permission = notificationService.permission();
  const workspaceClass = viewer ? "archive viewer-shell" : "archive workspace-shell";
  return <main className={workspaceClass} data-theme={preferences?.theme ?? "system"}
    data-chat-open={viewer && (route.chat !== null || route.statistics || route.changes) && account !== undefined} data-search-open={viewer && route.search !== null}>
    <ArchiveAudio account={account?.id ?? null} grant={grant} ready={mediaReady}>
    <header className="masthead">
      <div className="masthead-brand">
        <span className="brand-icon" aria-hidden="true">TV</span><span className="wordmark">TeleVault</span>
        {viewer ? <><Follow to="/" navigate={navigate} className="quiet">Dashboard</Follow>
          {account && <AccountIdentity account={account} />}</>
          : <span className="workspace-label note">Local workspace</span>}
      </div>
      <div className="session">
        {account && (connection !== "Connected" || dashboardError
          ? <Follow to={dashboardPath(account.id)} navigate={navigate} className="note">Capture status may be stale</Follow>
          : account.needs_attention ? <Follow to={dashboardPath(account.id)} navigate={navigate}><CaptureStatus account={account} /></Follow>
            : <CaptureStatus account={account} />)}
        {connection === "Refresh needed" && <button className="quiet" onClick={() => setRetry(value => value + 1)}>Refresh archive</button>}
        <ThemeControl grant={grant} preferences={preferences} onPreference={setPreferences} lock={lock} />
        {viewer && account ? <ActionMenu label="Viewer menu" description={`Local administrator · ${{
          ready: "Original downloads allowed", connecting: "Preparing downloads", unavailable: "Downloads unavailable in this tab",
        }[mediaClient]}`}>
          <Follow to={changeFeedPath(account.id)} navigate={navigate} menu>What changed</Follow>
          <MenuCommand opensDialog onClick={event => openSettings("wallpaper", event.currentTarget)}>Themes and wallpaper</MenuCommand>
          <MenuCommand opensDialog onClick={event => openSettings("notifications", event.currentTarget)}>Notifications</MenuCommand>
          <Follow to="/" navigate={navigate} menu>Dashboard</Follow>
          {!statisticsPreference.hide_menu && <Follow to={viewerPath(account.id) + "?view=statistics"} navigate={navigate} menu>Statistics</Follow>}
          <Follow to={dashboardPath(account.id)} navigate={navigate} menu>Archive status</Follow>
          <Follow to="/configuration/telegram-accounts" navigate={navigate} menu>Configuration</Follow>
          <Follow to="/profile" navigate={navigate} menu>Profile</Follow>
          <MenuCommand onClick={() => void lockTab()}>Sign out</MenuCommand>
        </ActionMenu> : <>
          <Follow to="/profile" navigate={navigate} className="quiet">Profile</Follow>
          <button className="quiet" onClick={() => void lockTab()}>Sign out</button>
        </>}
      </div>
    </header>
    {!viewer && <nav className="workspace-nav" aria-label="Workspace">
      <Follow to="/" navigate={navigate} current={route.kind === "dashboard"}>Dashboard</Follow>
      <Follow to="/configuration/telegram-accounts" navigate={navigate} current={route.kind === "configuration"}>Configuration</Follow>
      <span className="connection" data-connected={connection === "Connected"} role="status">{connection === "Connected" ? "Worker online" : connection}</span>
    </nav>}
    {!viewer && <div className="workspace-body">
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="note" role="status">{notice}</p>}
      {route.kind === "dashboard" && <Dashboard grant={grant} selected={route.selected} sample={dashboard}
        stale={connection !== "Connected"} error={dashboardError} retry={() => setRetry(value => value + 1)}
        navigate={navigate} sequence={sequence} lock={lock} mediaReady={mediaReady} />}
      {route.kind === "configuration" && <div className="configuration">
        <header className="page-heading"><h1 tabIndex={-1} data-page-heading>Configuration</h1></header>
        <div className="configuration-body">
          <nav className="configuration-nav dashboard-panel" aria-label="Configuration sections">
            <Follow to="/configuration/telegram-accounts" navigate={navigate} current={route.section === "telegram-accounts"}>Telegram accounts</Follow>
            <Follow to="/configuration/capture-policy" navigate={navigate} current={route.section === "capture-policy"}>Capture policy</Follow>
            <Follow to="/configuration/storage" navigate={navigate} current={route.section === "storage"}>Storage</Follow>
          </nav>
          <div className="configuration-panel dashboard-panel">
            {route.section === "telegram-accounts" && <>
              <TelegramSettings grant={grant} cursor={sequence} lock={lock} />
              <Follow to="/configuration/capture-policy" navigate={navigate} className="quiet">Review chat selection</Follow>
            </>}
            {route.section === "capture-policy" && <Discovery grant={grant} sequence={sequence} lock={lock} initialAccount={null} />}
            {route.section === "storage" && <ArchiveStorage grant={grant} sequence={sequence} lock={lock}
              statistics={statisticsPreference}
              onStatisticsPreference={change => setStatisticsPreference(previous => ({ ...previous, ...change }))} />}
          </div>
        </div>
      </div>}
      {route.kind === "profile" && <div className="configuration">
        <AdministratorProfile grant={grant} lock={lock} />
      </div>}
      {route.kind === "missing" && <MissingArchive navigate={navigate} />}
    </div>}
    {viewer && (account
      ? <Viewer key={route.account} route={route} position={position} navigate={navigate} returnTo={returnTo} grant={grant} tick={viewerTick} lock={lock} zoneControl={zoneControl}
        wallpaper={wallpaper ?? plainWallpaper} mediaReady={mediaReady} mediaUnavailable={mediaClient === "unavailable"}
        hideStatistics={statisticsPreference.hide_menu} statisticsRefresh={statisticsPreference.refresh_minutes}
        notice={error || notice} deletedExpansions={{ opened: openedDeletions, remember: rememberDeletion }} />
      : <div className="unavailable-viewer">
        {dashboard ? <MissingArchive navigate={navigate} /> : dashboardError
          ? <p role="alert">{dashboardError} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>
          : <p role="status">Opening account archive…</p>}
      </div>)}
    {viewer && settings && <ReaderSettingsDialog title={settings === "wallpaper" ? "Themes and wallpaper" : "Notifications"}
      trigger={settingsTrigger.current} close={() => setSettings(null)}>
      {settingsLoadError && <p role="alert" className="error">{settingsLoadError}
        <button type="button" className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
      {settings === "wallpaper" && <>
        <ThemeControl grant={grant} preferences={preferences} onPreference={setPreferences} lock={lock} />
        {wallpaper ? <WallpaperSettings saved={wallpaper} saving={settingsSave} save={value => void saveWallpaper(value)} />
          : !settingsLoadError && <p className="note" role="status">Loading wallpaper…</p>}
      </>}
      {settings === "notifications" && <>
        <p>While this tab is hidden, receive a notification when the open account archive changes. Alerts omit names and message content.</p>
        {(notificationUnavailable || permission === "unavailable") && <p className="note" role="status">Browser notifications are unavailable.</p>}
        {permission === "denied" && <p className="note" role="status">Browser permission is blocked.</p>}
        {notifications !== null && <div className="wallpaper-actions">
          <button type="button" className="quiet" disabled={settingsSave || permission === "denied" || permission === "unavailable" ||
            notifications && permission === "granted" && !notificationUnavailable}
            onClick={() => void chooseNotifications(true)}>{notifications && permission === "default" ? "Allow in this browser" : "Enable browser notifications"}</button>
          <button type="button" className="quiet" disabled={!notifications || settingsSave} onClick={() => void chooseNotifications(false)}>Turn off</button>
        </div>}
        {notifications === null && !settingsLoadError && <p role="status">Loading notification preference…</p>}
        <p className="note">In-app updates stay on.</p>
      </>}
      {settingsError && <p role="alert" className="error">{settingsError}</p>}
    </ReaderSettingsDialog>}
    </ArchiveAudio>
  </main>;
}

function MissingArchive({ navigate }: { navigate: Navigate }) {
  return <section className="reader-welcome"><h1 tabIndex={-1} data-page-heading>Archive unavailable</h1>
    <p className="note">Choose an available account from the dashboard.</p>
    <Follow to="/" navigate={navigate} className="quiet">Go to dashboard</Follow>
  </section>;
}

function Viewer({ route, position, navigate, returnTo, grant, tick, lock, mediaReady, mediaUnavailable, notice, zoneControl, wallpaper, hideStatistics, statisticsRefresh,
  deletedExpansions }: {
  route: Extract<ReturnType<typeof readRoute>, { kind: "viewer" }>;
  position: EntryPosition | undefined;
  navigate: Navigate; returnTo: (path: string, focus: string) => void; grant: BrowserGrant; tick: number; lock: () => void;
  mediaReady: boolean; mediaUnavailable: boolean;
  notice: string; zoneControl: ReactNode; wallpaper: Wallpaper; hideStatistics: boolean; statisticsRefresh: StatisticsRefreshMinutes;
  deletedExpansions: DeletedMessageExpansions;
}) {
  const { dateTime } = useDisplayTime();
  const { account, chat, search, target, folder, filter, statistics, recording, changes, observation } = route;
  const topic = target?.kind === "topics" ? target.id : route.topic;
  const [rosters, setRosters] = useState(() => new Map<ChatFolder, Roster>());
  const cachedRosters = useRef(rosters);
  const [rosterRequests] = useState(readerRequests);
  const [rosterBusy, setRosterBusy] = useState(false);
  const [rosterError, setRosterError] = useState<"refresh" | "more" | null>(null);
  const rosterAction = useRef<((kind: "refresh" | "more") => Promise<void>) | null>(null);
  const rosterTick = useRef(tick);
  const rosterAnchor = useRef<{ folder: ChatFolder; chat: string; offset: number } | null>(null);
  const [groups, setGroups] = useState<ChatGroups | null>(null);
  const roster = rosters.get(folder) ?? null;
  const restoreDepth = position?.rosterDepth ?? 0;
  const [searchOpened, setSearchOpened] = useState<{ chat: ChatScope["chat"] | null; search: NonNullable<typeof search> } | null>(null);
  const [lastFilter, setLastFilter] = useState<{ chat: ChatScope["chat"]; kind: NonNullable<typeof filter>; back: string; folder: ChatFolder } | null>(null);
  const [visitedFeeds, setVisitedFeeds] = useState<{ account?: ChangeFeedView; chat?: ChangeFeedView }>({});
  const [selectedHit, setSelectedHit] = useState<Hit | null>(null);
  const [expandedTranscripts, setExpandedTranscripts] = useState(new Set<ChatScope["chat"]>());
  const [exportChat, setExportChat] = useState<{ chat: ChatScope["chat"]; trigger: HTMLButtonElement } | null>(null);
  useEffect(() => { setExportChat(null); }, [chat]);
  const list = useRef<HTMLElement>(null);
  const nextPage = useRef<HTMLButtonElement>(null);
  const layout = useRef<HTMLDivElement>(null);
  const [available, setAvailable] = useState(() => window.innerWidth);
  const [preferred, setPreferred] = useState(() => readPaneWidths(() => window.localStorage));
  const [detailsOpen, setDetailsOpen] = useState(false);
  const sizes = fitPanes(preferred, available, detailsOpen && search === null);

  useEffect(() => {
    const frame = layout.current;
    if (!frame) return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry) setAvailable(entry.contentRect.width);
    });
    observer.observe(frame);
    return () => observer.disconnect();
  }, []);

  useEffect(() => {
    layout.current?.style.setProperty("--viewer-chats", `${sizes.chats}px`);
    layout.current?.style.setProperty("--viewer-details", `${sizes.details}px`);
  }, [sizes.chats, sizes.details]);

  useEffect(() => { savePaneWidths(() => window.localStorage, preferred); }, [preferred]);

  function resize(pane: ViewerPane, width: number) {
    setPreferred(current => ({ ...current, [pane]: width }));
  }

  const rosterRestored = roster !== null && (roster.chats.length >= restoreDepth || !roster.next);
  useLayoutEffect(() => {
    if (!rosterRestored) return;
    const frame = list.current?.querySelector(".chat-roster");
    if (frame) frame.scrollTop = position?.chats ?? 0;
  }, [folder, position, rosterRestored]);

  useLayoutEffect(() => {
    const anchor = rosterAnchor.current;
    rosterAnchor.current = null;
    if (!anchor || anchor.folder !== folder) return;
    const frame = list.current?.querySelector(".chat-roster");
    const row = frame?.querySelector(`[data-roster-chat="${anchor.chat}"]`);
    if (frame && row) frame.scrollTop += row.getBoundingClientRect().top - frame.getBoundingClientRect().top - anchor.offset;
  }, [folder, roster]);

  useEffect(() => {
    const button = nextPage.current;
    if (!button || !roster?.next || rosterError || rosterBusy) return;
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) void rosterAction.current?.("more");
    }, { root: button.closest(".chat-roster"), rootMargin: "0px 0px 120px" });
    observer.observe(button);
    return () => observer.disconnect();
  }, [roster?.next, rosterError, rosterBusy, folder]);

  useEffect(() => {
    if (search) setSearchOpened(current => current?.chat === chat && current.search === search ? current : { chat, search });
  }, [chat, search]);

  useEffect(() => {
    const controller = new AbortController();
    void loadChatGroups(grant, account, controller.signal).then(result => {
      if (!controller.signal.aborted) setGroups(result);
    }).catch((failure: unknown) => {
      if (!controller.signal.aborted && isLocked(failure)) lock();
    });
    return () => controller.abort();
  }, [account, grant, lock, tick]);

  useEffect(() => {
    async function read(kind: "refresh" | "more") {
      const previous = cachedRosters.current.get(folder);
      if (kind === "more" && !previous?.next) return;
      const signal = rosterRequests.tryBegin();
      if (!signal) return;
      const load = async (after: RosterCursor | null) => {
        signal.throwIfAborted();
        const result = await loadRoster(grant, account, after, signal, folder);
        if (result.chats.some(item => item.account !== account)) throw new Error("Unexpected chat roster scope.");
        return result;
      };
      setRosterBusy(true);
      setRosterError(null);
      try {
        const result = kind === "more" && previous?.next
          ? appendChatRoster(previous, await load(previous.next))
          : await refreshChatRoster(load, Math.max(restoreDepth, previous?.chats.length ?? 0));
        if (signal.aborted) return;
        if (kind === "refresh" && previous && previous.chats.length >= restoreDepth) {
          const frame = list.current?.querySelector(".chat-roster");
          if (frame?.clientHeight && frame.scrollTop > 0) {
            const top = frame.getBoundingClientRect().top;
            const row = Array.from(frame.querySelectorAll<HTMLElement>("[data-roster-chat]"))
              .find(item => item.getBoundingClientRect().bottom > top);
            if (row?.dataset.rosterChat) rosterAnchor.current = {
              folder, chat: row.dataset.rosterChat, offset: row.getBoundingClientRect().top - top,
            };
          }
        }
        const updated = new Map(cachedRosters.current).set(folder, result);
        cachedRosters.current = updated;
        setRosters(updated);
      } catch (failure: unknown) {
        if (signal.aborted) return;
        if (isLocked(failure)) lock();
        else setRosterError(kind);
      } finally {
        if (rosterRequests.finish(signal)) setRosterBusy(false);
      }
    }

    rosterAction.current = read;
    void read("refresh");
    return () => { rosterAction.current = null; rosterRequests.close(); };
  }, [account, folder, grant, lock, restoreDepth, rosterRequests]);

  useEffect(() => {
    if (rosterTick.current !== tick) {
      rosterTick.current = tick;
      rosterRequests.queueRefresh();
    }
    if (rosterAction.current && rosterRequests.takeRefresh()) void rosterAction.current("refresh");
  }, [tick, rosterBusy, rosterRequests]);

  const path = messageInTopic(viewerPath(account, chat, target ?? undefined, folder), route.topic);
  const viewerQuery = (entry: string) => path + (path.includes("?") ? "&" : "?") + entry;
  const conversationPath = observation !== undefined ? viewerQuery("history=" + observation)
    : recording !== undefined ? viewerQuery("recording=" + recording) : path;
  const searchPath = (kind: "account" | "chat") => viewerSearchPath(conversationPath, kind);
  const scope = chat === null ? null : { account, chat };
  const filterActive = filter !== null && chat !== null && !search && !statistics && !changes;
  useEffect(() => {
    if (filterActive && chat !== null && filter !== null) setLastFilter({ chat, kind: filter, back: conversationPath, folder });
  }, [filterActive, chat, filter, conversationPath, folder]);
  const filterView = filterActive && chat !== null && filter !== null ? { chat, kind: filter, back: conversationPath, folder } : lastFilter;
  const changesActive = !search && changes === true;
  useEffect(() => {
    if (changesActive) setVisitedFeeds(previous => ({ ...previous, [chat === null ? "account" : "chat"]: { chat, folder } }));
  }, [changesActive, chat, folder]);
  const accountFeed = changesActive && chat === null ? { chat, folder } : visitedFeeds.account;
  const chatFeed = changesActive && chat !== null ? { chat, folder } : visitedFeeds.chat;
  const expandTranscripts = chat !== null && expandedTranscripts.has(chat);
  const openedSearch = search ? { chat, search } : searchOpened;
  const openedTag = openedSearch && typeof openedSearch.search === "object" ? openedSearch.search : undefined;
  const openTagSearch = (value: TagSearch) => navigate(tagSearchPath(conversationPath, value));
  const message = target?.kind === "messages" ? target.id : undefined;
  const hit = selectedHit && selectedHit.anchor.chat === chat && selectedHit.anchor.message === message ? selectedHit : undefined;
  return <div className="viewer-layout" ref={layout}>
    <nav id="viewer-chats" className="chats" aria-label="Chats" tabIndex={-1} ref={list}>
      <PaneResize pane="chats" value={sizes.chats}
        limits={paneLimits("chats", available, detailsOpen && available > overlayDetailsWidth ? sizes.details : 0)}
        resize={width => resize("chats", width)} />
      <div className="account-picker">
        <h2>{folder === "archived" ? "Archived chats" : "Chats"}</h2>
        <Follow to={searchPath("account")} navigate={navigate} className="quiet rail-search" focusKey="archive-search">Search archive</Follow>
        {folder === "archived" ? <div className="chat-folder-tabs">
          <Follow to={viewerPath(account)} navigate={navigate}>‹ All chats</Follow>
          <span className="note">{groups?.archived_count ?? 0} chats</span>
        </div> : groups && groups.folders.length > 0 && <div className="chat-folder-tabs" aria-label="Telegram folders">
          <Follow to={viewerPath(account)} navigate={navigate} current={folder === null}>All chats</Follow>
          {groups.folders.map(group => <Follow key={group.id} to={viewerPath(account, null, undefined, group.id)}
            navigate={navigate} current={folder === group.id} focusKey={`folder-${group.id}`}>
            {group.emoji && <span aria-hidden="true">{group.emoji} </span>}{group.name}<span className="note"> {group.chat_count}</span>
          </Follow>)}
        </div>}
      </div>
      <div className="chat-roster">
        {folder === null && Boolean(groups?.archived_count) && <Follow className="archived-chats"
          to={viewerPath(account, null, undefined, "archived")} navigate={navigate} focusKey="archived-chats">
          Archived chats <span className="note">{groups?.archived_count}</span>
        </Follow>}
        {rosterError && <p role="alert" className="error">Could not load this account’s chats. <button className="quiet" onClick={() => void rosterAction.current?.(rosterError)}>Retry</button></p>}
        {!roster && !rosterError && <p className="note" role="status">Loading chats…</p>}
        <ul>{roster?.chats.map(item => <li key={item.chat} data-roster-chat={item.chat}>
          <Follow to={viewerPath(account, item.chat, undefined, folder)} navigate={navigate} className="chat" current={item.chat === chat} focusKey={`chat-${item.chat}`}>
            <span className="avatar" aria-hidden="true">{item.name.trim().slice(0, 2).toLocaleUpperCase()}</span>
            <span className="chat-label"><strong>{item.name}</strong>
              <span className="chat-preview" title={item.preview ?? undefined}>{item.preview ?? peerKind(item.peer_kind)}</span>
              {item.source_time !== null && <small>{dateTime(item.source_time)}</small>}
            </span>
          </Follow>
        </li>)}</ul>
        {roster?.chats.length === 0 && <p className="note">No archived or selected chats are available yet.</p>}
        {roster?.next && <button className="quiet" ref={nextPage} aria-disabled={rosterBusy} onClick={() => void rosterAction.current?.("more")}>More chats</button>}
      </div>
      <div className="rail-actions">{zoneControl}<Follow to={dashboardPath(account)} navigate={navigate} className="quiet">Capture status</Follow></div>
    </nav>
    <div className="reader-body" data-active-view={search ? "search" : "archive"}>
      {notice && <p className="note replay-notice" role="status">{notice}</p>}
      {scope && <div className="reader-conversation" hidden={search !== null || filter !== null || statistics || changes}>
        <div className="conversation-toolbar">
          <Follow to={viewerPath(account, null, undefined, folder)} navigate={navigate} className="quiet compact-back">Back to chats</Follow>
          <Follow to={searchPath("chat")} navigate={navigate} className="quiet" focusKey="chat-search">{topic ? "Search this topic" : "Search this chat"}</Follow>
          <ActionMenu key={scope.chat} label="More actions">
            <Follow to={changeFeedPath(account, scope.chat, folder)} navigate={navigate} menu>What changed in this chat</Follow>
            <ChangedMessageMenuLinks scope={scope} back={conversationPath} grant={grant} navigate={navigate} lock={lock} sequence={tick} />
            {!hideStatistics && <Follow to={viewerQuery("view=statistics")} navigate={navigate} menu>Chat statistics</Follow>}
            <MenuCommand opensDialog onClick={event => {
              const item = event.currentTarget;
              const trigger = item.closest(".action-menu")?.querySelector<HTMLButtonElement>("button[aria-haspopup='menu']") ?? item;
              setExportChat({ chat: scope.chat, trigger });
            }}>Export chat</MenuCommand>
            <MenuCommand onClick={() => setExpandedTranscripts(current => {
              const next = new Set(current);
              if (next.has(scope.chat)) next.delete(scope.chat);
              else next.add(scope.chat);
              return next;
            })}>{expandTranscripts ? "Collapse all transcripts" : "Expand all transcripts"}</MenuCommand>
          </ActionMenu>
        </div>
        {mediaUnavailable && <p className="note replay-notice" role="status">
          Media previews and downloads are unavailable in this tab.{" "}
          <button className="quiet" onClick={() => location.reload()}>Reload and sign in</button>
        </p>}
        <Conversation key={`${chat}:${topic ?? ""}:${message ?? ""}:${recording ?? ""}:${observation ?? ""}`}
          grant={grant} scope={scope} sequence={tick} active={!search && !filter && !statistics && !changes}
          lock={lock} mediaReady={mediaReady} wallpaper={wallpaper} message={message} recording={recording} observation={observation}
          topic={topic} expandTranscripts={expandTranscripts}
          hit={hit} restore={position?.anchor} restoringEntry={position !== undefined} deletedExpansions={deletedExpansions}
          gallery={route.gallery === true} restoreGallery={position?.gallery}
          reportContext={setDetailsOpen}
          resize={<PaneResize pane="details" value={sizes.details} limits={paneLimits("details", available, sizes.chats)}
            resize={width => resize("details", width)} />}
          openChat={chatId => navigate(viewerPath(account, chatId, undefined, folder))}
          openExport={trigger => setExportChat({ chat: scope.chat, trigger })}
          openChanges={() => navigate(changeFeedPath(account, scope.chat, folder))}
          openGallery={() => navigate(sharedMediaPath(conversationPath))} closeGallery={() => navigate(conversationPath)}
          openTopic={id => navigate(viewerPath(account, scope.chat, { kind: "topics", id }, folder))}
          openAllMessages={() => navigate(viewerPath(account, scope.chat, undefined, folder))}
          openHistoryFilter={kind => navigate(changedMessagesPath(conversationPath, kind))}
          openRecording={(anchor, id, keepTopic = true) => navigate(messageInTopic(recordingPath(account, anchor.chat, anchor.message, id, folder),
            keepTopic && anchor.chat === chat ? topic : undefined))}
          tagLink={{ path: token => tagSearchPath(conversationPath, { token, scope: "chat" }), navigate }}
          openMessage={(anchor, keepTopic) => navigate(messageInTopic(viewerPath(account, anchor.chat, { kind: "messages", id: anchor.message }, folder),
            keepTopic && anchor.chat === chat ? topic : undefined))} />
      </div>}
      {scope && exportChat?.chat === scope.chat && !search && !filter && !statistics && !changes &&
        <ChatExportDialog grant={grant} scope={scope} mediaReady={mediaReady} signIn={lock} trigger={exportChat.trigger}
          close={() => setExportChat(null)} />}
      {filterView && <div hidden={!filterActive}>
        <ChangedMessages key={`${filterView.chat}:${filterView.kind}`} grant={grant} scope={{ account, chat: filterView.chat }}
          folder={filterView.folder} back={filterView.back} lock={lock} navigate={navigate} sequence={tick} kind={filterView.kind}
          clear={destination => { setLastFilter(null); navigate(destination); }} active={filterActive} mediaReady={mediaReady} />
      </div>}
      {!search && statistics && <ArchiveStatistics key={`${account}:${chat}`}
        grant={grant} account={account} chat={chat} lock={lock} navigate={navigate} back={path} revision={tick} refreshMinutes={statisticsRefresh} />}
      {[accountFeed, chatFeed].map(feed => feed && <div key={feed.chat ?? "account"} hidden={!changesActive || feed.chat !== chat}>
        <ArchiveChanges grant={grant} account={account} chat={feed.chat} folder={feed.folder} tick={tick} lock={lock}
          navigate={navigate} active={changesActive && feed.chat === chat} />
      </div>)}
      {!search && !scope && !statistics && !changes && <section className="reader-welcome">
        <div><h1 tabIndex={-1} data-page-heading>Select a chat</h1><p className="note">Open a conversation from this account’s archive.</p>
          {roster?.chats.length === 0 && <Follow to="/configuration/capture-policy" navigate={navigate} className="quiet">Choose chats to capture</Follow>}</div>
      </section>}
      {openedSearch && <div className="search-space" hidden={!search}>
        <ArchiveSearch key={openedTag ? `${openedSearch.chat}:${topic}:${openedTag.scope}:${openedTag.token}`
          : openedSearch.search === "chat" ? `${openedSearch.chat}:${topic}` : "account"} grant={grant} account={account}
          chat={openedSearch.chat} initialScope={openedSearch.search === "chat"} tag={openedTag} openTag={openTagSearch}
          topic={topic}
          tick={tick} lock={lock} active={Boolean(search)}
          openChat={id => navigate(viewerPath(account, id, undefined, folder))} back={() => {
            setSearchOpened(null);
            returnTo(conversationPath, openedSearch.search === "chat" || openedTag?.scope === "chat" ? "chat-search" : "archive-search");
          }}
          openRecording={item => navigate(messageInTopic(recordingPath(account, item.anchor.chat, item.anchor.message, item.recording, folder),
            (openedSearch.search === "chat" || openedTag?.scope === "chat") && item.anchor.chat === chat ? topic : undefined))}
          openAnchor={anchor => navigate(messageInTopic(viewerPath(account, anchor.chat, { kind: "messages", id: anchor.message }, folder),
            anchor.topic ?? (openedSearch.search === "chat" && anchor.chat === chat ? topic : undefined)))} open={result => {
            setSelectedHit(result);
            navigate(messageInTopic(viewerPath(account, result.anchor.chat, { kind: "messages", id: result.anchor.message }, folder),
              (openedSearch.search === "chat" || openedTag?.scope === "chat") && result.anchor.chat === chat ? topic : undefined));
          }} />
      </div>}
    </div>
  </div>;
}
