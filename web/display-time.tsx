import { createContext, useContext, useMemo, useState, type ReactNode } from "react";

const storageKey = "televault.viewer.time-zone";

export function displayTimeZone(value: string) {
  try { return new Intl.DateTimeFormat("en", { timeZone: value }).resolvedOptions().timeZone; }
  catch {
    console.warn("TeleVault Viewer time zone is invalid. Using UTC.");
    return "UTC";
  }
}

export function makeDisplayTime(timeZone: string) {
  const zone = displayTimeZone(timeZone);
  const timestamp = new Intl.DateTimeFormat("en", { timeZone: zone, dateStyle: "medium", timeStyle: "short" });
  const timestampWithSeconds = new Intl.DateTimeFormat("en", { timeZone: zone, dateStyle: "medium", timeStyle: "medium" });
  const label = new Intl.DateTimeFormat("en", { timeZone: zone, dateStyle: "long" });
  const day = new Intl.DateTimeFormat("en", { timeZone: zone, year: "numeric", month: "2-digit", day: "2-digit" });
  const date = (value: number) => new Date(value * 1000);
  return {
    zone,
    dateTime: (seconds: number | null, precision: "minute" | "second" = "minute") => seconds === null ? "Unknown time"
      : (precision === "second" ? timestampWithSeconds : timestamp).format(date(seconds)),
    label: (seconds: number) => label.format(date(seconds)),
    day: (seconds: number) => {
      const parts = day.formatToParts(date(seconds));
      return [parts.find(part => part.type === "year")?.value, parts.find(part => part.type === "month")?.value,
        parts.find(part => part.type === "day")?.value].join("-");
    },
  };
}

type DisplayTime = ReturnType<typeof makeDisplayTime>;
const DisplayClock = createContext<DisplayTime>(makeDisplayTime("UTC"));
export const useDisplayTime = () => useContext(DisplayClock);

function initialZone() {
  const system = new Intl.DateTimeFormat().resolvedOptions().timeZone;
  try { return displayTimeZone(window.localStorage.getItem(storageKey) ?? system); }
  catch { return displayTimeZone(system); }
}

export function DisplayTimeProvider({ children }: { children: (zoneControl: ReactNode) => ReactNode }) {
  const [zone, setZone] = useState(initialZone);
  const clock = useMemo(() => makeDisplayTime(zone), [zone]);
  const zones = useMemo(() => {
    const supported = typeof Intl.supportedValuesOf === "function" ? Intl.supportedValuesOf("timeZone") : [];
    return [...new Set(["UTC", zone, ...supported])];
  }, [zone]);

  return <DisplayClock.Provider value={clock}>{children(
    <label className="zone-control">Display time zone <select value={zone} onChange={event => {
      const next = displayTimeZone(event.currentTarget.value);
      setZone(next);
      try { window.localStorage.setItem(storageKey, next); }
      catch { /* The current view still uses the selected time zone. */ }
    }}>{zones.map(value => <option key={value} value={value}>{value.replaceAll("_", " ")}</option>)}</select></label>,
  )}</DisplayClock.Provider>;
}
