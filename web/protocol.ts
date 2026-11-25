import { z } from "zod/mini";

export const accountId = z.int().brand<"AccountId">();
export const chatId = z.int().brand<"ChatId">();
export const messageLinkHandle = z.string().check(z.regex(/^[a-f0-9]{32}$/i)).brand<"MessageLinkHandle">();
export type MessageLinkHandle = z.infer<typeof messageLinkHandle>;
const bearer = z.string().check(z.regex(/^[a-f0-9]{64}$/)).brand<"BrowserGrant">();
export const chatView = z.object({
  account: accountId,
  account_name: z.string(),
  chat: chatId,
  name: z.string(),
  selected: z.boolean(),
  desired_revision: z.int(),
  applied_revision: z.int(),
  peer_kind: z.nullable(z.enum(["person", "group", "channel"])),
});
const streamId = z.string().check(z.regex(/^[a-f0-9]{32}$/));
const cursor = z.object({
  archive: streamId,
  epoch: streamId,
  workspace: z.int().check(z.positive()),
  sequence: z.int().check(z.nonnegative()),
});
const notification = z.object({
  version: z.literal(1),
  cursor,
  account: z.nullable(accountId),
  resource: z.enum(["archive", "account", "work"]),
});
export const migrationView = z.object({
    predecessor: chatId,
    predecessor_name: z.string(),
    successor: z.nullable(chatId),
    successor_name: z.nullable(z.string()),
    state: z.enum(["verified", "inherited", "kept_unselected", "unverified", "needs_selection"]),
});
const snapshot = z.object({
  chats: z.array(chatView),
  messages: z.array(z.object({ id: z.int(), text: z.string(), source_chat: z.optional(chatId) })),
  migration: z.optional(migrationView),
  cursor,
});

export type Chat = z.infer<typeof chatView>;
export type ChatScope = Pick<Chat, "account" | "chat">;
export type Snapshot = z.infer<typeof snapshot>;
export type ReplayCursor = z.infer<typeof cursor>;
export type ArchiveNotification = z.infer<typeof notification>;
export type BrowserGrant = z.infer<typeof bearer>;
export type ViewerSession =
  | { kind: "administrator"; bearer: BrowserGrant }
  | { kind: "reader"; bearer: BrowserGrant; name: string };

export class HttpError extends Error {
  constructor(public readonly status: number, public readonly response?: Response) {
    super("TeleVault could not complete this request.");
  }
}

export async function request(path: string, options: RequestInit) {
  const response = await fetch(path, {
    ...options,
    credentials: "omit",
    redirect: "error",
    cache: "no-store",
    mode: "same-origin",
  });
  if (!response.ok) throw new HttpError(response.status, response);
  return response;
}

export function auth(grant: BrowserGrant) {
  return { Authorization: `Bearer ${grant}` };
}

function conversationPath(scope: ChatScope) {
  return `/api/v1/accounts/${scope.account}/chats/${scope.chat}`;
}

const authorizedTab = z.object({ bearer });
const authorizedReader = z.extend(authorizedTab, { name: z.string() });
const recoverySet = z.object({ codes: z.array(z.string()) });
const adminStatus = z.object({ configured: z.boolean() });

export async function administratorConfigured(signal: AbortSignal) {
  const response = await request("/api/v1/access/status", { signal });
  return adminStatus.parse(await response.json()).configured;
}

function postAccess(action: string, body: object) {
  return request(`/api/v1/access/${action}`, {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
  });
}

export async function signIn(password: string) {
  const response = await postAccess("login", { password });
  return authorizedTab.parse(await response.json()).bearer;
}

export async function signInAsReader(name: string, password: string) {
  const response = await postAccess("reader-login", { name, password });
  return authorizedReader.parse(await response.json());
}
export async function configureAdministrator(password: string, setupToken: string) {
  const response = await postAccess("setup", { password, setup_token: setupToken });
  return recoverySet.parse(await response.json()).codes;
}

export async function recoverAdministrator(password: string, code: string) {
  const response = await postAccess("recover", { password, code });
  return recoverySet.parse(await response.json()).codes;
}

export async function rotateRecoveryCodes(grant: BrowserGrant) {
  const response = await request("/api/v1/access/recovery-codes", { method: "POST", headers: auth(grant) });
  return recoverySet.parse(await response.json()).codes;
}

export async function loadSnapshot(grant: BrowserGrant, scope: ChatScope | null, signal: AbortSignal) {
  const path = scope ? conversationPath(scope) : "/api/v1/archive";
  const response = await request(path, { headers: auth(grant), signal });
  return snapshot.parse(await response.json());
}

export async function setSelection(grant: BrowserGrant, scope: ChatScope, selected: boolean, expectedRevision: number) {
  await request(`${conversationPath(scope)}/selection`, {
    method: "PUT",
    headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ selected, expected_revision: expectedRevision }),
  });
}

export async function revoke(grant: BrowserGrant) {
  await request("/api/v1/access", { method: "DELETE", headers: auth(grant) });
}

export class ReplayReset extends Error {
  constructor() { super("The retained event window requires a fresh snapshot."); }
}

const replayIdleMs = 30_000;

export async function followChanges({
  grant, mark, signal, connected, changed, heartbeat,
}: {
  grant: BrowserGrant;
  mark: ReplayCursor;
  signal: AbortSignal;
  connected: () => void;
  changed: (event: ArchiveNotification) => Promise<void>;
  heartbeat?: () => void;
}) {
  const query = new URLSearchParams({
    archive: mark.archive, epoch: mark.epoch,
    workspace: String(mark.workspace), sequence: String(mark.sequence),
  });
  const idle = new AbortController();
  const attempt = AbortSignal.any([signal, idle.signal]);
  let deadline: ReturnType<typeof setTimeout> | undefined;
  let reader: ReadableStreamDefaultReader<string> | undefined;
  let buffer = "";
  let last = mark.sequence;
  let started = false;

  function expectFrame() {
    clearTimeout(deadline);
    deadline = setTimeout(() => idle.abort(new Error("Live archive updates timed out.")), replayIdleMs);
  }

  function received() {
    expectFrame();
    if (!started) {
      started = true;
      connected();
    }
  }

  expectFrame();
  try {
    const response = await request(`/api/v1/events?${query}`, { headers: auth(grant), signal: attempt }).catch((failure: unknown) => {
      if (failure instanceof HttpError && failure.status === 410) throw new ReplayReset();
      throw failure;
    });
    if (!response.body) throw new Error("Browser does not support live updates.");
    reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    while (true) {
      attempt.throwIfAborted();
      const chunk = await reader.read();
      attempt.throwIfAborted();
      if (chunk.done) break;
      buffer += chunk.value;
      let boundary = buffer.indexOf("\n\n");
      while (boundary >= 0) {
        attempt.throwIfAborted();
        if (boundary > 16_384) throw new Error("Browser event exceeded the size limit.");
        const frame = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        if (frame === ": connected") {
          received();
          heartbeat?.();
        }
        if (frame.startsWith("event: resnapshot\n")) throw new ReplayReset();
        if (frame.startsWith("event: archive\n")) {
          const data = frame.split("\n").find(line => line.startsWith("data: "));
          const event = notification.parse(JSON.parse(data?.slice(6) ?? "null"));
          const position = event.cursor;
          if (position.archive !== mark.archive || position.epoch !== mark.epoch || position.workspace !== mark.workspace) {
            throw new ReplayReset();
          }
          received();
          if (position.sequence > last) {
            await changed(event);
            last = position.sequence;
          }
        }
        boundary = buffer.indexOf("\n\n");
      }
      if (buffer.length > 16_384) throw new Error("Invalid browser event.");
    }
  } finally {
    clearTimeout(deadline);
    await reader?.cancel().catch(() => undefined);
  }
}
