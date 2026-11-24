import { useEffect, useId, useRef, useState, type ReactNode } from "react";

export function ActionMenu({ label, children, description }: { label: string; children: ReactNode; description?: string }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const root = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const items = () => Array.from(panel.current?.querySelectorAll<HTMLElement>("[role='menuitem']:not(:disabled)") ?? []);
  useEffect(() => {
    if (!open) return;
    const dismiss = (event: PointerEvent) => {
      if (event.target instanceof Node && !root.current?.contains(event.target)) setOpen(false);
    };
    document.addEventListener("pointerdown", dismiss);
    panel.current?.querySelector<HTMLElement>("[role='menuitem']")?.focus();
    return () => document.removeEventListener("pointerdown", dismiss);
  }, [open]);

  return <div ref={root} className="action-menu" onBlur={event => {
    if (event.relatedTarget instanceof Node && !root.current?.contains(event.relatedTarget)) setOpen(false);
  }} onKeyDown={event => {
    if (!open) return;
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      setOpen(false);
      button.current?.focus();
      return;
    }
    if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
    const menuItems = items();
    if (menuItems.length === 0) return;
    const current = menuItems.findIndex(item => item === document.activeElement);
    const index = event.key === "Home" || (current === -1 && event.key === "ArrowDown") ? 0
      : event.key === "End" || current === -1 ? menuItems.length - 1
      : (current + (event.key === "ArrowDown" ? 1 : -1) + menuItems.length) % menuItems.length;
    event.preventDefault();
    menuItems[index]?.focus();
  }}>
    <button ref={button} className="quiet" type="button" aria-haspopup="menu" aria-expanded={open}
      data-route-focus={label} aria-controls={open ? id : undefined}
      onClick={() => setOpen(value => !value)} onKeyDown={event => {
        if (!open && event.key === "ArrowDown") { event.preventDefault(); setOpen(true); }
      }}>{label}</button>
    {open && <div className="action-menu-panel" id={id} role="menu" ref={panel} aria-label={label}
      onClick={event => {
        if (event.target instanceof Element && event.target.closest("[role='menuitem']")) setOpen(false);
      }}>
      {description && <p className="note">{description}</p>}
      {children}
    </div>}
  </div>;
}
