import { z } from "zod/mini";
import { accountId, auth, chatId, request, type BrowserGrant } from "./protocol";

const path = "/api/v1/access/archive-connections";
const pair = z.object({ account: accountId, chat: chatId });
const connection = z.object({
  id: z.uuid(), name: z.string(), revision: z.int(), active: z.boolean(), chats: z.array(pair),
});
const connections = z.array(connection);
const created = z.object({ connection, credential: z.string(), archive_id: z.string() });

export type ArchiveConnection = z.infer<typeof connection>;
export type ArchiveConnectionChat = z.infer<typeof pair>;
export type ArchiveConnectionSetup = z.infer<typeof created>;

export async function loadArchiveConnections(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(path, { signal, headers: auth(grant) });
  return connections.parse(await response.json());
}

export async function createArchiveConnection(grant: BrowserGrant, name: string, chats: ArchiveConnectionChat[], signal: AbortSignal) {
  const response = await request(path, {
    method: "POST", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ name, chats }),
  });
  return created.parse(await response.json());
}

export async function updateArchiveConnection(grant: BrowserGrant, previous: ArchiveConnection,
  name: string, chats: ArchiveConnectionChat[], active: boolean, signal: AbortSignal) {
  const response = await request(`${path}/${previous.id}`, {
    method: "PUT", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ revision: previous.revision, name, chats, active }),
  });
  return connection.parse(await response.json());
}
