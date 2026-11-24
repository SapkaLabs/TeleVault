import { useEffect, useState } from "react";

export function viewerVersionChanged(current: string | undefined, received: string) {
  return /^[0-9a-f]{64}$/.test(received) && current !== undefined && current !== received;
}

export function useViewerVersion() {
  const [available, setAvailable] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    let revision: string | undefined;
    let checking = false;
    async function check() {
      if (checking) return;
      checking = true;
      try {
        const response = await fetch("/viewer-version", {
          cache: "no-store", credentials: "omit", redirect: "error", signal: controller.signal,
        });
        if (!response.ok) return;
        const current = await response.text();
        if (controller.signal.aborted || !/^[0-9a-f]{64}$/.test(current)) return;
        if (viewerVersionChanged(revision, current)) setAvailable(true);
        revision ??= current;
      } catch { /* The regular entry and navigation handle connection failures. */ }
      finally { checking = false; }
    }
    addEventListener("focus", check);
    navigator.serviceWorker?.addEventListener("controllerchange", check);
    void check();
    return () => {
      controller.abort();
      removeEventListener("focus", check);
      navigator.serviceWorker?.removeEventListener("controllerchange", check);
    };
  }, []);
  return available;
}
