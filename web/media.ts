import { useEffect, useState } from "react";

import type { BrowserGrant } from "./protocol";

const workerPath = "/media-worker.js";

export function useMediaClient(grant: BrowserGrant) {
  const [ready, setReady] = useState(false);

  useEffect(() => {
    const service = navigator.serviceWorker;
    if (!service) return;
    let active = true;
    const workerUrl = new URL(workerPath, location.origin).href;
    const controllerChanged = () => {
      if (active) setReady(service.controller?.scriptURL === workerUrl);
    };
    const reply = ({ source, data, ports }: MessageEvent<unknown>) => {
      const controller = service.controller;
      if (active && controller?.scriptURL === workerUrl && source === controller && data === "media-grant") {
        ports[0]?.postMessage(grant);
      }
    };

    service.addEventListener("message", reply);
    service.addEventListener("controllerchange", controllerChanged);
    void service.register(workerPath, { scope: "/" }).then(controllerChanged, () => {
      if (active) setReady(false);
    });
    return () => {
      active = false;
      service.removeEventListener("message", reply);
      service.removeEventListener("controllerchange", controllerChanged);
    };
  }, [grant]);
  return ready;
}

export function mediaUrl(account: number, media: number, preview = false) {
  return `/api/v1/accounts/${account}/media/${media}${preview ? "?preview=1" : ""}`;
}
