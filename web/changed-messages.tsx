import { Fragment, useEffect, useState } from "react";
import { Follow, type Navigate } from "./dashboard";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadChanged, type ChangedPage } from "./reader-api";
import { viewerPath, type ChatFolder } from "./reader-route";

export function ChangedMessages({ grant, scope, lock, navigate, folder, sequence, kind }: {
  grant: BrowserGrant; scope: ChatScope; folder: ChatFolder; sequence: number; lock: () => void; navigate: Navigate;
  kind: "edited" | "deleted";
}) {
  const { dateTime, day, label } = useDisplayTime();
  const heading = kind === "edited" ? "Edited messages" : "Deleted messages";
  const [text, setText] = useState("");
  const [term, setTerm] = useState("");
  const [cursor, setCursor] = useState<ChangedPage["next"]>(null);
  const [page, setPage] = useState<ChangedPage | null>(null);
  const [error, setError] = useState("");
  const back = viewerPath(scope.account, scope.chat, undefined, folder);
  useEffect(() => {
    const controller = new AbortController();
    setError("");
    void loadChanged(grant, scope, kind, term, cursor, controller.signal).then(next => {
      if (!controller.signal.aborted) setPage(current => !cursor || !current ? next : {
        ...next, messages: [...current.messages.filter(item => !next.messages.some(row => row.observation === item.observation)), ...next.messages],
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(`Could not load ${kind} messages.`);
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, term, cursor, lock, sequence, kind]);

  return <section className="search-panel" onKeyDown={event => {
    if (event.key === "Escape") { event.preventDefault(); navigate(back); }
  }} aria-label={heading}>
    <Follow to={back} navigate={navigate} className="quiet">{kind === "edited" ? "Clear Edited only" : "Clear Deleted only"}</Follow>
    <h1 tabIndex={-1} data-page-heading>{heading}</h1>
    <form className="settings-form" onSubmit={event => {
      event.preventDefault();
      if (text.trim() === term && cursor === null) return;
      setPage(null);
      setCursor(null);
      setTerm(text.trim());
    }}>
      <label>Filter {kind} messages<input value={text} maxLength={128} onChange={event => setText(event.currentTarget.value)} /></label>
      <button className="quiet">Apply filter</button>
    </form>
    {error && <p className="error" role="alert">{error}</p>}
    {!page && !error && <p role="status">Loading {kind} messages…</p>}
    {page && <p className="note">{page.count.toLocaleString()} {kind} {page.count === 1 ? "message" : "messages"}</p>}
    <ul className="search-list">{page?.messages.map((row, index, rows) => {
      const prior = rows[index - 1];
      return <Fragment key={row.observation}>
        {kind === "deleted" && (!prior || day(prior.time) !== day(row.time)) && <li className="note">{label(row.time)}</li>}
        <li><article className="search-hit">
          <small>{kind === "edited" ? "Edited" : "Observed deleted"} {dateTime(row.time)}</small>
          <span>{row.text || "No retained text"}</span>
          <Follow to={viewerPath(scope.account, row.anchor.chat, { kind: "messages", id: row.anchor.message }, folder)}
            navigate={navigate}>Show in chat</Follow>
        </article></li>
      </Fragment>;
    })}</ul>
    {page?.next && <button className="quiet" onClick={() => setCursor(page.next)}>Load older results</button>}
  </section>;
}
