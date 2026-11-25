export function readerRequests() {
  let active: AbortController | null = null;
  let refreshQueued = false;

  return {
    begin() {
      active?.abort();
      active = new AbortController();
      return active.signal;
    },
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
