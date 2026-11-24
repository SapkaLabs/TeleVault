import { useEffect, useRef, useState } from "react";
import { archivedMessageLink } from "./reader-route";
import { type ChatScope } from "./protocol";

export async function copyArchiveLink(link: string, clipboard: Pick<Clipboard, "writeText"> | undefined) {
  if (clipboard) {
    try { await clipboard.writeText(link); return { kind: "copied" } as const; }
    catch { /* Select the URL in the reader. */ }
  }
  return { kind: "select", link } as const;
}

export function CopyMessageLink({ scope, message }: { scope: ChatScope; message: number }) {
  const [result, setResult] = useState<Awaited<ReturnType<typeof copyArchiveLink>> | null>(null);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (result?.kind === "select") {
      input.current?.focus();
      input.current?.select();
    }
  }, [result]);

  return <div className="copy-message-link">
    <button className="quiet" onClick={() => {
      const link = archivedMessageLink(location.origin, scope, message);
      void copyArchiveLink(link, navigator.clipboard).then(setResult);
    }}>Copy message link</button>
    {result?.kind === "copied" && <span role="status">Message link copied</span>}
    {result?.kind === "select" && <input ref={input} aria-label="Archived message link" value={result.link} readOnly />}
  </div>;
}
