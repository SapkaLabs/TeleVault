import { useCallback, useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { authorize, type BrowserGrant } from "./protocol";
import { Reader } from "./reader";
declare function takeBootstrap(): string;

type Access =
  | { kind: "opening" }
  | { kind: "locked" }
  | { kind: "open"; grant: BrowserGrant };

function App() {
  const [access, setAccess] = useState<Access>({ kind: "opening" });
  useEffect(() => {
    let active = true;
    authorize(takeBootstrap()).then(
      grant => { if (active) setAccess({ kind: "open", grant }); },
      () => { if (active) setAccess({ kind: "locked" }); },
    );
    return () => { active = false; };
  }, []);

  const lock = useCallback(() => setAccess({ kind: "locked" }), []);
  if (access.kind === "open") {
    return <Reader grant={access.grant} lock={lock} />;
  }

  return (
    <main className="entry">
      <div className="wordmark">TeleVault</div>
      {access.kind === "opening" ? <p role="status">Opening your archive…</p> : <>
        <h1>Archive locked</h1>
        <p>Open TeleVault.exe to access your archive in a new browser tab.</p>
      </>}
    </main>
  );
}

const container = document.getElementById("app");
if (container) createRoot(container).render(<App />);
