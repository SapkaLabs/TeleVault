import { accountId, chatId, messageLinkHandle, type ChatScope, type MessageLinkHandle } from "./protocol";
import { isSearchTag, type TagSearch } from "./search-tag";

type Account = ChatScope["account"];
type Chat = ChatScope["chat"];
type Target = { kind: "messages" | "topics"; id: number };
type AccountConfiguration = "telegram-accounts" | "capture-policy";
export type ChatFolder = "archived" | number | null;
export type MessageLinkSelection =
  | { kind: "observation"; observation: number }
  | { kind: "original"; observation: number; media: number };

export type ReaderRoute =
  | { kind: "dashboard"; selected: Account | null }
  | { kind: "configuration"; section: AccountConfiguration | "storage" | "local-readers" | "archive-connections"; account?: Account }
  | { kind: "profile" }
  | { kind: "message-link"; handle: MessageLinkHandle; selection?: MessageLinkSelection }
  | { kind: "viewer"; account: Account; chat: Chat | null; target: Target | null; search: "account" | "chat" | TagSearch | null;
      folder: ChatFolder; filter: "edited" | "deleted" | null; statistics: boolean; recording?: number;
      changes?: true; gallery?: true; observation?: number; topic?: number }
  | { kind: "missing" };

function positiveInteger(segment: string | undefined): number | null {
  if (!segment || !/^[1-9][0-9]*$/.test(segment)) return null;
  const value = Number(segment);
  return Number.isSafeInteger(value) ? value : null;
}

export function readRoute(path: string, query = ""): ReaderRoute {
  const params = new URLSearchParams(query);
  if (path === "/") {
    const selected = positiveInteger(params.get("account") ?? undefined);
    return { kind: "dashboard", selected: selected === null ? null : accountId.parse(selected) };
  }
  const [first, second, third, fourth, ...rest] = path.replace(/\/$/, "").slice(1).split("/");
  if (first === "profile" && !second) return { kind: "profile" };
  if (first === "message-links" && third === undefined) {
    const handle = messageLinkHandle.safeParse(second);
    const observation = positiveInteger(params.get("history") ?? undefined);
    const media = positiveInteger(params.get("original") ?? undefined);
    if (!handle.success || (params.has("history") && observation === null) ||
        (params.has("original") && (observation === null || media === null))) return { kind: "missing" };
    if (observation === null) return { kind: "message-link", handle: handle.data };
    const selection: MessageLinkSelection = media === null ? { kind: "observation", observation }
      : { kind: "original", observation, media };
    return { kind: "message-link", handle: handle.data, selection };
  }
  if (first === "configuration" && third === undefined) {
    if (second === "storage" || second === "local-readers" || second === "archive-connections")
      return { kind: "configuration", section: second };
    if (second === "telegram-accounts" || second === "capture-policy") {
      const requested = params.get("account");
      if (requested === null) return { kind: "configuration", section: second };
      const selected = positiveInteger(requested);
      return selected === null ? { kind: "missing" }
        : { kind: "configuration", section: second, account: accountId.parse(selected) };
    }
  }
  const account = positiveInteger(first);
  const chat = positiveInteger(second);
  const target = positiveInteger(fourth);
  if (account === null || (second !== undefined && chat === null) || rest.length > 0 ||
      (third !== undefined && (chat === null || (third !== "messages" && third !== "topics") || target === null))) {
    return { kind: "missing" };
  }
  const search = params.get("search");
  const token = params.get("tag");
  const tags: TagSearch | null = token !== null && isSearchTag(token) &&
      (search === "mine" || search === "all" || (search === "chat" && chat !== null)) ? { token, scope: search } : null;
  const folder = params.get("folder");
  const filter = params.get("show");
  const changes = third === undefined && params.get("view") === "changes";
  const gallery = chat !== null && params.get("view") === "media";
  const recording = third === "messages" ? positiveInteger(params.get("recording") ?? undefined) : null;
  const observation = third === "messages" && recording === null
    ? positiveInteger(params.get("history") ?? undefined) : null;
  const topic = third === "messages" ? positiveInteger(params.get("topic") ?? undefined) : null;
  return {
    kind: "viewer", account: accountId.parse(account), chat: chat === null ? null : chatId.parse(chat),
    target: target !== null && (third === "messages" || third === "topics") ? { kind: third, id: target } : null,
    search: changes || gallery ? null : tags ?? (search === "account" || (search === "chat" && chat !== null) ? search : null),
    folder: folder === "archived" ? "archived" : positiveInteger(folder ?? undefined),
    filter: !gallery && chat !== null && (filter === "edited" || filter === "deleted") ? filter : null,
    statistics: params.get("view") === "statistics",
    ...(recording === null ? {} : { recording }),
    ...(observation === null ? {} : { observation }),
    ...(changes ? { changes: true } : {}),
    ...(gallery ? { gallery: true } : {}),
    ...(topic === null ? {} : { topic }),
  };
}

export function viewerPath(account: Account, chat: Chat | null = null, target?: Target, folder: ChatFolder = null) {
  let path = chat === null ? `/${account}` : `/${account}/${chat}`;
  if (target) path += `/${target.kind}/${target.id}`;
  return folder === null ? path : `${path}?folder=${folder}`;
}

export function tagSearchPath(viewer: string, search: TagSearch) {
  const query = new URLSearchParams({ search: search.scope, tag: search.token });
  return viewer + (viewer.includes("?") ? "&" : "?") + query.toString();
}

export function viewerSearchPath(viewer: string, search: "account" | "chat") {
  return viewer + (viewer.includes("?") ? "&" : "?") + "search=" + search;
}

export function recordingPath(account: Account, chat: Chat, message: number, recording: number, folder: ChatFolder = null) {
  const path = viewerPath(account, chat, { kind: "messages", id: message }, folder);
  return path + (folder === null ? "?" : "&") + "recording=" + recording;
}

export function messageInTopic(path: string, topic: number | undefined) {
  return topic === undefined ? path : path + (path.includes("?") ? "&" : "?") + "topic=" + topic;
}

export function viewerMessagePath(account: Account, anchor: { chat: Chat; message: number }, folder: ChatFolder, topic?: number) {
  return messageInTopic(viewerPath(account, anchor.chat, { kind: "messages", id: anchor.message }, folder), topic);
}

export function changeFeedPath(account: Account, chat: Chat | null = null, folder: ChatFolder = null) {
  return viewerPath(account, chat, undefined, folder) + (folder === null ? "?" : "&") + "view=changes";
}

export function changedMessagesPath(path: string, filter: "edited" | "deleted") {
  return path + (path.includes("?") ? "&" : "?") + "show=" + filter;
}

export function sharedMediaPath(path: string) {
  return path + (path.includes("?") ? "&" : "?") + "view=media";
}

export function observationPath(account: Account, chat: Chat, message: number, observation: number, folder: ChatFolder = null) {
  return viewerPath(account, chat, { kind: "messages", id: message }, folder) +
    (folder === null ? "?" : "&") + "history=" + observation;
}

export function dashboardPath(account: Account | null) {
  return account === null ? "/" : `/?account=${account}`;
}

export function configurationPath(section: AccountConfiguration, account?: Account) {
  return `/configuration/${section}${account === undefined ? "" : `?account=${account}`}`;
}

export function archivedMessageLink(origin: string, handle: MessageLinkHandle) {
  return new URL(`/message-links/${handle}`, origin).href;
}

export function readerNavigation(location: Pick<Location, "pathname" | "search" | "origin">, history: Pick<History, "pushState" | "replaceState">) {
  const current = () => readRoute(location.pathname, location.search);
  function localPath(path: string) {
    const destination = new URL(path, location.origin);
    if (destination.origin !== location.origin) throw new Error("Invalid archive destination");
    return destination.pathname + destination.search;
  }
  return {
    current,
    open(path: string, state: unknown = null) {
      const destination = localPath(path);
      if (destination !== location.pathname + location.search) history.pushState(state, "", destination);
      return current();
    },
    replace(path: string, state: unknown) {
      history.replaceState(state, "", localPath(path));
      return current();
    },
  };
}
