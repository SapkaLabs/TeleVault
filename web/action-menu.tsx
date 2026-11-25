import { useEffect, useId, useLayoutEffect, useRef, type FocusEvent, type KeyboardEvent, type MouseEventHandler, type ReactNode } from "react";
import type { ReaderRoute } from "./reader-route";
import { viewerKey } from "./viewer-keys";
import { useRouteOverlay } from "./viewer-overlays";

const enabledMenuItem = "[role='menuitem']:not(:disabled):not([aria-disabled='true'])";

export function menuKey(key: string, current: number, count: number) {
  if (key === "Escape") return { kind: "close" } as const;
  if (count === 0) return null;
  switch (key) {
    case "Home": return { kind: "focus", index: 0 } as const;
    case "End": return { kind: "focus", index: count - 1 } as const;
    case "ArrowDown": return { kind: "focus", index: (current + 1) % count } as const;
    case "ArrowUp": return { kind: "focus", index: current < 0 ? count - 1 : (current + count - 1) % count } as const;
    default: return null;
  }
}

export function handleActionMenuKey(event: KeyboardEvent<HTMLDivElement>, panel: HTMLDivElement | null, dismiss: () => void) {
  if (!panel || !viewerKey(event, event.key === "Tab")) return;
  const { key } = event;
  if (key === "Tab" && !event.shiftKey) return;
  const items = Array.from(panel.querySelectorAll<HTMLElement>(enabledMenuItem));
  const current = items.findIndex(item => item === panel.ownerDocument.activeElement);
  if (key === "Tab" && current < 0) return;
  const link = key === " " && items[current]?.matches("a[href]") ? items[current] : null;
  const action = key === "Tab" ? { kind: "close" } as const : menuKey(key, current, items.length);
  if (!action && !link) return;
  event.preventDefault();
  event.stopPropagation();
  if (link) link.click();
  else if (action?.kind === "close") dismiss();
  else if (action?.kind === "focus") items[action.index]?.focus();
}

export function handleActionMenuBlur(event: FocusEvent<HTMLDivElement>, close: () => void) {
  if (!event.currentTarget.contains(event.relatedTarget)) close();
}

export function MenuCommand({ children, onClick, opensDialog }: {
  children: ReactNode; onClick: MouseEventHandler<HTMLButtonElement>; opensDialog?: boolean;
}) {
  return <button type="button" role="menuitem" tabIndex={-1} aria-haspopup={opensDialog ? "dialog" : undefined}
    onClick={onClick}>{children}</button>;
}

export function ActionMenu({ label, children, description, route }: {
  label: string; children: ReactNode; description?: string; route: ReaderRoute;
}) {
  const [opened, setOpen] = useRouteOverlay<true>(route);
  const open = opened === true;
  const id = useId();
  const root = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const focusLast = useRef(false);
  const triggerId = `${id}-trigger`;
  const descriptionId = `${id}-description`;

  function closeAndRestoreFocus() {
    setOpen(null);
    button.current?.focus({ preventScroll: true });
  }

  useEffect(() => {
    const document = root.current?.ownerDocument;
    if (!open || !document) return;
    const dismiss = (event: PointerEvent) => {
      if (event.target instanceof Node && !root.current?.contains(event.target)) setOpen(null);
    };
    document.addEventListener("pointerdown", dismiss);
    return () => document.removeEventListener("pointerdown", dismiss);
  }, [open, setOpen]);

  useLayoutEffect(() => {
    if (!open) return;
    const items = panel.current?.querySelectorAll<HTMLElement>(enabledMenuItem);
    if (items?.length) items[focusLast.current ? items.length - 1 : 0]?.focus();
  }, [open]);

  return <div ref={root} className="action-menu" onBlur={event => {
    if (open) handleActionMenuBlur(event, () => setOpen(null));
  }} onKeyDown={event => {
    if (open) handleActionMenuKey(event, panel.current, closeAndRestoreFocus);
  }}>
    <button id={triggerId} ref={button} className="quiet" type="button" aria-haspopup="menu" aria-expanded={open}
      data-route-focus={label} aria-controls={open ? id : undefined}
      onClick={() => { focusLast.current = false; setOpen(open ? null : true); }} onKeyDown={event => {
        if (!open && viewerKey(event) && (event.key === "ArrowDown" || event.key === "ArrowUp")) {
          event.preventDefault();
          event.stopPropagation();
          focusLast.current = event.key === "ArrowUp";
          setOpen(true);
        }
      }}>{label}</button>
    {open && <>
      <div className="action-menu-backdrop" aria-hidden="true" onPointerDown={event => event.preventDefault()} onClick={closeAndRestoreFocus} />
      <div className="action-menu-panel">
        {description && <p className="note" id={descriptionId}>{description}</p>}
        <div className="action-menu-items" id={id} role="menu" ref={panel} aria-labelledby={triggerId}
          aria-describedby={description ? descriptionId : undefined} onClick={event => {
            if (event.target instanceof Element && event.target.closest(enabledMenuItem)) closeAndRestoreFocus();
          }}>
          {children}
        </div>
      </div>
    </>}
  </div>;
}
