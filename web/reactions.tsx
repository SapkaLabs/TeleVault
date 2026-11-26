import { useEffect, useId, useState } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadReactionHistory, type Anchor, type ReactionCount, type ReactionHistory, type ReactionSnapshot } from "./reader-api";
import { copyEmojiAsText, CustomEmoji, type EmojiDisplay } from "./custom-emoji";

type Change = { count: ReactionCount; prior: number; kind: "dropped" | "decreased" | "returned" | "increased" | "appeared" | "after-absence" };
const signature = (count: ReactionCount) => `${count.kind}:${count.value}`;
const cursorKey = ({ cursor }: ReactionSnapshot) => `${cursor.batch}:${cursor.ordinal}`;
const changeLabels: Record<Change["kind"], string> = {
  dropped: "Fully withdrawn", decreased: "Partially withdrawn", returned: "Reappeared",
  increased: "Increased", appeared: "Newly observed", "after-absence": "Observed after absence",
};

export function reactionChanges(observations: ReactionSnapshot[]) {
  const seen = new Set<string>();
  let prior: ReactionSnapshot | undefined;
  const changes = new Map<string, Change[]>();
  const startsWithFirstCapture = observations.at(-1)?.earlier === false;
  for (const next of [...observations].reverse()) {
    if (prior) {
      const before = new Map(prior.counts.map(count => [signature(count), count]));
      const after = new Map(next.counts.map(count => [signature(count), count]));
      const transition: Change[] = [];
      for (const [key, original] of before) {
        const count = after.get(key) ?? { ...original, count: 0 };
        if (count.count < original.count)
          transition.push({ count, prior: original.count, kind: count.count === 0 ? "dropped" : "decreased" });
      }
      for (const [key, count] of after) {
        const previous = before.get(key)?.count ?? 0;
        if (count.count <= previous) continue;
        let kind: Change["kind"] = startsWithFirstCapture ? "appeared" : "after-absence";
        if (previous > 0) kind = "increased";
        else if (seen.has(key)) kind = "returned";
        transition.push({ count, prior: previous, kind });
      }
      changes.set(cursorKey(next), transition);
    }
    for (const count of next.counts) seen.add(signature(count));
    prior = next;
  }
  return changes;
}

type EmojiFallbacks = ReadonlyMap<string, string>;

export function reactionLabel(reaction: ReactionCount, fallbacks: EmojiFallbacks, emoji?: EmojiDisplay) {
  if (reaction.kind === "custom_emoji") return fallbacks.get(reaction.value) ?? emoji?.assets?.[reaction.value]?.fallback ?? "Custom emoji";
  return reaction.kind === "paid" ? "Telegram Star" : reaction.value;
}

function ReactionCountList({ counts, fallbacks, emoji }: { counts: ReactionCount[]; fallbacks: EmojiFallbacks; emoji?: EmojiDisplay }) {
  if (!counts.length) return <p className="note">No reactions in this observation.</p>;
  return <ul className="reaction-counts" aria-label="Observed reaction counts" onCopy={copyEmojiAsText}>
    {counts.map(count => {
      const label = reactionLabel(count, fallbacks, emoji);
      return <li key={signature(count)} aria-label={`${label}, ${count.count}`}>
        {count.kind === "custom_emoji" ? <CustomEmoji account={emoji?.account ?? 0} fallback={label} still={emoji?.still}
          asset={emoji?.ready ? emoji.assets?.[count.value] : undefined} />
          : <span>{count.kind === "paid" ? "⭐" : label}</span>}
        <strong>{count.count.toLocaleString()}</strong>
      </li>;
    })}
  </ul>;
}

export function ReactionHistoryList({ observations, fallbacks, emoji }: {
  observations: ReactionSnapshot[]; fallbacks: EmojiFallbacks; emoji?: EmojiDisplay;
}) {
  const { dateTime } = useDisplayTime();
  const changes = reactionChanges(observations);
  return <ol>{observations.map(item => {
    const transition = changes.get(cursorKey(item));
    return <li key={cursorKey(item)}>
      <p className="note">Observed <time dateTime={new Date(item.observed_at * 1000).toISOString()}>{dateTime(item.observed_at)}</time></p>
      <ReactionCountList counts={item.counts} fallbacks={fallbacks} emoji={emoji && { ...emoji, still: true }} />
      {transition && transition.length > 0 && <ul className="reaction-changes">{transition.map(change => <li key={signature(change.count)}>
        {reactionLabel(change.count, fallbacks, emoji)} · {changeLabels[change.kind]} · {change.prior.toLocaleString()} → {change.count.count.toLocaleString()}
      </li>)}</ul>}
      {!item.earlier && <p className="note">First captured reaction state</p>}
    </li>;
  })}</ol>;
}

export function ReactionCard({ snapshot, fallbacks, grant, account, anchor, lock, emoji }: {
  snapshot: ReactionSnapshot; fallbacks: EmojiFallbacks; grant: BrowserGrant;
  account: ChatScope["account"]; anchor: Anchor; lock: () => void; emoji?: EmojiDisplay;
}) {
  const id = useId();
  const [show, setShow] = useState(false);
  return <div className="message-reactions">
    <ReactionCountList counts={snapshot.counts} fallbacks={fallbacks} emoji={emoji} />
    {snapshot.earlier && <button className="quiet" aria-expanded={show} aria-controls={show ? id : undefined}
      onClick={() => setShow(value => !value)}>{show ? "Hide reaction history" : "Reaction history"}</button>}
    {show && <ReactionHistoryPanel id={id} key={cursorKey(snapshot)} grant={grant} account={account}
      anchor={anchor} lock={lock} fallbacks={fallbacks} ready={emoji?.ready === true} />}
  </div>;
}

function ReactionHistoryPanel({ id, grant, account, anchor, lock, fallbacks, ready }: {
  id: string; grant: BrowserGrant; account: ChatScope["account"]; anchor: Anchor; lock: () => void; fallbacks: EmojiFallbacks; ready: boolean;
}) {
  const [after, setAfter] = useState<ReactionSnapshot["cursor"] | null>(null);
  const [history, setHistory] = useState<ReactionHistory | null>(null);
  const [error, setError] = useState(false);
  const [loading, setLoading] = useState(true);
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setError(false);
    setLoading(true);
    void loadReactionHistory(grant, account, anchor, after, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setHistory(prior => {
        if (!after || !prior) return result;
        const present = new Set(prior.observations.map(cursorKey));
        return { ...result, emoji: { ...prior.emoji, ...result.emoji },
          observations: [...prior.observations, ...result.observations.filter(row => !present.has(cursorKey(row)))] };
      });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setError(true);
    }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [grant, account, anchor.chat, anchor.message, lock, after, retry]);

  return <section id={id} className="reaction-history" aria-label="Reaction history" aria-busy={loading}>
    <p className="note">Reaction totals are shown at the time TeleVault observed them.</p>
    {loading && <p role="status">Loading reaction observations…</p>}
    {error && <p className="error" role="alert">Could not load reaction observations.{" "}
      <button className="quiet" onClick={() => setRetry(value => value + 1)}>Retry</button></p>}
    {!!history?.observations.length && <ReactionHistoryList observations={history.observations} fallbacks={fallbacks}
      emoji={{ account, assets: history.emoji, ready, still: true }} />}
    {history?.next && <button className="quiet" disabled={loading} onClick={() => setAfter(history.next)}>Earlier observations</button>}
  </section>;
}
