import { useRef } from "react";
import { keyboardPaneWidth, type ViewerPane } from "./pane-widths";
import { viewerKey } from "./viewer-keys";

export function PaneResize({ pane, value, limits, resize }: {
  pane: ViewerPane; value: number; limits: { min: number; max: number }; resize: (value: number) => void;
}) {
  const drag = useRef<{ x: number; width: number } | null>(null);
  const direction = pane === "chats" ? 1 : -1;
  const label = pane === "chats" ? "Resize chat list" : "Resize conversation details";
  function move(next: number) {
    resize(Math.max(limits.min, Math.min(limits.max, next)));
  }
  return <div className={`pane-resize pane-resize-${pane}`} role="separator" tabIndex={0} aria-label={label}
    aria-controls={pane === "chats" ? "viewer-chats" : "viewer-details"} aria-orientation="vertical"
    aria-valuemin={limits.min} aria-valuemax={limits.max} aria-valuenow={value}
    onKeyDown={event => {
      if (!viewerKey(event)) return;
      const width = keyboardPaneWidth(pane, event.key, value, limits);
      if (width === null) return;
      event.preventDefault();
      resize(width);
    }}
    onPointerDown={event => {
      if (event.button !== 0) return;
      drag.current = { x: event.clientX, width: value };
      event.currentTarget.setPointerCapture(event.pointerId);
    }}
    onPointerMove={event => {
      if (drag.current) move(drag.current.width + (event.clientX - drag.current.x) * direction);
    }}
    onLostPointerCapture={() => { drag.current = null; }} />;
}
