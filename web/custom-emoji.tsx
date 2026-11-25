import { useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type ClipboardEvent } from "react";
import { type AnimationItem } from "lottie-web";
import { mediaUrl } from "./media";
import { type EmojiAsset, type EmojiAssets } from "./reader-api";
import { animationBudget, decodeSticker } from "./sticker-animation";
import { observeMediaVisibility, videoPlayback, type VideoPlaybackFailure } from "./media-playback";

const emojiAnimations = animationBudget(8);
export type EmojiDisplay = { account: number; assets: EmojiAssets | null | undefined; ready: boolean; still?: boolean };

function accessibleLabel(label: string) {
  return label === "Custom emoji" ? label : `Custom emoji ${label}`;
}

export function wantsEmojiAnimation(visible: boolean, reduced: boolean, still: boolean, failure: VideoPlaybackFailure | null = null) {
  return visible && !reduced && !still && failure === null;
}

export function copyEmojiAsText(event: ClipboardEvent<HTMLElement>) {
  if (event.defaultPrevented) return;
  const selected = event.currentTarget.ownerDocument.getSelection();
  const text = selected?.toString();
  if (!selected || !text || !Array.from(event.currentTarget.querySelectorAll("[data-custom-emoji]"))
    .some(node => selected.containsNode(node, true))) return;
  event.clipboardData.setData("text/plain", text);
  event.preventDefault();
}

export function CustomEmoji({ asset, account, fallback, still = false }: {
  asset?: EmojiAsset; account: number; fallback: string; still?: boolean;
}) {
  const label = fallback || asset?.fallback || "Custom emoji";
  if (!asset) return <span data-custom-emoji className="custom-emoji-text" aria-label={accessibleLabel(label)}>{label}</span>;
  return <EmojiOriginal key={`${account}/${asset.media}`} asset={asset} account={account} label={label} still={still} />;
}

function EmojiOriginal({ asset, account, label, still }: {
  asset: EmojiAsset; account: number; label: string; still: boolean;
}) {
  const element = useRef<HTMLSpanElement>(null);
  const canvas = useRef<HTMLSpanElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const [ticket] = useState(() => Symbol("custom emoji"));
  const [visible, setVisible] = useState(false);
  const [viewed, setViewed] = useState(false);
  const [ready, setReady] = useState(false);
  const [assetError, setAssetError] = useState(false);
  const [playbackFailure, setPlaybackFailure] = useState<VideoPlaybackFailure | null>(null);
  const playback = useMemo(() => videoPlayback(setPlaybackFailure), []);
  const [reduced, setReduced] = useState(true);
  const [player, setPlayer] = useState<AnimationItem | null>(null);
  const moving = asset.format !== "image";
  const source = mediaUrl(account, asset.media, asset.format !== "tgs");
  const failed = assetError || playbackFailure === "unavailable";
  const eligible = moving && ready && !assetError && wantsEmojiAnimation(visible, reduced, still, playbackFailure);
  const playing = useSyncExternalStore(emojiAnimations.subscribe, () => emojiAnimations.active(ticket), () => false);

  useEffect(() => {
    if (!moving || !element.current) return;
    const preference = matchMedia("(prefers-reduced-motion: reduce)");
    const change = () => setReduced(preference.matches);
    const disconnect = observeMediaVisibility(element.current, onScreen => {
      setVisible(onScreen);
      if (onScreen) setViewed(true);
    });
    change();
    preference.addEventListener("change", change);
    return () => { disconnect(); preference.removeEventListener("change", change); };
  }, [moving]);

  useEffect(() => {
    emojiAnimations.update(ticket, eligible);
  }, [ticket, eligible]);
  useEffect(() => () => emojiAnimations.update(ticket, false), [ticket]);

  useEffect(() => {
    if (asset.format !== "tgs" || !viewed || failed || !canvas.current) return;
    const operation = new AbortController();
    const surface = canvas.current;
    let original: AnimationItem | null = null;
    void (async () => {
      const response = await fetch(source, { signal: operation.signal, cache: "no-store" });
      if (!response.ok || !response.body) throw new Error("Custom emoji unavailable.");
      const data = await decodeSticker(response.body);
      if (operation.signal.aborted) return;
      const { default: lottie } = await import("lottie-web/build/player/lottie_light_canvas");
      if (operation.signal.aborted) return;
      original = lottie.loadAnimation({ container: surface, renderer: "canvas", animationData: data, loop: true, autoplay: false });
      original.addEventListener("data_failed", () => { if (!operation.signal.aborted) setAssetError(true); });
      original.addEventListener("DOMLoaded", () => {
        if (operation.signal.aborted) return;
        original?.goToAndStop(0, true);
        setPlayer(original);
        setReady(true);
      });
    })().catch(() => { if (!operation.signal.aborted) setAssetError(true); });
    return () => { operation.abort(); original?.destroy(); };
  }, [asset.format, source, viewed, failed]);

  useLayoutEffect(() => {
    const clip = video.current;
    if (playing && eligible) {
      player?.play();
      if (clip) void playback.play(clip);
    } else {
      player?.pause();
      playback.stop(clip);
      if (still || reduced) {
        player?.goToAndStop(0, true);
        if (clip?.readyState && clip.currentTime !== 0) clip.currentTime = 0;
      }
    }
  }, [playing, eligible, player, still, reduced, viewed, playback]);

  useEffect(() => {
    const clip = video.current;
    return () => playback.stop(clip);
  }, [playback, source]);

  return <span data-custom-emoji className="custom-emoji-text" ref={element} aria-label={accessibleLabel(label)}
    data-art={ready && !failed}>
    <span className="custom-emoji-fallback">{label}</span>
    {!failed && <span className="custom-emoji-art" aria-hidden="true">
      {asset.format === "image" ? <img src={source} loading="lazy" alt="" draggable={false}
        onLoad={() => setReady(true)} onError={() => setAssetError(true)} /> :
        asset.format === "video" ? <video ref={video} src={viewed ? source : undefined}
          muted playsInline loop preload="auto" onLoadedData={() => setReady(true)} onError={() => setAssetError(true)} /> :
          <span ref={canvas} />}
    </span>}
  </span>;
}
