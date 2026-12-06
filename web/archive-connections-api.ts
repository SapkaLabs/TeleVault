import { z } from "zod/mini";
import { accountId, auth, chatId, request, type BrowserGrant } from "./protocol";

const path = "/api/v1/access/archive-connections";
const pair = z.object({ account: accountId, chat: chatId });
const source = z.object({ id: z.uuid(), name: z.string(), revision: z.int(), chats: z.array(pair) });
const settings = z.object({
  has_token: z.boolean(), default_enabled: z.boolean(), default_source_id: z.uuid(), sources: z.array(source),
});
const issued = z.object({ token: z.string(), archive_id: z.string() });
const defaultStatus = z.object({ enabled: z.boolean() });

export type ArchiveSource = z.infer<typeof source>;
export type ArchiveSourceOption = Pick<ArchiveSource, "id" | "name">;
export type ArchiveSourceChat = z.infer<typeof pair>;
export type ArchiveMcpSettings = z.infer<typeof settings>;
export type ArchiveMcpSetup = z.infer<typeof issued>;

export async function loadArchiveSettings(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(path, { signal, headers: auth(grant) });
  return settings.parse(await response.json());
}

export async function issueArchiveToken(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(path + "/token", { method: "POST", signal, headers: auth(grant) });
  return issued.parse(await response.json());
}

export async function revokeArchiveToken(grant: BrowserGrant, signal: AbortSignal) {
  await request(path + "/token", { method: "DELETE", signal, headers: auth(grant) });
}

export async function setDefaultSource(grant: BrowserGrant, enabled: boolean, signal: AbortSignal) {
  const response = await request(path + "/default", {
    method: "PUT", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ enabled }),
  });
  return defaultStatus.parse(await response.json()).enabled;
}

export async function saveArchiveSource(grant: BrowserGrant, previous: ArchiveSource | null,
  name: string, chats: ArchiveSourceChat[], signal: AbortSignal) {
  const response = await request(path + (previous ? `/sources/${previous.id}` : "/sources"), {
    method: previous ? "PUT" : "POST", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ revision: previous?.revision, name, chats }),
  });
  return source.parse(await response.json());
}
