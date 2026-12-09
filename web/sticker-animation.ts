import type { AnimationItem } from "lottie-web";
import { type Media } from "./reader-api";

export type StickerFormat = "image" | "video" | "tgs" | "unsupported";
export type AnimationChoice = "system" | "play" | "pause";

export function stickerFormat(media: Media): StickerFormat {
  if (media.preview === "image/png" || media.preview === "image/webp" || media.preview === "image/jpeg") return "image";
  if (media.preview === "video/webm" || media.preview === "video/mp4") return "video";
  if (media.mime === "application/x-tgsticker") return "tgs";
  return "unsupported";
}

export function wantsAnimation(visible: boolean, reduced: boolean, choice: AnimationChoice) {
  return visible && (choice === "play" || choice === "system" && !reduced);
}

export function animationBudget(limit: number) {
  const candidates = new Set<symbol>();
  const subscribers = new Set<() => void>();
  let playing = new Set<symbol>();
  return {
    active: (item: symbol) => playing.has(item),
    subscribe(callback: () => void) {
      subscribers.add(callback);
      return () => { subscribers.delete(callback); };
    },
    update(item: symbol, eligible: boolean) {
      if (eligible === candidates.has(item)) return;
      if (eligible) candidates.add(item);
      else candidates.delete(item);
      const next = new Set([...candidates].slice(0, limit));
      if (next.size === playing.size && [...next].every(candidate => playing.has(candidate))) return;
      playing = next;
      for (const subscriber of subscribers) subscriber();
    },
  };
}

type RecordValue = Record<string, unknown>;
function record(value: unknown): value is RecordValue {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}
function numberWithin(value: unknown, minimum: number, maximum: number): value is number {
  return typeof value === "number" && Number.isFinite(value) && value >= minimum && value <= maximum;
}

export function inlineStickerAnimation(value: unknown): RecordValue {
  const malformed = () => new Error("This archive animation cannot be previewed.");
  if (!record(value) || !numberWithin(value.w, 1, 512) || !numberWithin(value.h, 1, 512) ||
      !numberWithin(value.fr, 1, 60) || !numberWithin(value.ip, 0, 180) ||
      !numberWithin(value.op, value.ip + 1, value.ip + value.fr * 3) || typeof value.v !== "string" ||
      !Array.isArray(value.layers) || value.fonts != null || value.chars != null) throw malformed();

  const pending: { data: unknown; depth: number }[] = [{ data: value, depth: 0 }];
  let visited = 0;
  while (pending.length > 0) {
    const entry = pending.pop();
    if (!entry) break;
    if (++visited > 50_000 || entry.depth > 64) throw malformed();
    if (typeof entry.data === "number" && !Number.isFinite(entry.data)) throw malformed();
    if (record(entry.data)) {
      if (typeof entry.data.x === "string" || Object.hasOwn(entry.data, "__proto__") ||
          Object.hasOwn(entry.data, "constructor") || Object.hasOwn(entry.data, "prototype")) throw malformed();
      for (const child of Object.values(entry.data)) pending.push({ data: child, depth: entry.depth + 1 });
    } else if (Array.isArray(entry.data)) {
      for (const child of entry.data) pending.push({ data: child, depth: entry.depth + 1 });
    }
  }

  const assets = new Map<string, unknown[]>();
  if (value.assets != null) {
    if (!Array.isArray(value.assets) || value.assets.length > 64) throw malformed();
    for (const asset of value.assets) {
      if (!record(asset) || typeof asset.id !== "string" || assets.has(asset.id) ||
          !Array.isArray(asset.layers) || asset.p != null || asset.u != null) throw malformed();
      assets.set(asset.id, asset.layers);
    }
  }
  const done = new Set<string>();
  const underway = new Set<string>();
  function validateLayers(layers: unknown[]) {
    if (layers.length > 128) throw malformed();
    for (const layer of layers) {
      if (!record(layer) || (layer.ty !== 0 && layer.ty !== 3 && layer.ty !== 4)) throw malformed();
      if (layer.ty !== 0) continue;
      const id = layer.refId;
      if (typeof id !== "string" || underway.has(id)) throw malformed();
      if (done.has(id)) continue;
      const nested = assets.get(id);
      if (!nested) throw malformed();
      underway.add(id);
      validateLayers(nested);
      underway.delete(id);
      done.add(id);
    }
  }
  validateLayers(value.layers);
  for (const layers of assets.values()) validateLayers(layers);
  return value;
}

async function readLimited(stream: ReadableStream<Uint8Array>, limit: number) {
  const reader = stream.getReader();
  const bytes = new Uint8Array(limit);
  let length = 0;
  try {
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      if (length + value.length > limit) throw new Error("Archive animation is too large.");
      bytes.set(value, length);
      length += value.length;
    }
    return bytes.slice(0, length);
  } finally { await reader.cancel().catch(() => undefined); }
}

export async function decodeSticker(body: ReadableStream<Uint8Array>) {
  const compressed = await readLimited(body, 128 * 1024);
  const json = await readLimited(new Blob([compressed]).stream().pipeThrough(new DecompressionStream("gzip")), 512 * 1024);
  const parsed: unknown = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(json));
  return inlineStickerAnimation(parsed);
}

export function mountStickerAnimation(surface: HTMLElement, source: string,
  ready: (player: AnimationItem) => void, failed: () => void) {
  const operation = new AbortController();
  const { signal } = operation;
  let player: AnimationItem | undefined;

  function reportFailure() {
    if (!signal.aborted) failed();
  }

  async function load() {
    const response = await fetch(source, { signal, cache: "no-store" });
    if (!response.ok || !response.body) throw new Error("Archive animation unavailable.");
    const data = await decodeSticker(response.body);
    if (signal.aborted) return;
    const { default: lottie } = await import("lottie-web/build/player/lottie_light_canvas");
    if (signal.aborted) return;
    const animation = lottie.loadAnimation({ container: surface, renderer: "canvas", animationData: data, loop: true, autoplay: false });
    player = animation;
    animation.addEventListener("data_failed", reportFailure);
    animation.addEventListener("DOMLoaded", () => {
      if (signal.aborted) return;
      animation.goToAndStop(0, true);
      ready(animation);
    });
  }

  void load().catch(reportFailure);
  return () => { operation.abort(); player?.destroy(); };
}
