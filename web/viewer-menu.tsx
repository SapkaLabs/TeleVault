import { ActionMenu, MenuCommand } from "./action-menu";
import { ChangedMessageMenuLinks } from "./changed-messages";
import { Follow, type Navigate } from "./dashboard";
import type { MediaClientState } from "./media";
import type { BrowserGrant, ChatScope } from "./protocol";
import { changeFeedPath, configurationPath, dashboardPath, viewerPath, type ChatFolder, type ReaderRoute } from "./reader-route";
import { useViewerAdministrator } from "./viewer-access";

export type ViewerSetting = "wallpaper" | "notifications";

export function ViewerMenu({ route, readerName, mediaClient, ...items }: Parameters<typeof ViewerMenuItems>[0] & {
  route: ReaderRoute; readerName: string | null; mediaClient: MediaClientState;
}) {
  const administrator = useViewerAdministrator();
  const downloads = {
    ready: "Original downloads allowed",
    connecting: "Preparing downloads",
    unavailable: "Downloads unavailable in this tab",
  }[mediaClient];
  const description = administrator ? `Local administrator · ${downloads}` : `${readerName} · Read-only access · Downloads disabled`;
  return <ActionMenu label="Viewer menu" route={route} description={description}>
    <ViewerMenuItems {...items} />
  </ActionMenu>;
}

export function ViewerMenuItems({ account, navigate, hideStatistics, settings, signOut }: {
  account: ChatScope["account"]; navigate: Navigate; hideStatistics: boolean;
  settings: (section: ViewerSetting, trigger: HTMLButtonElement) => void; signOut: () => void;
}) {
  const administrator = useViewerAdministrator();
  return <>
    <Follow to={changeFeedPath(account)} navigate={navigate} menu>What changed</Follow>
    <MenuCommand opensDialog onClick={event => settings("wallpaper", event.currentTarget)}>Themes and wallpaper</MenuCommand>
    <MenuCommand opensDialog onClick={event => settings("notifications", event.currentTarget)}>Notifications</MenuCommand>
    <Follow to="/" navigate={navigate} menu>Dashboard</Follow>
    {!hideStatistics && <Follow to={viewerPath(account) + "?view=statistics"} navigate={navigate} menu>Statistics</Follow>}
    {administrator && <>
      <Follow to={dashboardPath(account)} navigate={navigate} menu>Archive status</Follow>
      <Follow to={configurationPath("capture-policy", account)} navigate={navigate} menu>Find a chat to clean up</Follow>
      <Follow to={configurationPath("telegram-accounts", account)} navigate={navigate} menu>Configuration</Follow>
      <Follow to="/profile" navigate={navigate} menu>Profile</Follow>
    </>}
    <MenuCommand onClick={signOut}>Sign out</MenuCommand>
  </>;
}

export function ChatActionsMenu({ route, scope, folder, back, statisticsPath, grant, lock, sequence, navigate,
  expandTranscripts, toggleTranscripts, openExport, openCleanup }: {
  route: ReaderRoute; scope: ChatScope; folder: ChatFolder; back: string; statisticsPath?: string;
  grant: BrowserGrant; lock: () => void; sequence: number; navigate: Navigate;
  expandTranscripts: boolean; toggleTranscripts: () => void; openExport: (trigger: HTMLButtonElement) => void;
  openCleanup?: (trigger: HTMLButtonElement) => void;
}) {
  const administrator = useViewerAdministrator();
  return <ActionMenu label="More actions" route={route}>
    <Follow to={changeFeedPath(scope.account, scope.chat, folder)} navigate={navigate} menu>What changed in this chat</Follow>
    <ChangedMessageMenuLinks scope={scope} back={back} grant={grant} navigate={navigate} lock={lock} sequence={sequence} />
    {statisticsPath && <Follow to={statisticsPath} navigate={navigate} menu>Chat statistics</Follow>}
    {administrator && <MenuCommand opensDialog onClick={event => {
      const item = event.currentTarget;
      const trigger = item.closest(".action-menu")?.querySelector<HTMLButtonElement>("button[aria-haspopup='menu']") ?? item;
      openExport(trigger);
    }}>Export chat</MenuCommand>}
    {administrator && openCleanup && <MenuCommand opensDialog onClick={event => {
      const item = event.currentTarget;
      const trigger = item.closest(".action-menu")?.querySelector<HTMLButtonElement>("button[aria-haspopup='menu']") ?? item;
      openCleanup(trigger);
    }}>Delete messages from the chat</MenuCommand>}
    <MenuCommand onClick={toggleTranscripts}>{expandTranscripts ? "Collapse all transcripts" : "Expand all transcripts"}</MenuCommand>
  </ActionMenu>;
}
