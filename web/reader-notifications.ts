import { type ArchiveNotification, type ChatScope } from "./protocol";

type Permission = NotificationPermission | "unavailable";
type NotificationService = {
  permission: () => Permission;
  request: () => Promise<Permission>;
  hidden: () => boolean;
  show: (title: string, options: NotificationOptions) => { close: () => void };
};

export function browserNotificationService(): NotificationService {
  return {
    permission: () => {
      try { return typeof Notification === "undefined" ? "unavailable" : Notification.permission; }
      catch { return "unavailable"; }
    },
    request: () => typeof Notification === "undefined" ? Promise.resolve("unavailable") : Notification.requestPermission(),
    hidden: () => document.visibilityState === "hidden",
    show: (title, options) => new Notification(title, options),
  };
}

export async function requestReaderNotifications(service: Pick<NotificationService, "permission" | "request">) {
  try {
    const current = service.permission();
    return current === "default" ? await service.request() : current;
  }
  catch { return "unavailable" as const; }
}

export function readerNotifications(service: NotificationService, unavailable: () => void, now = Date.now) {
  let account: ChatScope["account"] | null = null;
  let active = false;
  let last = -Infinity;
  let visible: ReturnType<NotificationService["show"]> | null = null;
  function closeVisible() {
    const previous = visible;
    visible = null;
    previous?.close();
  }

  return {
    configure(scope: ChatScope["account"] | null, enabled: boolean) {
      const reset = account !== scope || active && !enabled;
      account = scope;
      active = enabled;
      if (reset) {
        last = -Infinity;
        try { closeVisible(); }
        catch { unavailable(); }
      }
    },
    committed(change: ArchiveNotification) {
      if (!active || account === null || change.account !== account || change.resource !== "archive") return;
      try {
        if (!service.hidden() || service.permission() !== "granted") return;
        const time = now();
        if (time - last < 20_000) return;
        last = time;
        closeVisible();
        visible = service.show("TeleVault", { body: "An archive you’re viewing has changed.", tag: "televault-archive-change" });
      }
      catch { unavailable(); }
    },
    visibilityChanged() {
      if (!visible) return;
      try { if (!service.hidden()) closeVisible(); }
      catch { unavailable(); }
    },
  };
}
