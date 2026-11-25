export function readerRequests() {
  let active: AbortController | null = null;
  let refreshQueued = false;

  function start() {
    active = new AbortController();
    return active.signal;
  }

  return {
    begin() {
      active?.abort();
      return start();
    },
    tryBegin() { return active ? null : start(); },
    finish(signal: AbortSignal) {
      if (active?.signal !== signal) return false;
      active = null;
      return true;
    },
    queueRefresh() { refreshQueued = true; },
    takeRefresh() {
      if (active || !refreshQueued) return false;
      refreshQueued = false;
      return true;
    },
    close() {
      active?.abort();
      active = null;
      refreshQueued = false;
    },
  };
}
