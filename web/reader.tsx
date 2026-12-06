import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ArchiveSearch } from "./archive-search";
import { Conversation } from "./conversation";
import { Discovery } from "./discovery";
import { useMediaClient } from "./media";
import { chatId, HttpError, followChanges, loadSnapshot, ReplayReset, revoke,
  type BrowserGrant, type ChatScope, type MessageLinkHandle, type ReplayCursor, type ViewerSession } from "./protocol";
import { loadAccounts, loadChatGroups, loadDashboard, loadNotifications, loadRoster, loadStatisticsPreference, loadWallpaper, writeReaderPersonalSetting,
  type Anchor, type ChatGroups, type DashboardSample, type Hit, type Roster, type RosterCursor,
  type ReaderAccount, type StatisticsPreference, type StatisticsRefreshMinutes, type Wallpaper } from "./reader-api";
import { AdministratorProfile } from "./administrator-profile";
import { ArchiveStorage, ReaderSettingsDialog } from "./reader-settings";
import { TelegramSettings } from "./telegram-settings";
import { LocalReaderSettings } from "./local-reader-settings";
import { ArchiveConnectionSettings } from "./archive-connection-settings";
import { AccountIdentity, CaptureStatus, Dashboard, SharedArchiveDashboard, Follow, type DashboardReport, type Navigate } from "./dashboard";
import { changeFeedPath, changedMessagesPath, dashboardPath, messageInTopic, readerNavigation, readRoute, recordingPath,
  sharedMediaPath, tagSearchPath, viewerMessagePath, viewerPath, viewerSearchPath, type ChatFolder } from "./reader-route";
import { readerEntries, readerFocusKey, restoreReaderFocus } from "./reader-history";
import { type TagSearch } from "./search-tag";
import { PaneResize } from "./pane-resize";
import { fitPanes, overlayDetailsWidth, paneLimits, readPaneWidths, savePaneWidths, type ViewerPane } from "./pane-widths";
import { DisplayTimeProvider, useDisplayTime } from "./display-time";
import { peerKind } from "./timeline-groups";
import { ChangedMessages } from "./changed-messages";
import { ChatActionsMenu, ViewerMenu, type ViewerSetting } from "./viewer-menu";
import { PreviewDialog } from "./own-message-preview";
import { useRouteOverlay } from "./viewer-overlays";
import { ArchiveStatistics } from "./archive-statistics";
import { ArchiveAudio } from "./archive-audio";
import { ArchiveChanges } from "./archive-changes";
import { ChatExportDialog } from "./chat-export";
import { plainWallpaper, WallpaperSettings } from "./reader-wallpaper";
import { browserNotificationService, readerNotifications, requestReaderNotifications } from "./reader-notifications";
import { useReaderPreference } from "./reader-personal-settings";
import { appendChatRoster, refreshChatRoster } from "./chat-roster";
import { ArchivedChatsEntry, ChatFolderTabs, ChatListBack, EmptyChatList } from "./chat-folder-navigation";
import { coalescedReaderRead, readerRequests } from "./reader-requests";
import { rememberDeletedExpansion, type DeletedMessageExpansions } from "./deleted-message-expansion";
import { captureGalleryPosition, type GalleryPosition } from "./shared-media";
import { OpenMessageLink } from "./message-link";
import { ViewerAccess, ViewerThumbnailAccess, useViewerAdministrator } from "./viewer-access";
import { WorkspaceBrand, WorkspaceNavigation } from "./workspace-navigation";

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
    const focus = readerFocusKey(trigger);
    const position: EntryPosition = { focus, scroll: body?.scrollTop ?? 0, chats: chats?.scrollTop ?? 0,
      rosterDepth: chats?.querySelectorAll("[data-roster-chat]").length ?? 0 };
    const gallery = document.querySelector<HTMLElement>("[data-gallery]");
    if (gallery?.clientHeight) position.gallery = captureGalleryPosition(gallery);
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

  const openMessageLink = useCallback((handle: MessageLinkHandle, path: string) => {
    const current = navigation.current();
    if (current.kind !== "message-link" || current.handle !== handle) return;
    setDestination({ route: navigation.replace(path, history.state) });
  }, [navigation]);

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

  return { route: destination.route, position: destination.position, navigate, returnTo, openMessageLink };
}

export function Reader({ session, lock }: { session: ViewerSession; lock: () => void }) {
  return <ViewerAccess.Provider value={session.kind}>
    <ViewerThumbnailAccess.Provider value={session.kind === "reader" ? { grant: session.bearer, lock } : null}>
      <DisplayTimeProvider>{zoneControl => <ReaderSession grant={session.bearer}
        readerName={session.kind === "reader" ? session.name : null} lock={lock} zoneControl={zoneControl} />}</DisplayTimeProvider>
    </ViewerThumbnailAccess.Provider>
  </ViewerAccess.Provider>;
}

function ReaderSession({ grant, readerName, lock, zoneControl }: {
  grant: BrowserGrant; readerName: string | null; lock: () => void; zoneControl: ReactNode;
}) {
  const administrator = useViewerAdministrator();
  const mediaClient = useMediaClient(administrator ? grant : null);
  const mediaReady = administrator && mediaClient === "ready";
  const { route, position, navigate, returnTo, openMessageLink } = useNavigation();
  const [dashboardReport, setDashboardReport] = useState<DashboardReport | null>(null);
  const dashboard = dashboardReport?.sample;
  const [sharedAccounts, setSharedAccounts] = useState<ReaderAccount[] | null>(null);
  const dashboardRead = useRef<(() => void) | null>(null);
  const [dashboardError, setDashboardError] = useState("");
  const [dashboardHeartbeat, setDashboardHeartbeat] = useState(0);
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
  const wallpaperPreference = useReaderPreference(grant, loadWallpaper, lock);
  const notificationPreference = useReaderPreference(grant, loadNotifications, lock);
  const wallpaper = wallpaperPreference.value;
  const notifications = notificationPreference.value?.enabled ?? null;
  const [statisticsPreference, setStatisticsPreference] = useState<StatisticsPreference>({ hide_menu: false, refresh_minutes: 0 });
  const [openedSettings, setSettings] = useRouteOverlay<{ section: ViewerSetting; trigger: HTMLButtonElement | null }>(route);
  const settings = openedSettings?.section;
  const [settingsSave, setSettingsSave] = useState(false);
  const [settingsError, setSettingsError] = useState("");
  const [notificationUnavailable, setNotificationUnavailable] = useState(false);
  const [notificationService] = useState(browserNotificationService);
  const notificationDelivery = useMemo(() => readerNotifications(notificationService, () => setNotificationUnavailable(true)), [notificationService]);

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
            if (event.resource !== "work") {
              const account = event.account;
              setViewerChanges(previous => ({
                global: account === null ? Math.max(previous.global, ...previous.accounts.values()) + 1 : previous.global,
                accounts: account === null ? new Map() : new Map(previous.accounts).set(account,
                  Math.max(previous.global, previous.accounts.get(account) ?? 0) + 1),
              }));
            }
            notificationDelivery.committed(event);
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
    document.addEventListener("visibilitychange", notificationDelivery.visibilityChanged);
    return () => document.removeEventListener("visibilitychange", notificationDelivery.visibilityChanged);
  }, [notificationDelivery]);

  useEffect(() => {
    const failed = (failure: unknown) => {
      if (isLocked(failure)) lock();
      else setDashboardError(administrator ? "Could not refresh account status." : "Could not refresh shared archives.");
    };
    const read = administrator
      ? coalescedReaderRead(signal => loadDashboard(grant, signal), sample => {
        setDashboardReport({ sample, receivedAt: performance.now() });
        setDashboardError("");
      }, failed)
      : coalescedReaderRead(signal => loadAccounts(grant, signal), accounts => {
        setSharedAccounts(accounts);
        setDashboardError("");
      }, failed);
    dashboardRead.current = read.refresh;
    return () => { dashboardRead.current = null; read.close(); };
  }, [administrator, grant, lock]);

  useEffect(() => {
    dashboardRead.current?.();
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

  const status = route.kind === "viewer" ? dashboard?.accounts.find(item => item.id === route.account) : undefined;
  const account = status ?? (route.kind === "viewer" ? sharedAccounts?.find(item => item.id === route.account) : undefined);
  const viewerTick = route.kind === "viewer" ? viewerChanges.accounts.get(route.account) ?? viewerChanges.global : 0;
  const viewer = route.kind === "viewer";
  const notificationAccount = account?.id ?? null;
  useLayoutEffect(() => {
    notificationDelivery.configure(notificationAccount, notifications === true && !notificationUnavailable);
    return () => notificationDelivery.configure(null, false);
  }, [notificationAccount, notificationDelivery, notifications, notificationUnavailable]);
  function openSettings(section: ViewerSetting, item: HTMLButtonElement) {
    const trigger = item.closest(".action-menu")?.querySelector<HTMLButtonElement>("button[aria-haspopup='menu']") ?? null;
    setSettingsError("");
    setSettings({ section, trigger });
  }

  async function saveWallpaper(value: Wallpaper) {
    setSettingsSave(true);
    setSettingsError("");
    try {
      await writeReaderPersonalSetting(grant, { kind: "wallpaper", value });
      wallpaperPreference.replace(value);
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
      notificationPreference.replace({ enabled });
      setNotificationUnavailable(false);
    } catch (failure: unknown) {
      if (isLocked(failure)) lock();
      else setSettingsError("Could not save the notification preference.");
    } finally { setSettingsSave(false); }
  }

  const permission = notificationService.permission();
  const savedPreference = settings === "wallpaper" ? wallpaperPreference : notificationPreference;
  const workspaceClass = viewer ? "archive viewer-shell" : "archive workspace-shell";
  return <main className={workspaceClass}
    data-chat-open={viewer && account !== undefined && (route.chat !== null || route.statistics || route.changes === true)}
    data-search-open={viewer && route.search !== null}>
    <ArchiveAudio account={account?.id ?? null} grant={grant} ready={mediaReady} lock={lock}>
    <header className="masthead">
      <div className="masthead-brand">
        <WorkspaceBrand />
        <WorkspaceNavigation route={route} accounts={(administrator ? dashboard?.accounts : sharedAccounts) ?? []}
          administrator={administrator} navigate={navigate} />
      </div>
      <div className="session">
        <span className="workspace-label note">{readerName ?? "Local workspace"}</span>
        {connection === "Refresh needed" && <button className="quiet" onClick={() => setRetry(value => value + 1)}>Refresh archive</button>}
        {viewer && account ? <ViewerMenu route={route} readerName={readerName} mediaClient={mediaClient}
          account={account.id} navigate={navigate} hideStatistics={statisticsPreference.hide_menu}
          settings={openSettings} signOut={() => void lockTab()} /> : <>
          {administrator && <Follow to="/profile" navigate={navigate} className="quiet">Profile</Follow>}
          <button className="quiet" onClick={() => void lockTab()}>Sign out</button>
        </>}
      </div>
    </header>
    {viewer && account && <div className="viewer-account-bar">
      <Follow to="/" navigate={navigate} className="viewer-dashboard-back" focusKey="workspace-dashboard">Dashboard</Follow>
      <AccountIdentity account={account} />
      {status && (connection !== "Connected" || dashboardError
        ? <Follow to={dashboardPath(status.id)} navigate={navigate} focusKey="viewer-capture-status">Capture status may be stale</Follow>
        : <><CaptureStatus account={status} />
          {status.needs_attention && <Follow to={dashboardPath(status.id)} navigate={navigate} focusKey="viewer-capture-status">Review account activity</Follow>}</>)}
      {!administrator && <span className="note">Read-only access</span>}
    </div>}
    {!viewer && <div className="workspace-body">
      {error && <p className="error" role="alert">{error}</p>}
      {notice && <p className="note" role="status">{notice}</p>}
      {route.kind === "dashboard" && (administrator ? <Dashboard grant={grant} selected={route.selected} report={dashboardReport}
        stale={connection !== "Connected"} error={dashboardError} retry={() => setRetry(value => value + 1)}
        navigate={navigate} sequence={sequence} lock={lock} mediaReady={mediaReady} />
        : <SharedArchiveDashboard accounts={sharedAccounts} error={dashboardError} retry={() => setRetry(value => value + 1)} navigate={navigate} />)}
      {administrator && route.kind === "configuration" && <div className="configuration">
        <header className="page-heading"><h1 tabIndex={-1} data-page-heading>Configuration</h1></header>
        <div className="configuration-body">
          <nav className="configuration-nav dashboard-panel" aria-label="Configuration sections">
            <h2>Workspace settings</h2>
            <Follow to="/configuration/telegram-accounts" navigate={navigate} current={route.section === "telegram-accounts"}>Telegram accounts</Follow>
            <Follow to="/configuration/capture-policy" navigate={navigate} current={route.section === "capture-policy"}>Capture policy</Follow>
            <Follow to="/configuration/local-readers" navigate={navigate} current={route.section === "local-readers"}>Local readers</Follow>
            <Follow to="/configuration/archive-connections" navigate={navigate} current={route.section === "archive-connections"}>Archive connections</Follow>
            <Follow to="/configuration/storage" navigate={navigate} current={route.section === "storage"}>Storage</Follow>
          </nav>
          <div className="configuration-panel dashboard-panel">
            {route.section === "telegram-accounts" && <TelegramSettings grant={grant} cursor={sequence} lock={lock}
              selected={route.account} navigate={navigate} />}
            {route.section === "capture-policy" && <Discovery key={route.account ?? "all"} grant={grant} sequence={sequence}
              lock={lock} initialAccount={route.account ?? null} navigate={navigate} />}
            {route.section === "local-readers" && <LocalReaderSettings grant={grant} lock={lock} />}
            {route.section === "archive-connections" && <ArchiveConnectionSettings grant={grant} lock={lock} />}
            {route.section === "storage" && <ArchiveStorage grant={grant} sequence={sequence} lock={lock}
              statistics={statisticsPreference}
              onStatisticsPreference={change => setStatisticsPreference(previous => ({ ...previous, ...change }))} />}
          </div>
        </div>
      </div>}
      {administrator && route.kind === "profile" && <div className="configuration">
        <AdministratorProfile grant={grant} lock={lock} />
      </div>}
      {route.kind === "message-link" && <OpenMessageLink key={route.handle + location.search} grant={grant} handle={route.handle} lock={lock}
        open={openMessageLink} selection={route.selection} mediaReady={mediaReady} />}
      {(route.kind === "missing" || !administrator && (route.kind === "configuration" || route.kind === "profile")) && <MissingArchive navigate={navigate} />}
    </div>}
    {viewer && (account
      ? <Viewer key={route.account} route={route} accountName={account.name} status={status} position={position} navigate={navigate} returnTo={returnTo} grant={grant} tick={viewerTick} lock={lock} zoneControl={zoneControl}
        wallpaper={wallpaper ?? plainWallpaper} mediaReady={mediaReady} mediaUnavailable={administrator && mediaClient === "unavailable"}
        hideStatistics={statisticsPreference.hide_menu} statisticsRefresh={statisticsPreference.refresh_minutes}
        notice={error || notice} deletedExpansions={{ opened: openedDeletions, remember: rememberDeletion }} />
      : <div className="unavailable-viewer">
        {dashboard || sharedAccounts ? <MissingArchive navigate={navigate} /> : dashboardError
          ? <p role="alert">{dashboardError} <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>
          : <p role="status">Opening account archive…</p>}
      </div>)}
    <footer className="workspace-footer">
      <span className="connection" data-connected={connection === "Connected"} role="status">
        {{ Connected: "Archive worker online", Connecting: "Connecting to archive worker",
          Reconnecting: "Reconnecting to archive worker", "Refresh needed": "Archive updates need a refresh" }[connection]}
      </span>
    </footer>
    {viewer && openedSettings && <ReaderSettingsDialog title={settings === "wallpaper" ? "Wallpaper" : "Notifications"}
      trigger={openedSettings.trigger} close={() => setSettings(null)}>
      {savedPreference.failed && <p role="alert" className="error">
        {settings === "wallpaper" ? "Could not load the saved wallpaper." : "Could not load the notification preference."}
        <button type="button" className="quiet" onClick={savedPreference.retry}>Retry</button></p>}
      {settings === "wallpaper" && <>
        {wallpaper ? <WallpaperSettings saved={wallpaper} saving={settingsSave} save={value => void saveWallpaper(value)} />
          : !wallpaperPreference.failed && <p className="note" role="status">Loading wallpaper…</p>}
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
        {notifications === null && !notificationPreference.failed && <p role="status">Loading notification preference…</p>}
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

function Viewer({ route, accountName, status, position, navigate, returnTo, grant, tick, lock, mediaReady, mediaUnavailable, notice, zoneControl, wallpaper, hideStatistics, statisticsRefresh,
  deletedExpansions }: {
  route: Extract<ReturnType<typeof readRoute>, { kind: "viewer" }>;
  accountName: string; status: DashboardSample["accounts"][number] | undefined;
  position: EntryPosition | undefined;
  navigate: Navigate; returnTo: (path: string, focus: string) => void; grant: BrowserGrant; tick: number; lock: () => void;
  mediaReady: boolean; mediaUnavailable: boolean;
  notice: string; zoneControl: ReactNode; wallpaper: Wallpaper; hideStatistics: boolean; statisticsRefresh: StatisticsRefreshMinutes;
  deletedExpansions: DeletedMessageExpansions;
}) {
  const { dateTime } = useDisplayTime();
  const administrator = useViewerAdministrator();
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
  const [groupsError, setGroupsError] = useState(false);
  const groupsRead = useRef<(() => void) | null>(null);
  const roster = rosters.get(folder) ?? null;
  const rosterChat = roster?.chats.find(item => item.chat === chat);
  const restoreDepth = position?.rosterDepth ?? 0;
  const [searchOpened, setSearchOpened] = useState<{ chat: ChatScope["chat"] | null; search: NonNullable<typeof search> } | null>(null);
  const [lastFilter, setLastFilter] = useState<{ chat: ChatScope["chat"]; kind: NonNullable<typeof filter>; back: string; folder: ChatFolder } | null>(null);
  const [visitedFeeds, setVisitedFeeds] = useState<{ account?: ChangeFeedView; chat?: ChangeFeedView }>({});
  const [selectedHit, setSelectedHit] = useState<Hit | null>(null);
  const [expandedTranscripts, setExpandedTranscripts] = useState(new Set<ChatScope["chat"]>());
  const [exportChat, setExportChat] = useRouteOverlay<HTMLButtonElement>(route);
  const [cleanupChat, setCleanupChat] = useRouteOverlay<HTMLButtonElement>(route);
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
    const read = coalescedReaderRead(signal => loadChatGroups(grant, account, signal), result => {
      setGroups(result);
      setGroupsError(false);
    }, failure => {
      if (isLocked(failure)) lock();
      else setGroupsError(true);
    });
    groupsRead.current = read.refresh;
    return () => { groupsRead.current = null; read.close(); };
  }, [account, grant, lock]);

  useEffect(() => {
    groupsRead.current?.();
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
        <ChatFolderTabs account={account} folder={folder} groups={groups} navigate={navigate} returnTo={returnTo} />
        {groupsError && <p role="status" className="note">Could not refresh Telegram folders.{" "}
          <button className="quiet" onClick={() => groupsRead.current?.()}>Retry folders</button></p>}
      </div>
      <div className="chat-roster">
        {folder === null && groups && <ArchivedChatsEntry account={account} count={groups.archived_count} navigate={navigate} />}
        {rosterError && <p role="alert" className="error">Could not load this account’s chats. <button className="quiet" onClick={() => void rosterAction.current?.(rosterError)}>Retry</button></p>}
        {!roster && !rosterError && <p className="note" role="status">Loading chats…</p>}
        <ul>{roster?.chats.map(item => <li key={item.chat} data-roster-chat={item.chat}>
          <Follow to={viewerPath(account, item.chat, undefined, folder)} navigate={navigate} className="chat" current={item.chat === chat} focusKey={`chat-${item.chat}`}>
            <span className="avatar" data-chat-color={item.chat % 3} aria-hidden="true">{item.name.trim().slice(0, 2).toLocaleUpperCase()}</span>
            <span className="chat-label"><strong>{item.name}</strong>
              <span className="chat-preview" title={item.preview ?? undefined}>{item.preview ?? peerKind(item.peer_kind)}</span>
              {item.source_time !== null && <small>{dateTime(item.source_time)}</small>}
            </span>
          </Follow>
        </li>)}</ul>
        {roster?.chats.length === 0 && <EmptyChatList account={account} folder={folder} navigate={navigate} />}
        {roster?.next && <button className="quiet" ref={nextPage} aria-disabled={rosterBusy} onClick={() => void rosterAction.current?.("more")}>More chats</button>}
      </div>
      <div className="rail-actions">{zoneControl}{administrator && <Follow to={dashboardPath(account)} navigate={navigate} className="quiet">Capture status</Follow>}</div>
    </nav>
    <div className="reader-body" data-active-view={search ? "search" : "archive"}>
      {notice && <p className="note replay-notice" role="status">{notice}</p>}
      {scope && <div className="reader-conversation" hidden={search !== null || filter !== null || statistics || changes}>
        <div className="conversation-toolbar">
          <ChatListBack scope={scope} folder={folder} returnTo={returnTo} />
          <Follow to={searchPath("chat")} navigate={navigate} className="quiet" focusKey="chat-search">{topic ? "Search this topic" : "Search this chat"}</Follow>
          <ChatActionsMenu key={scope.chat} route={route} scope={scope} folder={folder} back={conversationPath} grant={grant}
            lock={lock} sequence={tick} navigate={navigate} statisticsPath={hideStatistics ? undefined : viewerQuery("view=statistics")}
            openExport={setExportChat} openCleanup={setCleanupChat}
            expandTranscripts={expandTranscripts} toggleTranscripts={() => setExpandedTranscripts(current => {
              const next = new Set(current);
              if (next.has(scope.chat)) next.delete(scope.chat);
              else next.add(scope.chat);
              return next;
            })} />
        </div>
        {mediaUnavailable && <p className="note replay-notice" role="status">
          Media previews and downloads are unavailable in this tab.{" "}
          <button className="quiet" onClick={() => location.reload()}>Reload and sign in</button>
        </p>}
        <Conversation key={`${chat}:${topic ?? ""}:${message ?? ""}:${recording ?? ""}:${observation ?? ""}`}
          grant={grant} scope={scope} route={route} sequence={tick} active={!search && !filter && !statistics && !changes}
          lock={lock} mediaReady={mediaReady} wallpaper={wallpaper} message={message} recording={recording} observation={observation}
          topic={topic} expandTranscripts={expandTranscripts}
          hit={hit} restore={position?.anchor} restoringEntry={position !== undefined} deletedExpansions={deletedExpansions}
          gallery={route.gallery === true} restoreGallery={position?.gallery}
          reportContext={setDetailsOpen}
          resize={<PaneResize pane="details" value={sizes.details} limits={paneLimits("details", available, sizes.chats)}
            resize={width => resize("details", width)} />}
          openChat={chatId => navigate(viewerPath(account, chatId, undefined, folder))}
          openExport={setExportChat}
          openChanges={() => navigate(changeFeedPath(account, scope.chat, folder))}
          openGallery={() => navigate(sharedMediaPath(conversationPath))} closeGallery={() => navigate(conversationPath)}
          openTopic={id => navigate(viewerPath(account, scope.chat, { kind: "topics", id }, folder))}
          openAllMessages={() => returnTo(viewerPath(account, scope.chat, undefined, folder), "chat-search")}
          openHistoryFilter={kind => navigate(changedMessagesPath(conversationPath, kind))}
          openRecording={(anchor, id, sourceTopic) => navigate(messageInTopic(recordingPath(account, anchor.chat, anchor.message, id, folder),
            sourceTopic))}
          tagLink={{ path: token => tagSearchPath(conversationPath, { token, scope: "chat" }), navigate }}
          openMessage={(anchor, sourceTopic) => navigate(viewerMessagePath(account, anchor, folder, sourceTopic))} />
      </div>}
      {administrator && scope && exportChat && !search && !filter && !statistics && !changes &&
        <ChatExportDialog grant={grant} scope={scope} mediaReady={mediaReady} signIn={lock} trigger={exportChat}
          close={() => setExportChat(null)} />}
      {administrator && scope && cleanupChat && !search && !filter && !statistics && !changes &&
        <PreviewDialog cleanup grant={grant} scope={scope} group={rosterChat?.name ?? "Selected chat"}
          account={rosterChat?.account_name ?? ""} lock={lock} trigger={cleanupChat} close={() => setCleanupChat(null)} />}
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
      {!search && !scope && !statistics && !changes && <section className="reader-welcome account-landing">
        <header className="page-heading"><div><h1 tabIndex={-1} data-page-heading>{accountName}</h1>
          <p className="note">{status ? `${status.selected_chats} selected ${status.selected_chats === 1 ? "chat" : "chats"} · Account archive` : "Shared archive"}</p>
        </div></header>
        <section><h2>Choose a chat</h2><p>Open a conversation from the chat list to read its captured messages, attachments and edits.</p></section>
        {status?.last_capture_at && <section><h2>Latest capture</h2>
          <p><time dateTime={status.last_capture_at}>{dateTime(Date.parse(status.last_capture_at) / 1000)}</time></p>
          <Follow to={dashboardPath(account)} navigate={navigate} focusKey="landing-activity">View account activity</Follow>
        </section>}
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
            item.topic ?? ((openedSearch.search === "chat" || openedTag?.scope === "chat") && item.anchor.chat === chat ? topic : undefined)))}
          openAnchor={anchor => navigate(viewerMessagePath(account, anchor, folder,
            anchor.topic ?? (openedSearch.search === "chat" && anchor.chat === chat ? topic : undefined)))} open={result => {
            setSelectedHit(result);
            navigate(viewerMessagePath(account, result.anchor, folder, result.topic ??
              ((openedSearch.search === "chat" || openedTag?.scope === "chat") && result.anchor.chat === chat ? topic : undefined)));
          }} />
      </div>}
    </div>
  </div>;
}
