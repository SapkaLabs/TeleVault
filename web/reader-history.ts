import { z } from "zod/mini";

const entryState = z.object({ teleVaultEntry: z.string().check(z.minLength(1), z.maxLength(64)) });

export function readerEntries<Position>(history: Pick<History, "replaceState">, allocate = () => crypto.randomUUID()) {
  const positions = new Map<string, Position>();
  let active: string | null = null;

  function next() {
    active = allocate();
    return { teleVaultEntry: active };
  }

  return {
    next,
    attach(state: unknown) {
      const parsed = entryState.safeParse(state);
      if (!parsed.success) {
        history.replaceState(next(), "");
        return undefined;
      }
      active = parsed.data.teleVaultEntry;
      return positions.get(active);
    },
    remember(position: Position) {
      if (active === null) return;
      positions.set(active, position);
      if (positions.size > 100) {
        const oldest = positions.keys().next().value;
        if (oldest !== undefined) positions.delete(oldest);
      }
    },
  };
}

type FocusObserver = (retry: () => void) => () => void;

export function restoreReaderFocus(page: Document, preferred: string | undefined,
  observe: FocusObserver = retry => {
    const observer = new MutationObserver(retry);
    observer.observe(page.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["hidden", "aria-hidden", "inert"] });
    return () => observer.disconnect();
  }) {
  const visible = (element: HTMLElement) => !element.closest("[hidden], [inert], [aria-hidden='true']");
  let fallback: HTMLElement | undefined;

  function focus() {
    const target = preferred === undefined ? undefined : Array.from(page.querySelectorAll<HTMLElement>("[data-route-focus]"))
      .find(element => element.dataset.routeFocus === preferred && visible(element));
    if (target) {
      target.focus({ preventScroll: true });
      return true;
    }
    const heading = Array.from(page.querySelectorAll<HTMLElement>("[data-page-heading]")).find(visible);
    if (!heading) return false;
    if (fallback !== heading) heading.focus({ preventScroll: true });
    fallback = heading;
    return preferred === undefined;
  }

  if (focus()) return;
  const stop = observe(() => {
    const moved = page.activeElement !== page.body && page.activeElement !== fallback;
    if (moved || focus()) stop();
  });
  return stop;
}
