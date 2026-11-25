import { z } from "zod/mini";
import { accountId, auth, chatId, request, type BrowserGrant } from "./protocol";

const target = z.object({ account: accountId, chat: z.nullable(chatId) });
const reader = z.object({ id: z.int(), name: z.string(), revision: z.int(), active: z.boolean(), grants: z.array(target) });
const readers = z.array(reader);
const path = "/api/v1/access/readers";

export type LocalReader = z.infer<typeof reader>;
export type LocalReaderGrant = z.infer<typeof target>;
export type LocalReaderSave =
  | { kind: "create"; name: string; password: string; grants: LocalReaderGrant[] }
  | { kind: "update"; id: number; revision: number; active: boolean; password?: string; grants: LocalReaderGrant[] };

export async function loadLocalReaders(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(path, { signal, headers: auth(grant) });
  return readers.parse(await response.json());
}

export async function saveLocalReader(grant: BrowserGrant, command: LocalReaderSave, signal: AbortSignal) {
  const { kind, grants, password } = command;
  const url = kind === "update" ? `${path}/${command.id}` : path;
  const input = kind === "update"
    ? { revision: command.revision, active: command.active, password, grants }
    : { name: command.name, password, grants };
  const response = await request(url, {
    method: kind === "update" ? "PUT" : "POST", signal,
    headers: { ...auth(grant), "Content-Type": "application/json" }, body: JSON.stringify(input),
  });
  return reader.parse(await response.json());
}
