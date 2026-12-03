import { Follow, type Navigate } from "./dashboard";
import { type ChatScope } from "./protocol";
import { type ChatGroups } from "./reader-api";
import { configurationPath, viewerPath, type ChatFolder } from "./reader-route";
import { useViewerAdministrator } from "./viewer-access";

function chatCount(count: number) {
  return `${count.toLocaleString()} ${count === 1 ? "chat" : "chats"}`;
}

export function ChatListBack({ scope, folder, returnTo }: {
  scope: ChatScope; folder: ChatFolder; returnTo: (path: string, focus: string) => void;
}) {
  return <Follow to={viewerPath(scope.account, null, undefined, folder)} className="quiet compact-back" focusKey="compact-chat-back"
    navigate={path => returnTo(path, `chat-${scope.chat}`)}>Back to chats</Follow>;
}

export function EmptyChatList({ account, folder, navigate }: { account: ChatScope["account"]; folder: ChatFolder; navigate: Navigate }) {
  const administrator = useViewerAdministrator();
  if (folder !== null) return <p className="note">{folder === "archived"
    ? "No captured chats are in Telegram’s Archive." : "No captured chats in this folder."}</p>;
  return <>
    <p className="note">No chats are available in this list yet.</p>
    {administrator && <Follow to={configurationPath("capture-policy", account)} navigate={navigate}
      className="quiet" focusKey="discover-chats">Discover chats</Follow>}
  </>;
}

export function ChatFolderTabs({ account, folder, groups, navigate, returnTo }: {
  account: ChatScope["account"]; folder: ChatFolder; groups: ChatGroups | null;
  navigate: Navigate; returnTo: (path: string, focus: string) => void;
}) {
  const all = viewerPath(account);
  if (folder === "archived") return <div className="chat-folder-tabs">
    <Follow to={all} navigate={path => returnTo(path, "archive-search")}>‹ All chats</Follow>
    {groups && <span className="note">{chatCount(groups.archived_count)}</span>}
  </div>;
  if (folder === null && !groups?.folders.length) return null;
  return <div className="chat-folder-tabs" role="group" aria-label="Telegram folders">
    <Follow to={all} navigate={navigate} current={folder === null} focusKey="all-chats">All chats</Follow>
    {groups?.folders.map(group => <Follow key={group.id} to={viewerPath(account, null, undefined, group.id)}
      navigate={navigate} current={folder === group.id} focusKey={`folder-${group.id}`}>
      {group.emoji && <span aria-hidden="true">{group.emoji} </span>}{group.name}
      <span className="note"> {group.chat_count.toLocaleString()}
        <span className="visually-hidden"> {group.chat_count === 1 ? "chat" : "chats"}</span>
      </span>
    </Follow>)}
    {folder !== null && groups && !groups.folders.some(group => group.id === folder) &&
      <span className="note" role="status">This Telegram folder is unavailable.</span>}
  </div>;
}

export function ArchivedChatsEntry({ account, count, navigate }: {
  account: ChatScope["account"]; count: number; navigate: Navigate;
}) {
  if (count <= 0) return null;
  return <Follow className="archived-chats" to={viewerPath(account, null, undefined, "archived")} navigate={navigate} focusKey="archived-chats">
    Archived chats <span className="note" aria-hidden="true">{count.toLocaleString()}</span>
    <span className="visually-hidden"> {chatCount(count)}</span>
  </Follow>;
}
