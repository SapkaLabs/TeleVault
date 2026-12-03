import { z } from "zod/mini";
import { auth, request, type BrowserGrant } from "./protocol";

const path = "/api/v1/access/archive-topics";
const topicId = z.uuid().brand<"ArchiveTopicId">();
const topic = z.object({
  id: topicId, name: z.string(), connections: z.array(z.object({ id: z.uuid(), name: z.string() })),
});
const topics = z.array(topic);
const archiveIdentifier = z.string().check(z.regex(/^[1-9][0-9]{0,18}$/));
const evidence = z.object({
  account: archiveIdentifier, chat: archiveIdentifier, message: archiveIdentifier,
  observation: archiveIdentifier, mediaRevision: z.optional(archiveIdentifier),
});
const recording = z.strictObject({
  sources: z.array(z.strictObject({
    checkpoint: z.string(),
    claims: z.array(z.strictObject({ text: z.string(), evidence: z.array(evidence) })),
  })).check(z.minLength(1), z.maxLength(8)),
});

export type ArchiveTopic = z.infer<typeof topic>;

export async function loadArchiveTopics(grant: BrowserGrant, signal: AbortSignal) {
  const response = await request(path, { signal, headers: auth(grant) });
  return topics.parse(await response.json());
}

export async function createArchiveTopic(grant: BrowserGrant, name: string, connections: string[], signal: AbortSignal) {
  const response = await request(path, {
    method: "POST", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ name, connections }),
  });
  return topic.parse(await response.json());
}

export function parseDeliveredAnswer(payload: string) {
  const input: unknown = JSON.parse(payload);
  return recording.parse(input).sources.map(source => ({
    checkpoint: source.checkpoint,
    claims: source.claims.map(claim => ({
      text: claim.text,
      evidence: claim.evidence.map(({ mediaRevision, ...message }) => ({ ...message, media_revision: mediaRevision })),
    })),
  }));
}

export async function recordDeliveredAnswer(grant: BrowserGrant, id: ArchiveTopic["id"], confirmation: string,
  sources: ReturnType<typeof parseDeliveredAnswer>, signal: AbortSignal) {
  await request(`${path}/${id}/delivered-answer`, {
    method: "POST", signal, headers: { ...auth(grant), "Content-Type": "application/json" },
    body: JSON.stringify({ confirmation, sources }),
  });
}

export async function forgetArchiveTopic(grant: BrowserGrant, id: ArchiveTopic["id"], signal: AbortSignal) {
  await request(`${path}/${id}`, { method: "DELETE", signal, headers: auth(grant) });
}
