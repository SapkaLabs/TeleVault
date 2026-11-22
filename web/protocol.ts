import { z } from "zod/mini";

export const accountId = z.int().brand<"AccountId">();
export const chatId = z.int().brand<"ChatId">();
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
export type BrowserGrant = z.infer<typeof bearer>;

export class HttpError extends Error {
  constructor(public readonly status: number) {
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
  if (!response.ok) throw new HttpError(response.status);
  return response;
}

export function auth(grant: BrowserGrant) {
  return { Authorization: `Bearer ${grant}` };
}

function conversationPath(scope: ChatScope) {
  return `/api/v1/accounts/${scope.account}/chats/${scope.chat}`;
}

const challenge = z.object({ code: z.string().check(z.regex(/^[0-9]{8}$/)) });
const authorizedTab = z.object({ bearer });
const hex = (bytes: Uint8Array) => Array.from(bytes, byte => byte.toString(16).padStart(2, "0")).join("");

export async function authorize(path: string, showCode: (code: string) => void, signal: AbortSignal) {
  const navigation = /^\/open\/([a-f0-9]{32})$/.exec(path)?.[1];
  if (!navigation) throw new HttpError(401);
  const random = crypto.getRandomValues(new Uint8Array(32));
  const proof = hex(random);
  const proof_digest = hex(new Uint8Array(await crypto.subtle.digest("SHA-256", random)));
  random.fill(0);
  const post = (endpoint: string, body: object) => request(endpoint, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
    signal,
  });
  const registration = await post("/api/v1/access/challenge", { navigation, proof_digest });
  showCode(challenge.parse(await registration.json()).code);
  while (!signal.aborted) {
    await new Promise<void>(resolve => setTimeout(resolve, 700));
    const response = await post("/api/v1/access/bootstrap", { navigation, proof });
    if (response.status !== 202) return authorizedTab.parse(await response.json()).bearer;
  }
  throw signal.reason;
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

export async function followChanges({
  grant, mark, signal, connected, changed,
}: {
  grant: BrowserGrant;
  mark: ReplayCursor;
  signal: AbortSignal;
  connected: () => void;
  changed: (position: ReplayCursor) => Promise<void>;
}) {
  const query = new URLSearchParams({
    archive: mark.archive, epoch: mark.epoch,
    workspace: String(mark.workspace), sequence: String(mark.sequence),
  });
  const response = await request(`/api/v1/events?${query}`, { headers: auth(grant), signal }).catch((failure: unknown) => {
    if (failure instanceof HttpError && failure.status === 410) throw new ReplayReset();
    throw failure;
  });
  if (!response.body) throw new Error("Browser does not support live updates.");

  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = "";
  let last = mark.sequence;
  try {
    connected();
    while (!signal.aborted) {
      const chunk = await reader.read();
      if (chunk.done) break;
      buffer += chunk.value;
      let boundary = buffer.indexOf("\n\n");
      while (boundary >= 0) {
        if (boundary > 16_384) throw new Error("Browser event exceeded the size limit.");
        const frame = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        if (frame.startsWith("event: resnapshot\n")) throw new ReplayReset();
        if (frame.startsWith("event: archive\n")) {
          const data = frame.split("\n").find(line => line.startsWith("data: "));
          const event = notification.parse(JSON.parse(data?.slice(6) ?? "null"));
          const position = event.cursor;
          if (position.archive !== mark.archive || position.epoch !== mark.epoch || position.workspace !== mark.workspace) {
            throw new ReplayReset();
          }
          if (position.sequence > last) {
            await changed(position);
            last = position.sequence;
          }
        }
        boundary = buffer.indexOf("\n\n");
      }
      if (buffer.length > 16_384) throw new Error("Invalid browser event.");
    }
  } finally {
    await reader.cancel().catch(() => undefined);
  }
}
