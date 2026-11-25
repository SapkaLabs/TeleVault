import { useEffect, useState } from "react";

import type { BrowserGrant } from "./protocol";

const workerPath = "/media-worker.js";
export type MediaClientState = "connecting" | "ready" | "unavailable";

export function registerViewerWorker() {
  return navigator.serviceWorker?.register(workerPath, { scope: "/", updateViaCache: "none" });
}

export function useMediaClient(grant: BrowserGrant | null) {
  const [state, setState] = useState<MediaClientState>(() => navigator.serviceWorker ? "connecting" : "unavailable");

  useEffect(() => {
    const service = navigator.serviceWorker;
    if (!service || !grant) return;
    let active = true;
    const workerUrl = new URL(workerPath, location.origin).href;
    const controllerChanged = () => {
      if (active) setState(service.controller?.scriptURL === workerUrl ? "ready" : "connecting");
    };
    const reply = ({ source, data, ports }: MessageEvent<unknown>) => {
      const controller = service.controller;
      if (active && controller?.scriptURL === workerUrl && source === controller && data === "media-grant") {
        ports[0]?.postMessage(grant);
      }
    };

    service.addEventListener("message", reply);
    service.addEventListener("controllerchange", controllerChanged);
    const activation = window.setTimeout(() => {
      if (active && service.controller?.scriptURL !== workerUrl) setState("unavailable");
    }, 5_000);
    void registerViewerWorker()?.then(() => {
      if (service.controller?.scriptURL === workerUrl) controllerChanged();
    }, () => {
      if (active) setState("unavailable");
    });
    return () => {
      active = false;
      window.clearTimeout(activation);
      service.removeEventListener("message", reply);
      service.removeEventListener("controllerchange", controllerChanged);
    };
  }, [grant]);
  return state;
}

export function mediaUrl(account: number, media: number, preview = false) {
  return `/api/v1/accounts/${account}/media/${media}${preview ? "?preview=1" : ""}`;
}
