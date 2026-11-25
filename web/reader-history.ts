import { z } from "zod/mini";

const entryState = z.object({ teleVaultEntry: z.string().check(z.minLength(1), z.maxLength(64)) });

function pathKey(path: string) {
  const split = path.indexOf("?");
  if (split < 0) return path;
  const query = new URLSearchParams(path.slice(split + 1));
  query.sort();
  return `${path.slice(0, split)}?${query}`;
}

export function readerEntries<Position>(history: Pick<History, "replaceState">, allocate = () => crypto.randomUUID()) {
  const entries = new Map<string, { previousPath?: string; position?: Position }>();
  let active: string | null = null;

  function save(id: string, entry: { previousPath?: string; position?: Position }) {
    entries.set(id, entry);
    if (entries.size <= 100) return;
    const oldest = entries.keys().next().value;
    if (oldest !== undefined) entries.delete(oldest);
  }

  function next(previousPath?: string) {
    active = allocate();
    save(active, { previousPath: previousPath === undefined ? undefined : pathKey(previousPath) });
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
      return entries.get(active)?.position;
    },
    remember(position: Position) {
      if (active === null) return;
      save(active, { ...entries.get(active), position });
    },
    canReturnTo(path: string) { return active !== null && entries.get(active)?.previousPath === pathKey(path); },
  };
}

type FocusObserver = (retry: () => void) => () => void;

export function readerFocusKey(trigger: HTMLElement | null) {
  return trigger?.dataset.routeFocus
    ?? trigger?.closest<HTMLElement>("[data-route-focus-source]")?.dataset.routeFocusSource
    ?? trigger?.closest(".action-menu")?.querySelector<HTMLElement>("button[data-route-focus]")?.dataset.routeFocus;
}

export function restoreReaderFocus(page: Document, preferred: string | undefined,
  observe: FocusObserver = retry => {
    const observer = new MutationObserver(retry);
    observer.observe(page.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["hidden", "aria-hidden", "inert"] });
    return () => observer.disconnect();
  }) {
  const visible = (element: HTMLElement) => element.getClientRects().length > 0 &&
    !element.closest("[hidden], [inert], [aria-hidden='true']");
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
