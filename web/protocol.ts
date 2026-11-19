import { z } from "zod/mini";

export const accountId = z.int().brand<"AccountId">();
const chatId = z.int().brand<"ChatId">();
const bearer = z.string().check(z.regex(/^[a-f0-9]{64}$/)).brand<"BrowserGrant">();
const chat = z.object({
  account: accountId,
  account_name: z.string(),
  chat: chatId,
  name: z.string(),
  selected: z.boolean(),
});
const snapshot = z.object({
  chats: z.array(chat),
  messages: z.array(z.object({ id: z.int(), text: z.string() })),
  cursor: z.int().check(z.nonnegative()),
});

export type Chat = z.infer<typeof chat>;
export type ChatScope = Pick<Chat, "account" | "chat">;
export type Snapshot = z.infer<typeof snapshot>;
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

export async function authorize(bootstrap: string) {
  if (!bootstrap) throw new HttpError(401);
  const response = await request("/api/v1/access/bootstrap", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ bootstrap }),
  });
  return z.object({ bearer }).parse(await response.json()).bearer;
}

export async function loadSnapshot(grant: BrowserGrant, scope: ChatScope | null, signal: AbortSignal) {
  const path = scope ? conversationPath(scope) : "/api/v1/archive";
  const response = await request(path, { headers: auth(grant), signal });
  return snapshot.parse(await response.json());
}

export async function setSelection(grant: BrowserGrant, scope: ChatScope, selected: boolean) {
  await request(`${conversationPath(scope)}/selection`, {
    method: "PUT",
    headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ selected }),
  });
}

export async function revoke(grant: BrowserGrant) {
  await request("/api/v1/access", { method: "DELETE", headers: auth(grant) });
}

export async function followChanges({
  grant, cursor, signal, connected, changed,
}: {
  grant: BrowserGrant;
  cursor: number;
  signal: AbortSignal;
  connected: () => void;
  changed: () => Promise<void>;
}) {
  const response = await request(`/api/v1/events?after=${cursor}`, { headers: auth(grant), signal });
  if (!response.body) throw new Error("Browser does not support live updates.");

  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = "";
  try {
    connected();
    while (!signal.aborted) {
      const chunk = await reader.read();
      if (chunk.done) break;
      buffer += chunk.value;
      let boundary = buffer.indexOf("\n\n");
      let dirty = false;
      while (boundary >= 0) {
        const frame = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        dirty ||= frame.startsWith("event: archive\n");
        boundary = buffer.indexOf("\n\n");
      }
      if (buffer.length > 4_096) throw new Error("Invalid browser event.");
      if (dirty) await changed();
    }
  } finally {
    await reader.cancel().catch(() => undefined);
  }
}
