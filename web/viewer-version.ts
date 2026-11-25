import { useEffect, useState } from "react";
import { coalescedReaderRead } from "./reader-requests";

const revisionHash = /^[0-9a-f]{64}$/;

export function viewerVersionChanged(current: string | undefined, received: string) {
  return revisionHash.test(received) && current !== undefined && current !== received;
}

export function observeViewerVersion(initial: string | null, load: (signal: AbortSignal) => Promise<string>,
  changed: () => void, deadline?: () => AbortSignal) {
  let revision = initial && revisionHash.test(initial) ? initial : undefined;
  return coalescedReaderRead(load, received => {
    if (!revisionHash.test(received)) return;
    if (viewerVersionChanged(revision, received)) changed();
    revision ??= received;
  }, () => { /* The entry and navigation show connection failures. */ }, deadline);
}

export function useViewerVersion() {
  const [available, setAvailable] = useState(false);
  useEffect(() => {
    const initial = document.querySelector<HTMLMetaElement>('meta[name="televault-viewer-version"]')?.content ?? null;
    const observer = observeViewerVersion(initial, async signal => {
      const response = await fetch("/viewer-version", { cache: "no-store", credentials: "omit", redirect: "error", signal });
      return response.ok ? response.text() : "";
    }, () => setAvailable(true));
    addEventListener("focus", observer.refresh);
    navigator.serviceWorker?.addEventListener("controllerchange", observer.refresh);
    observer.refresh();
    return () => {
      observer.close();
      removeEventListener("focus", observer.refresh);
      navigator.serviceWorker?.removeEventListener("controllerchange", observer.refresh);
    };
  }, []);
  return available;
}
