import { useEffect, useState } from "react";
import { CustomEmoji } from "./custom-emoji";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadForum, type Forum } from "./reader-api";

export function ForumTopics({ grant, scope, selected, resolved, revision, mediaReady, lock, open, all }: {
  grant: BrowserGrant; scope: ChatScope; selected?: number; resolved: number | null | undefined; revision?: number;
  mediaReady: boolean;
  lock: () => void; open: (topic: number) => void; all: () => void;
}) {
  const [forum, setForum] = useState<Forum | null>(null);
  const [error, setError] = useState(false);
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setError(false);
    void loadForum(grant, scope, controller.signal).then(found => {
      if (!controller.signal.aborted) setForum(found);
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(true);
    });
    return () => controller.abort();
  }, [grant, scope.account, scope.chat, revision, lock, retry]);
  if (!forum?.forum && selected === undefined && !error) return null;
  return <ForumTopicList forum={forum} selected={selected} resolved={resolved} open={open} all={all}
    account={scope.account} mediaReady={mediaReady}
    retry={error ? () => setRetry(value => value + 1) : undefined} />;
}

export function ForumTopicList({ forum, selected, resolved, open, all, retry, account, mediaReady }: {
  forum: Forum | null; selected?: number; resolved?: number | null; open: (topic: number) => void; all: () => void; retry?: () => void;
  account: ChatScope["account"]; mediaReady: boolean;
}) {
  const current = forum?.topics.find(topic => resolved === topic.id);
  const fallback = selected !== undefined && resolved === null;
  return <section className="forum-topics" aria-label="Forum topics">
    <div className="forum-heading">
      {current && <strong>{current.title}</strong>}
      {selected !== undefined && <button type="button" className="quiet" onClick={all}>View all messages</button>}
      {retry && <button type="button" className="quiet" onClick={retry}>Retry topics</button>}
    </div>
    {fallback && <p className="note" role="status">This topic was not captured. Showing all messages.</p>}
    {forum?.forum && <details>
      <summary>Forum topics</summary>
      <ul>{forum.topics.map(topic => {
        const icon = mediaReady && topic.icon_emoji ? forum.emoji?.[topic.icon_emoji] : undefined;
        const fallback = topic.id === 1 ? "#" : topic.icon_emoji ? "◆" : "●";
        return <li key={topic.id}>
          <button type="button" className="quiet" aria-current={resolved === topic.id ? "page" : undefined} onClick={() => open(topic.id)}>
            <span aria-hidden="true" className="topic-icon" style={{ backgroundColor: topic.icon_color === null ? undefined
              : `#${topic.icon_color.toString(16).padStart(6, "0")}` }}>
              {icon ? <CustomEmoji asset={icon} account={account} fallback={icon.fallback ?? fallback} still /> : fallback}
            </span>
            <strong>{topic.title}</strong>
            <span className="note">{topic.messages.toLocaleString()} {topic.messages === 1 ? "message" : "messages"}
              {topic.pinned && " · Pinned"}{topic.closed && " · Closed"}</span>
          </button>
        </li>;
      })}</ul>
    </details>}
  </section>;
}
