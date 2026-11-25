import { type Roster, type RosterCursor } from "./reader-api";

function sameCursor(first: RosterCursor | null, second: RosterCursor | null) {
  return first?.chat === second?.chat && first?.time === second?.time;
}

export function appendChatRoster(current: Roster, received: Roster): Roster {
  const shown = new Set(current.chats.map(item => item.chat));
  return {
    chats: [...current.chats, ...received.chats.filter(item => !shown.has(item.chat))],
    next: sameCursor(current.next, received.next) ? null : received.next,
  };
}

export async function refreshChatRoster(load: (after: RosterCursor | null) => Promise<Roster>, depth: number) {
  let roster = await load(null);
  while (roster.next && roster.chats.length < depth) {
    const count = roster.chats.length;
    roster = appendChatRoster(roster, await load(roster.next));
    if (roster.chats.length === count) break;
  }
  return roster;
}
