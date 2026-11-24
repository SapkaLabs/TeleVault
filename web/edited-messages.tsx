import { useEffect, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadEdited, type EditedPage } from "./reader-api";
import { viewerPath, type ChatFolder } from "./reader-route";

export function EditedMessages({ grant, scope, lock, navigate, folder, sequence }: {
  grant: BrowserGrant; scope: ChatScope; folder: ChatFolder; sequence: number; lock: () => void; navigate: Navigate;
}) {
  const { dateTime } = useDisplayTime();
  const [text, setText] = useState("");
  const [term, setTerm] = useState("");
  const [cursor, setCursor] = useState<EditedPage["next"]>(null);
  const [page, setPage] = useState<EditedPage | null>(null);
  const [error, setError] = useState("");
  const back = viewerPath(scope.account, scope.chat, undefined, folder);
  useEffect(() => {
    const controller = new AbortController();
    setError("");
    void loadEdited(grant, scope, term, cursor, controller.signal).then(next => {
      if (!controller.signal.aborted) setPage(current => !cursor || !current ? next : {
        ...next, messages: [...current.messages.filter(item => !next.messages.some(row => row.observation === item.observation)), ...next.messages],
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError("Could not load edited messages.");
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, term, cursor, lock, sequence]);

  return <section className="search-panel" onKeyDown={event => {
    if (event.key === "Escape") { event.preventDefault(); navigate(back); }
  }} aria-label="Edited messages">
    <Follow to={back} navigate={navigate} className="quiet">Clear Edited only</Follow>
    <h1 tabIndex={-1} data-page-heading>Edited messages</h1>
    <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      if (text.trim() === term && cursor === null) return;
      setPage(null);
      setCursor(null);
      setTerm(text.trim());
    }}>
      <label>Filter edited messages<input value={text} maxLength={128} onChange={event => setText(event.currentTarget.value)} /></label>
      <button className="quiet">Apply filter</button>
    </form>
    {error && <p className="error" role="alert">{error}</p>}
    {!page && !error && <p role="status">Loading edited messages…</p>}
    {page && <p className="note">{page.count === 1 ? "1 edited message" : `${page.count.toLocaleString()} edited messages`}</p>}
    <ul className="search-list">{page?.messages.map(row => <li key={row.observation}>
      <article className="search-hit">
        <small>Edited {dateTime(row.edited_at)}</small>
        <span>{row.text || "No retained text"}</span>
        <Follow to={viewerPath(scope.account, row.anchor.chat, { kind: "messages", id: row.anchor.message }, folder)}
          navigate={navigate}>Show in chat</Follow>
      </article>
    </li>)}</ul>
    {page?.next && <button className="quiet" onClick={() => setCursor(page.next)}>Load older edits</button>}
  </section>;
}
