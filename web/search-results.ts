import { type SearchResult } from "./reader-api";
import { HttpError } from "./protocol";

export type SearchPage = { kind: "first" } | { kind: "messages" | "transcripts"; after: number }
  | { kind: "chats"; after: NonNullable<SearchResult["chat_next"]> };

export function searchReadFailure(failure: unknown, telegramLink: boolean) {
  const status = failure instanceof HttpError ? failure.status : null;
  if (telegramLink) {
    if (status === 400) return { message: "Enter a supported Telegram message link.", retry: false };
    if (status === 404) return { message: "This message is unavailable in the current archive.", retry: false };
    return { message: "Could not look up this Telegram link.", retry: true };
  }
  return {
    message: status === 503 ? "Archive search is currently unavailable." : "Search failed.",
    retry: true,
  };
}

export function delayedSearch(timer: Pick<typeof globalThis, "setTimeout" | "clearTimeout"> = globalThis) {
  let pending: ReturnType<typeof setTimeout> | undefined;
  function cancel() {
    if (pending !== undefined) timer.clearTimeout(pending);
    pending = undefined;
  }
  return {
    queue(run: () => void) {
      cancel();
      pending = timer.setTimeout(() => {
        pending = undefined;
        run();
      }, 250);
    },
    cancel,
  };
}

function append<T>(current: T[], received: T[], key: (item: T) => number) {
  const found = new Set(received.map(key));
  return [...current.filter(item => !found.has(key(item))), ...received];
}

export function mergeSearchPage(current: SearchResult | null, received: SearchResult, page: SearchPage): SearchResult {
  if (!current || page.kind === "first") return received;
  switch (page.kind) {
    case "chats": return {
      ...received, chats: append(current.chats, received.chats, row => row.id), messages: current.messages, next: current.next,
      transcripts: current.transcripts, transcript_next: current.transcript_next,
    };
    case "messages": return {
      ...received, messages: append(current.messages, received.messages, row => row.key), chats: current.chats, chat_next: current.chat_next,
      transcripts: current.transcripts, transcript_next: current.transcript_next,
    };
    case "transcripts": return {
      ...received, transcripts: append(current.transcripts ?? [], received.transcripts ?? [], row => row.key),
      messages: current.messages, next: current.next, chats: current.chats, chat_next: current.chat_next,
    };
  }
}

function nextPage(results: SearchResult, kind: "messages" | "chats" | "transcripts"): SearchPage | null {
  switch (kind) {
    case "chats": return results.chat_next === null ? null : { kind, after: results.chat_next };
    case "messages": return results.next === null ? null : { kind, after: results.next };
    case "transcripts": return results.transcript_next == null ? null : { kind, after: results.transcript_next };
  }
}

// Reuse the normal page size and retain the loaded depth for each result section.
export async function refreshSearchResults(load: (page: SearchPage) => Promise<SearchResult>, previous: SearchResult | null) {
  let results = await load({ kind: "first" });
  if (!previous) return results;
  for (const kind of ["messages", "chats", "transcripts"] as const) {
    const target = previous[kind]?.length ?? 0;
    while ((results[kind]?.length ?? 0) < target) {
      const page = nextPage(results, kind);
      if (!page) break;
      const count = results[kind]?.length ?? 0;
      results = mergeSearchPage(results, await load(page), page);
      if ((results[kind]?.length ?? 0) <= count) break;
    }
  }
  return results;
}
