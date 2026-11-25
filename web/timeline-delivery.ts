import { keyOf, type Anchor, type Timeline, type TimelinePage } from "./reader-api";

export type TimelineLoadMode = "replace" | "before" | "after" | "refresh";

export function timelineRequests() {
  let active: AbortController | null = null;
  let refreshQueued = false;

  return {
    begin() {
      active?.abort();
      active = new AbortController();
      return active.signal;
    },
    finish(signal: AbortSignal) {
      if (active?.signal !== signal) return false;
      active = null;
      return true;
    },
    queueRefresh() { refreshQueued = true; },
    takeRefresh() {
      if (active || !refreshQueued) return false;
      refreshQueued = false;
      return true;
    },
    close() {
      active?.abort();
      active = null;
      refreshQueued = false;
    },
  };
}

type Viewport = Pick<HTMLElement, "clientHeight" | "scrollHeight" | "scrollTop">;

export function atTimelineBottom(viewport: Viewport) {
  return viewport.clientHeight > 0 && viewport.scrollHeight - viewport.clientHeight - viewport.scrollTop < 36;
}

export function canFollowNewest(viewport: Viewport | null, newer: boolean, focused: boolean) {
  return viewport !== null && !newer && !focused && atTimelineBottom(viewport);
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
    const known = mode === "refresh" ? null : new Set(prior.rows.map(row => keyOf(row.anchor)));
    const additions = known ? received.rows.filter(row => !known.has(keyOf(row.anchor))) : [];
    const rows = mode === "before" ? [...additions, ...existing] : [...existing, ...additions];
    const last = rows.at(-1);
    timeline = { ...received, rows, emoji: { ...prior.emoji, ...received.emoji },
      older: mode === "before" ? received.older : prior.older,
      newer: received.newest !== null && (!last || keyOf(last.anchor) !== keyOf(received.newest)) };
  }

  return { timeline, keepPosition, seen: catchesUp || !seen ? received.newest : seen,
    unseen: catchesUp || !seen ? 0 : received.arrivals ?? 0 };
}

export function unseenLabel(count: number) {
  return count > 99 ? "99+" : String(count);
}
