import { useCallback, useEffect, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { authorize, type BrowserGrant } from "./protocol";
import { Reader } from "./reader";
type Access =
  | { kind: "opening" }
  | { kind: "approval"; code: string }
  | { kind: "locked" }
  | { kind: "open"; grant: BrowserGrant };

function App() {
  const [access, setAccess] = useState<Access>({ kind: "opening" });
  useEffect(() => {
    const pending = new AbortController();
    authorize(location.pathname, code => setAccess({ kind: "approval", code }), pending.signal).then(
      grant => { if (!pending.signal.aborted) setAccess({ kind: "open", grant }); },
      () => { if (!pending.signal.aborted) setAccess({ kind: "locked" }); },
    );
    const leave = () => {
      pending.abort();
      flushSync(() => setAccess({ kind: "locked" }));
    };
    addEventListener("pagehide", leave);
    return () => {
      removeEventListener("pagehide", leave);
      pending.abort();
    };
  }, []);

  const lock = useCallback(() => setAccess({ kind: "locked" }), []);
  if (access.kind === "open") {
    return <Reader grant={access.grant} lock={lock} />;
  }

  return (
    <main className="entry">
      <div className="wordmark">TeleVault</div>
      {access.kind === "opening" ? <p role="status">Opening your archive…</p> : access.kind === "approval" ? <>
        <h1>Approve this reader tab</h1>
        <p>Enter this code in the TeleVault desktop window.</p>
        <p><strong><output aria-label="Browser approval code">{access.code}</output></strong></p>
      </> : <>
        <h1>Archive locked</h1>
        <p>Open TeleVault.exe to access your archive in a new browser tab.</p>
      </>}
    </main>
  );
}

const container = document.getElementById("app");
if (container) createRoot(container).render(<App />);
