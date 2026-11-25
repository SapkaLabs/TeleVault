import { useEffect, useRef, useState } from "react";
import { HttpError, type BrowserGrant } from "./protocol";
import { readerRequests } from "./reader-requests";

export function createPreferenceRead<T>(load: (signal: AbortSignal) => Promise<T>, publish: (value: T) => void,
  failed: (failure: unknown) => void, deadline = () => AbortSignal.timeout(10_000)) {
  const requests = readerRequests();
  return {
    async read() {
      const active = requests.begin();
      try {
        const signal = AbortSignal.any([active, deadline()]);
        const value = await load(signal);
        signal.throwIfAborted();
        publish(value);
      } catch (failure) {
        if (!active.aborted) failed(failure);
      } finally {
        requests.finish(active);
      }
    },
    replace(value: T) {
      requests.close();
      publish(value);
    },
    close: requests.close,
  };
}

export function useReaderPreference<T>(grant: BrowserGrant, load: (grant: BrowserGrant, signal: AbortSignal) => Promise<T>,
  lock: () => void) {
  const [value, setValue] = useState<T | null>(null);
  const [failed, setFailed] = useState(false);
  const latest = useRef<ReturnType<typeof createPreferenceRead<T>> | null>(null);
  useEffect(() => {
    setValue(null);
    setFailed(false);
    const read = createPreferenceRead(signal => load(grant, signal), value => {
      setValue(value);
      setFailed(false);
    }, failure => {
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setFailed(true);
    });
    latest.current = read;
    void read.read();
    return () => { latest.current = null; read.close(); };
  }, [grant, load, lock]);
  return {
    value, failed,
    retry() { setFailed(false); void latest.current?.read(); },
    replace(value: T) { latest.current?.replace(value); },
  };
}
