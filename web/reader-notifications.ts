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
    permission: () => typeof Notification === "undefined" ? "unavailable" : Notification.permission,
    request: () => typeof Notification === "undefined" ? Promise.resolve("unavailable") : Notification.requestPermission(),
    hidden: () => document.visibilityState === "hidden",
    show: (title, options) => new Notification(title, options),
  };
}

export async function requestReaderNotifications(service: Pick<NotificationService, "permission" | "request">) {
  const current = service.permission();
  if (current !== "default") return current;
  try { return await service.request(); }
  catch { return "unavailable" as const; }
}

export function readerNotifications(service: NotificationService, unavailable: () => void, now = Date.now) {
  let account: ChatScope["account"] | null = null;
  let active = false;
  let last = -Infinity;
  let visible: ReturnType<NotificationService["show"]> | null = null;
  return {
    configure(scope: ChatScope["account"] | null, enabled: boolean) {
      if (account !== scope || active && !enabled) {
        visible?.close();
        visible = null;
        last = -Infinity;
      }
      account = scope;
      active = enabled;
    },
    committed(change: ArchiveNotification) {
      if (!active || account === null || change.account !== account || change.resource !== "archive" ||
          !service.hidden() || service.permission() !== "granted") return;
      const time = now();
      if (time - last < 20_000) return;
      last = time;
      try {
        visible?.close();
        visible = service.show("TeleVault", { body: "An archive you’re viewing has changed.", tag: "televault-archive-change" });
      } catch {
        visible = null;
        unavailable();
      }
    },
  };
}
