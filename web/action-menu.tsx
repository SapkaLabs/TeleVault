import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { viewerKey } from "./viewer-keys";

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

export function ActionMenu({ label, children, description }: { label: string; children: ReactNode; description?: string }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const root = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const focusLast = useRef(false);

  function closeAndRestoreFocus() {
    setOpen(false);
    button.current?.focus({ preventScroll: true });
  }

  useEffect(() => {
    if (!open) return;
    const dismiss = (event: PointerEvent) => {
      if (event.target instanceof Node && !root.current?.contains(event.target)) setOpen(false);
    };
    document.addEventListener("pointerdown", dismiss);
    const items = panel.current?.querySelectorAll<HTMLElement>(enabledMenuItem);
    if (items?.length) items[focusLast.current ? items.length - 1 : 0]?.focus();
    return () => document.removeEventListener("pointerdown", dismiss);
  }, [open]);

  return <div ref={root} className="action-menu" onBlur={event => {
    if (event.relatedTarget instanceof Node && !root.current?.contains(event.relatedTarget)) setOpen(false);
  }} onKeyDown={event => {
    if (!open || !viewerKey(event)) return;
    const items = Array.from(panel.current?.querySelectorAll<HTMLElement>(enabledMenuItem) ?? []);
    const action = menuKey(event.key, items.findIndex(item => item === document.activeElement), items.length);
    if (action === null) return;
    event.preventDefault();
    if (action.kind === "close") {
      event.stopPropagation();
      closeAndRestoreFocus();
    } else items[action.index]?.focus();
  }}>
    <button ref={button} className="quiet" type="button" aria-haspopup="menu" aria-expanded={open}
      data-route-focus={label} aria-controls={open ? id : undefined}
      onClick={() => { focusLast.current = false; setOpen(value => !value); }} onKeyDown={event => {
        if (!open && viewerKey(event) && (event.key === "ArrowDown" || event.key === "ArrowUp")) {
          event.preventDefault();
          focusLast.current = event.key === "ArrowUp";
          setOpen(true);
        }
      }}>{label}</button>
    {open && <>
      <div className="action-menu-backdrop" aria-hidden="true" onClick={closeAndRestoreFocus} />
      <div className="action-menu-panel" id={id} role="menu" ref={panel} aria-label={label} onClick={event => {
        if (event.target instanceof Element && event.target.closest(enabledMenuItem)) closeAndRestoreFocus();
      }}>
        {description && <p className="note">{description}</p>}
        {children}
      </div>
    </>}
  </div>;
}
