import { accountId, chatId, type ChatScope } from "./protocol";

type Account = ChatScope["account"];
type Chat = ChatScope["chat"];
type Target = { kind: "messages" | "topics"; id: number };

export type ReaderRoute =
  | { kind: "dashboard"; selected: Account | null }
  | { kind: "configuration"; section: "telegram-accounts" | "capture-policy" | "storage" }
  | { kind: "profile" }
  | { kind: "viewer"; account: Account; chat: Chat | null; target: Target | null; search: "account" | "chat" | null }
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
  if (first === "configuration" && !third &&
      (second === "telegram-accounts" || second === "capture-policy" || second === "storage")) {
    return { kind: "configuration", section: second };
  }
  const account = positiveInteger(first);
  const chat = positiveInteger(second);
  const target = positiveInteger(fourth);
  if (account === null || (second !== undefined && chat === null) || rest.length > 0 ||
      (third !== undefined && (chat === null || (third !== "messages" && third !== "topics") || target === null))) {
    return { kind: "missing" };
  }
  const search = params.get("search");
  return {
    kind: "viewer", account: accountId.parse(account), chat: chat === null ? null : chatId.parse(chat),
    target: target !== null && (third === "messages" || third === "topics") ? { kind: third, id: target } : null,
    search: search === "account" || (search === "chat" && chat !== null) ? search : null,
  };
}

export function viewerPath(account: Account, chat: Chat | null = null, target?: Target) {
  if (chat === null) return `/${account}`;
  const path = `/${account}/${chat}`;
  return target ? `${path}/${target.kind}/${target.id}` : path;
}

export function dashboardPath(account: Account | null) {
  return account === null ? "/" : `/?account=${account}`;
}

export function readerNavigation(location: Pick<Location, "pathname" | "search" | "origin">, history: Pick<History, "pushState">) {
  const current = () => readRoute(location.pathname, location.search);
  return {
    current,
    open(path: string, state: unknown = null) {
      const destination = new URL(path, location.origin);
      if (destination.origin !== location.origin) throw new Error("Invalid archive destination");
      if (destination.pathname + destination.search !== location.pathname + location.search) {
        history.pushState(state, "", destination.pathname + destination.search);
      }
      return current();
    },
  };
}
