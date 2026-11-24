import { type Message } from "./reader-api";

type Groupable = Pick<Message, "anchor" | "outgoing" | "sender_key" | "sent_at" | "deleted">;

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
