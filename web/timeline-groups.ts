import { type Message } from "./reader-api";

type Groupable = Pick<Message, "anchor" | "outgoing" | "sender_key" | "sent_at" | "deleted">;
type AlbumItem = Pick<Message, "anchor" | "album">;

export function groupAlbums<T extends AlbumItem>(rows: readonly T[]) {
  const groups: { start: number; rows: T[] }[] = [];
  for (const [index, row] of rows.entries()) {
    const last = groups.at(-1);
    const previous = last?.rows.at(-1);
    if (last && previous && row.album && row.album === previous.album && row.anchor.chat === previous.anchor.chat) {
      last.rows.push(row);
    } else groups.push({ start: index, rows: [row] });
  }
  return groups;
}

export function albumReactionRows<T extends Pick<Message, "reactions">>(rows: readonly T[]) {
  const summaries = new Map<string, T>();
  for (const row of rows) {
    const snapshot = row.reactions;
    if (!snapshot || !snapshot.counts.length && !snapshot.earlier) continue;
    const key = JSON.stringify(snapshot.counts.map(count => JSON.stringify([count.kind, count.value, count.count])).sort());
    const available = summaries.get(key);
    if (!available || snapshot.earlier && !available.reactions?.earlier) summaries.set(key, row);
  }
  return [...summaries.values()];
}

export function sameSenderRun(earlier: Groupable | undefined, later: Groupable | undefined, day: (time: number) => string) {
  if (!earlier || !later || earlier.deleted || later.deleted || earlier.sent_at === null || later.sent_at === null) return false;
  const elapsed = later.sent_at - earlier.sent_at;
  if (elapsed < 0 || elapsed > 15 * 60 || earlier.anchor.chat !== later.anchor.chat ||
      earlier.outgoing !== later.outgoing || day(earlier.sent_at) !== day(later.sent_at)) return false;
  return earlier.outgoing === true || Boolean(earlier.sender_key && earlier.sender_key === later.sender_key);
}

export function peerKind(kind: "person" | "group" | "channel" | null | undefined) {
  switch (kind) {
    case "person": return "Private chat";
    case "group": return "Group";
    case "channel": return "Channel";
    default: return "Archived chat";
  }
}
