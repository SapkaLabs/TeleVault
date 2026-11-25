import { keyOf, type Anchor, type Timeline, type TimelinePage } from "./reader-api";

export type TimelineLoadMode = "replace" | "before" | "after" | "refresh";

type Viewport = Pick<HTMLElement, "clientHeight" | "scrollHeight" | "scrollTop">;

export function atTimelineBottom(viewport: Viewport) {
  return viewport.clientHeight > 0 && viewport.scrollHeight - viewport.clientHeight - viewport.scrollTop < 36;
}

export function canFollowNewest(viewport: Viewport | null, newer: boolean, focused: boolean) {
  return viewport !== null && !newer && !focused && atTimelineBottom(viewport);
}

function compareAnchors(left: Anchor, right: Anchor, predecessor: Anchor["chat"]) {
  if (left.chat === right.chat) return left.message - right.message;
  if (left.chat === predecessor) return -1;
  if (right.chat === predecessor) return 1;
  return left.chat - right.chat;
}

export function deliverTimeline({ prior, received, page, mode, following, seen }: {
  prior: Timeline | null; received: Timeline; page: TimelinePage; mode: TimelineLoadMode; following: boolean; seen: Anchor | null;
}) {
  const catchesUp = page.page === "latest" && (mode === "replace" || following || !prior?.rows.length);
  const keepPosition = mode !== "replace" && !catchesUp;
  let timeline = received;

  if (prior && keepPosition) {
    const updates = new Map(received.rows.map(row => [keyOf(row.anchor), row]));
    const existing = prior.rows.map(row => updates.get(keyOf(row.anchor)) ?? row);
    const known = new Set(prior.rows.map(row => keyOf(row.anchor)));
    const compare = (left: Anchor, right: Anchor) => compareAnchors(left, right, received.migration?.predecessor ?? received.chat);
    const firstLoaded = prior.rows[0];
    const lastLoaded = prior.rows.at(-1);
    const additions = received.rows.filter(({ anchor }) => !known.has(keyOf(anchor)) && (mode !== "refresh" ||
      (firstLoaded && lastLoaded && compare(anchor, firstLoaded.anchor) >= 0 && compare(anchor, lastLoaded.anchor) <= 0)));
    const rows = additions.length ? [...existing, ...additions].sort((left, right) => compare(left.anchor, right.anchor)) : existing;
    const first = rows[0];
    const last = rows.at(-1);
    const older = received.oldest === undefined ? (mode === "before" ? received.older : prior.older)
      : received.oldest !== null && (!first || keyOf(first.anchor) !== keyOf(received.oldest));
    timeline = { ...received, rows, emoji: { ...prior.emoji, ...received.emoji },
      older,
      newer: received.newest !== null && (!last || keyOf(last.anchor) !== keyOf(received.newest)) };
  }

  return { timeline, keepPosition, seen: catchesUp || !seen ? received.newest : seen,
    unseen: catchesUp || !seen ? 0 : received.arrivals ?? 0 };
}

export function unseenLabel(count: number) {
  return count > 99 ? "99+" : String(count);
}
