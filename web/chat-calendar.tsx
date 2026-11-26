import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { jumpInCalendar, loadCalendar, type CalendarJump } from "./reader-api";
import { coalescedReaderRead, readerRequests } from "./reader-requests";
import { cancelModal, handleModalKeys, viewerKey } from "./viewer-keys";

const weekdays = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
const dayFormat = new Intl.DateTimeFormat("en", { timeZone: "UTC", dateStyle: "full" });
const monthFormat = new Intl.DateTimeFormat("en", { timeZone: "UTC", month: "long", year: "numeric" });
const dayKey = (day: Date) => day.toISOString().slice(0, 10);
const asDate = (day: string) => new Date(day + "T00:00:00Z");

type MonthStatus = { kind: "ready"; days: Set<number> } | { kind: "failed" };

export function shiftCalendarDay(day: string, key: string, shift = false): string | null {
  const date = asDate(day);
  const ordinal = date.getUTCDate();
  switch (key) {
    case "ArrowLeft": date.setUTCDate(ordinal - 1); break;
    case "ArrowRight": date.setUTCDate(ordinal + 1); break;
    case "ArrowUp": date.setUTCDate(ordinal - 7); break;
    case "ArrowDown": date.setUTCDate(ordinal + 7); break;
    case "Home": date.setUTCDate(ordinal - date.getUTCDay()); break;
    case "End": date.setUTCDate(ordinal + 6 - date.getUTCDay()); break;
    case "PageUp":
    case "PageDown": {
      const step = (key === "PageUp" ? -1 : 1) * (shift ? 12 : 1);
      date.setUTCDate(1);
      date.setUTCMonth(date.getUTCMonth() + step);
      const limit = new Date(date);
      limit.setUTCMonth(limit.getUTCMonth() + 1, 0);
      date.setUTCDate(Math.min(ordinal, limit.getUTCDate()));
      break;
    }
    default: return null;
  }
  return date.getUTCFullYear() >= 2 && date.getUTCFullYear() <= 9998 ? dayKey(date) : day;
}

export function ChatCalendar({ initialDay, grant, scope, revision, lock, cancel, jump, now = Date.now, topic }: {
  initialDay: string | null; grant: BrowserGrant; scope: ChatScope; revision?: number; lock: () => void;
  cancel: () => void; jump: (result: CalendarJump) => void; now?: () => number; topic?: number;
}) {
  const { day, zone } = useDisplayTime();
  const today = day(now() / 1000);
  const [focused, setFocused] = useState(initialDay ?? today);
  const month = focused.slice(0, 7);
  const monthKey = JSON.stringify([scope.account, scope.chat, topic, month, zone]);
  const [monthStatus, setMonthStatus] = useState<{ key: string; status: MonthStatus } | null>(null);
  const [jumpError, setJumpError] = useState("");
  const [jumping, setJumping] = useState(false);
  const dialog = useRef<HTMLDialogElement>(null);
  const grid = useRef<HTMLDivElement>(null);
  const dateFocus = useRef(true);
  const refreshMonth = useRef<(() => void) | null>(null);
  const [jumpRequests] = useState(readerRequests);
  const status = monthStatus?.key === monthKey ? monthStatus.status : null;
  const activeDays = status?.kind === "ready" ? status.days : null;
  const first = asDate(month + "-01");
  const end = new Date(first);
  end.setUTCMonth(end.getUTCMonth() + 1, 0);

  useLayoutEffect(() => {
    const element = dialog.current;
    element?.showModal();
    return () => { if (element?.open) element.close(); };
  }, []);

  useLayoutEffect(() => {
    if (!dateFocus.current) return;
    grid.current?.querySelector<HTMLButtonElement>(`[data-day="${focused}"]`)?.focus();
    dateFocus.current = false;
  }, [focused]);

  useEffect(() => {
    const read = coalescedReaderRead(
      signal => loadCalendar(grant, scope, month, zone, signal, topic),
      result => setMonthStatus({ key: monthKey, status: { kind: "ready", days: new Set(result.active_days) } }),
      failure => {
        if (failure instanceof HttpError && failure.status === 401) lock();
        else setMonthStatus({ key: monthKey, status: { kind: "failed" } });
      },
    );
    refreshMonth.current = read.refresh;
    return () => { refreshMonth.current = null; read.close(); };
  }, [grant, scope.account, scope.chat, month, zone, lock, topic, monthKey]);

  useEffect(() => { refreshMonth.current?.(); }, [grant, monthKey, lock, revision]);

  useLayoutEffect(() => {
    setJumpError("");
    setJumping(false);
    return jumpRequests.close;
  }, [grant, scope.account, scope.chat, zone, topic, jumpRequests]);

  function select(value: string | null) {
    const request = jumpRequests.begin();
    const signal = AbortSignal.any([request, AbortSignal.timeout(10_000)]);
    setJumping(true);
    setJumpError("");
    void jumpInCalendar(grant, scope, value, zone, signal, topic).then(result => {
      signal.throwIfAborted();
      if (result.anchor) jump(result);
      else setJumpError(value ? "No captured messages on or after this date." : "This chat has no captured messages.");
    }).catch((failure: unknown) => {
      if (request.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setJumpError("Could not find the message. Try again.");
    }).finally(() => {
      if (jumpRequests.finish(request)) setJumping(false);
    });
  }

  function moveFocus(next: string, focusDay: boolean) {
    if (next === focused) return;
    jumpRequests.close();
    setJumping(false);
    setJumpError("");
    dateFocus.current = focusDay;
    setFocused(next);
  }

  function move(key: string, year: boolean, focusDay: boolean) {
    const next = shiftCalendarDay(focused, key, year);
    if (next === null) return false;
    moveFocus(next, focusDay);
    return true;
  }

  function focusToday() {
    if (today === focused) {
      grid.current?.querySelector<HTMLButtonElement>('[aria-current="date"]')?.focus();
      return;
    }
    moveFocus(today, true);
  }

  return <dialog ref={dialog} className="chat-calendar" aria-labelledby="calendar-heading" onKeyDown={handleModalKeys}
    onCancel={event => cancelModal(event, cancel)}>
    <header><h2 id="calendar-heading">Jump to date</h2><button className="quiet" onClick={cancel}>Close</button></header>
    <div className="calendar-navigation">
      <button className="quiet" aria-label="Previous year" onClick={() => move("PageUp", true, false)}>«</button>
      <button className="quiet" aria-label="Previous month" onClick={() => move("PageUp", false, false)}>‹</button>
      <strong aria-live="polite">{monthFormat.format(first)}</strong>
      <button className="quiet" aria-label="Next month" onClick={() => move("PageDown", false, false)}>›</button>
      <button className="quiet" aria-label="Next year" onClick={() => move("PageDown", true, false)}>»</button>
    </div>
    <div ref={grid} className="calendar-days" role="group" aria-label="Calendar days" onKeyDown={event => {
      if (viewerKey(event, event.key === "PageUp" || event.key === "PageDown") && event.target instanceof HTMLElement && event.target.dataset.day &&
          move(event.key, event.shiftKey, true)) event.preventDefault();
    }}>
      {weekdays.map(value => <span key={value} aria-hidden="true" className="note">{value}</span>)}
      {Array.from({ length: first.getUTCDay() }, (_, index) => <span key={`blank-${index}`} aria-hidden="true" />)}
      {Array.from({ length: end.getUTCDate() }, (_, i) => {
        const ordinal = i + 1;
        const value = month + "-" + String(ordinal).padStart(2, "0");
        const marked = activeDays?.has(ordinal) ?? false;
        return <button key={value} type="button" data-day={value} data-captured={marked} aria-current={value === today ? "date" : undefined}
          aria-label={dayFormat.format(asDate(value)) + (marked ? ", captured messages" : "")}
          tabIndex={value === focused ? 0 : -1} aria-disabled={jumping} onFocus={() => setFocused(value)}
          onClick={() => { if (!jumping) select(value); }}>{ordinal}</button>;
      })}
    </div>
    {status?.kind === "failed" ? <p className="error" role="alert">Could not check this month for messages.{" "}
      <button className="quiet" onClick={() => {
        grid.current?.querySelector<HTMLButtonElement>('[tabindex="0"]')?.focus();
        setMonthStatus(null);
        refreshMonth.current?.();
      }}>Retry</button></p>
      : <p className="note" role="status">{activeDays === null ? "Checking captured days…"
        : activeDays.size === 0 ? "No messages captured this month." : "Marked days have captured messages."}</p>}
    {jumpError && <p className="error" role="alert">{jumpError}</p>}
    {jumping && <p role="status">Finding message…</p>}
    <footer><button className="quiet" onClick={focusToday}>Today</button>
      <button className="quiet" disabled={jumping} onClick={() => select(null)}>Oldest captured message</button></footer>
  </dialog>;
}
