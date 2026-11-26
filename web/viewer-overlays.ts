import { useCallback, useEffect, useState } from "react";
import type { ReaderRoute } from "./reader-route";

type OpenOverlay<T> = { route: ReaderRoute; value: T };

export function overlayForRoute<T>(route: ReaderRoute, overlay: OpenOverlay<T> | null) {
  return overlay?.route === route ? overlay.value : null;
}

export function useRouteOverlay<T>(route: ReaderRoute) {
  const [overlay, setOverlay] = useState<OpenOverlay<T> | null>(null);
  useEffect(() => {
    setOverlay(current => current?.route === route ? current : null);
  }, [route]);

  const show = useCallback((value: T | null) => {
    setOverlay(current => value !== null ? { route, value } : current?.route === route ? null : current);
  }, [route]);
  return [overlayForRoute(route, overlay), show] as const;
}
