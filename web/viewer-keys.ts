import type { KeyboardEvent, SyntheticEvent } from "react";

const tabStops = ":is(a[href], button, input, select, textarea, summary, video[controls], audio[controls], [tabindex], [contenteditable]):not(:disabled)";

export function viewerKey(event: KeyboardEvent<HTMLElement>, allowShift = false) {
  return !event.defaultPrevented && !event.nativeEvent.isComposing && !event.altKey && !event.ctrlKey && !event.metaKey &&
    (allowShift || !event.shiftKey);
}

export function timelineKey(event: KeyboardEvent<HTMLElement>, rows: readonly HTMLElement[], firstVisible: number) {
  if (!viewerKey(event) || !rows.length) return null;
  const current = rows.findIndex(row => row === event.target);
  if (current < 0 && event.target !== event.currentTarget) return null;
  if (event.key === "Enter" && current >= 0) return { kind: "details", index: current } as const;
  if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return null;
  const index = current < 0 ? Math.max(0, firstVisible)
    : Math.max(0, Math.min(rows.length - 1, current + (event.key === "ArrowUp" ? -1 : 1)));
  return { kind: "focus", index } as const;
}

export function handleModalKeys(event: KeyboardEvent<HTMLDialogElement>) {
  if (!viewerKey(event, event.key === "Tab")) return;
  if (event.key === "Escape") {
    // The browser dismisses any open native control before sending the dialog's cancel event.
    event.stopPropagation();
    return;
  }
  if (event.key !== "Tab") return;
  const dialog = event.currentTarget;
  const { activeElement, defaultView } = dialog.ownerDocument;
  const stops = Array.from(dialog.querySelectorAll<HTMLElement>(tabStops)).filter(element => {
    const visibility = defaultView?.getComputedStyle(element).visibility;
    return element.tabIndex >= 0 && element.getClientRects().length > 0 && visibility !== "hidden" && visibility !== "collapse";
  });
  const edge = event.shiftKey ? stops[0] : stops.at(-1);
  if (activeElement !== edge && activeElement !== dialog && dialog.contains(activeElement)) return;
  const next = event.shiftKey ? stops.at(-1) : stops[0];
  if (!next) return;
  event.preventDefault();
  event.stopPropagation();
  next.focus();
}

export function cancelModal(event: SyntheticEvent<HTMLDialogElement>, dismiss: () => void) {
  event.preventDefault();
  event.stopPropagation();
  dismiss();
}

export function activateModal(dialog: Pick<HTMLDialogElement, "showModal" | "close" | "open">,
  initial: Pick<HTMLElement, "focus"> | null, trigger: Pick<HTMLElement, "focus" | "isConnected"> | null) {
  dialog.showModal();
  initial?.focus();
  return () => {
    if (dialog.open) dialog.close();
    if (trigger?.isConnected) trigger.focus({ preventScroll: true });
  };
}
