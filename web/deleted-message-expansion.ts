import { type ChatScope } from "./protocol";
import { keyOf, type Anchor, type Message, type TimelinePage } from "./reader-api";
import { type TimelineLoadMode } from "./timeline-delivery";

type Account = ChatScope["account"];

export type DeletedMessageExpansions = {
  opened: ReadonlySet<string>;
  remember: (account: Account, anchor: Anchor, expanded: boolean) => void;
};

export function deletedMessageKey(account: Account, anchor: Anchor) {
  return `${account}:${keyOf(anchor)}`;
}

export function rememberDeletedExpansion(opened: ReadonlySet<string>, account: Account, anchor: Anchor, expanded: boolean) {
  const key = deletedMessageKey(account, anchor);
  if (opened.has(key) === expanded) return opened;
  const updated = new Set(opened);
  if (expanded) updated.add(key);
  else updated.delete(key);
  return updated;
}

export function deletedJumpTarget(rows: readonly Pick<Message, "anchor" | "deleted">[], page: TimelinePage,
  mode: TimelineLoadMode, restoringEntry: boolean): Anchor | undefined {
  if (page.page !== "around" || mode !== "replace" || restoringEntry) return;
  const target = keyOf(page.anchor);
  return rows.find(row => row.deleted && keyOf(row.anchor) === target)?.anchor;
}
