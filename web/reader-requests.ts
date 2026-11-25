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

export function coalescedReaderRead<T>(load: (signal: AbortSignal) => Promise<T>, publish: (value: T) => void,
  failed: (failure: unknown) => void, deadline = () => AbortSignal.timeout(10_000)) {
  const requests = readerRequests();
  let closed = false;

  async function read(signal: AbortSignal) {
    try {
      const timed = AbortSignal.any([signal, deadline()]);
      const value = await load(timed);
      timed.throwIfAborted();
      publish(value);
    } catch (failure) {
      if (!signal.aborted) failed(failure);
    } finally {
      if (requests.finish(signal) && requests.takeRefresh()) refresh();
    }
  }

  function refresh() {
    if (closed) return;
    const signal = requests.tryBegin();
    if (signal) void read(signal);
    else requests.queueRefresh();
  }

  return { refresh, close() { closed = true; requests.close(); } };
}
