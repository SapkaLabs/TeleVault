import { ActionMenu } from "./action-menu";
import { Follow, type Navigate } from "./dashboard";
import type { ReaderAccount } from "./reader-api";
import { configurationPath, viewerPath, type ReaderRoute } from "./reader-route";

export function WorkspaceBrand() {
  return <span className="wordmark"><span className="archive-mark" aria-hidden="true" />TeleVault</span>;
}

export function WorkspaceNavigation({ route, accounts, administrator, navigate }: {
  route: ReaderRoute; accounts: readonly ReaderAccount[]; administrator: boolean; navigate: Navigate;
}) {
  const selected = route.kind === "dashboard" ? route.selected
    : route.kind === "viewer" || route.kind === "configuration" ? route.account : null;
  const account = selected == null && accounts.length === 1 ? accounts[0] : accounts.find(item => item.id === selected);
  return <nav className="workspace-nav" aria-label="Workspace">
    <Follow to="/" navigate={navigate} current={route.kind === "dashboard"} focusKey="workspace-dashboard">Dashboard</Follow>
    {account ? <Follow to={viewerPath(account.id)} navigate={navigate} current={route.kind === "viewer" && route.account === account.id}
      focusKey="workspace-viewer">Viewer</Follow>
      : accounts.length > 0 && <ActionMenu label="Viewer" route={route} description="Choose an account archive">
        {accounts.map(item => <Follow key={item.id} to={viewerPath(item.id)} navigate={navigate} menu>{item.name}</Follow>)}
      </ActionMenu>}
    {administrator && <Follow to={configurationPath("telegram-accounts", route.kind === "viewer" ? account?.id : undefined)}
      navigate={navigate} current={route.kind === "configuration"} focusKey="workspace-configuration">Configuration</Follow>}
  </nav>;
}
