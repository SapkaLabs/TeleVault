import { z } from "zod/mini";

const paneWidths = z.object({ chats: z.int(), details: z.int() });
export type PaneWidths = z.infer<typeof paneWidths>;
export type ViewerPane = keyof PaneWidths;
export const defaultWidths: PaneWidths = { chats: 388, details: 384 };
export const paneStep = 16;
export const minimumTimeline = 360;
export const overlayDetailsWidth = 1088;
const sizing = { chats: { min: 300, max: 960 }, details: { min: 260, max: 640 } };
const storageKey = "televault.viewer.panes";

export function clampPane(pane: ViewerPane, width: number, available = Number.POSITIVE_INFINITY) {
  const limits = sizing[pane];
  return Math.round(Math.max(limits.min, Math.min(limits.max, available, width)));
}

export function fitPanes(preferred: PaneWidths, available: number, showDetails: boolean) {
  const sideBySide = showDetails && available > overlayDetailsWidth;
  const chats = clampPane("chats", preferred.chats, available - minimumTimeline - (sideBySide ? sizing.details.min : 0));
  const details = clampPane("details", preferred.details, sideBySide ? available - chats - minimumTimeline : available);
  return { chats, details };
}

export function paneLimits(pane: ViewerPane, available: number, neighbor: number) {
  return { min: sizing[pane].min, max: clampPane(pane, sizing[pane].max, available - minimumTimeline - neighbor) };
}

export function keyboardPaneWidth(pane: ViewerPane, key: string, value: number, limits: { min: number; max: number }) {
  const delta = pane === "chats" ? paneStep : -paneStep;
  switch (key) {
    case "ArrowLeft": return Math.max(limits.min, Math.min(limits.max, value - delta));
    case "ArrowRight": return Math.max(limits.min, Math.min(limits.max, value + delta));
    case "Home": return limits.min;
    case "End": return limits.max;
    default: return null;
  }
}

export function readPaneWidths(storage: () => Pick<Storage, "getItem">) {
  try {
    const raw = storage().getItem(storageKey);
    const parsed = paneWidths.safeParse(raw === null ? null : JSON.parse(raw));
    if (parsed.success) return { chats: clampPane("chats", parsed.data.chats), details: clampPane("details", parsed.data.details) };
  } catch { /* Browser storage can be unavailable. */ }
  return defaultWidths;
}

export function savePaneWidths(storage: () => Pick<Storage, "setItem">, widths: PaneWidths) {
  try { storage().setItem(storageKey, JSON.stringify(widths)); }
  catch { /* Temporary widths still apply. */ }
}
