import { MenuCommand } from "./action-menu";
import { Follow, type Navigate } from "./dashboard";
import type { ChatScope } from "./protocol";
import { changeFeedPath, configurationPath, dashboardPath, viewerPath } from "./reader-route";
import { useViewerAdministrator } from "./viewer-access";

export type ViewerSetting = "wallpaper" | "notifications";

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
      <Follow to={configurationPath("telegram-accounts", account)} navigate={navigate} menu>Configuration</Follow>
      <Follow to="/profile" navigate={navigate} menu>Profile</Follow>
    </>}
    <MenuCommand onClick={signOut}>Sign out</MenuCommand>
  </>;
}
