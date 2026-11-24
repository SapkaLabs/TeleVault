import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { type AnimationItem } from "lottie-web";
import { type Media } from "./reader-api";
import { animationBudget, decodeSticker, stickerFormat, wantsAnimation, type AnimationChoice } from "./sticker-animation";

const stickers = animationBudget(4);

export function StickerPreview({ item, label, source }: { item: Media; label: string; source: string }) {
  const format = stickerFormat(item);
  const frame = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const canvas = useRef<HTMLDivElement>(null);
  const [ticket] = useState(() => Symbol("sticker"));
  const [choice, setChoice] = useState<AnimationChoice>("system");
  const [reduced, setReduced] = useState(() => typeof matchMedia !== "undefined" && matchMedia("(prefers-reduced-motion: reduce)").matches);
  const [visibility, setVisibility] = useState({ onScreen: false, viewed: false });
  const [error, setError] = useState(false);
  const [animation, setAnimation] = useState<AnimationItem | null>(null);
  const moving = format === "tgs" || format === "video";
  const eligible = moving && !error && wantsAnimation(visibility.onScreen, reduced, choice);
  const playing = useSyncExternalStore(stickers.subscribe, () => stickers.active(ticket), () => false);

  useEffect(() => {
    if (!moving || !frame.current) return;
    const element = frame.current;
    const preference = matchMedia("(prefers-reduced-motion: reduce)");
    const update = () => setReduced(preference.matches);
    preference.addEventListener("change", update);
    const observer = new IntersectionObserver(([entry]) => {
      const onScreen = entry?.isIntersecting === true;
      setVisibility(previous => ({ onScreen, viewed: previous.viewed || onScreen }));
    }, { threshold: 0.2 });
    observer.observe(element);
    return () => { observer.disconnect(); preference.removeEventListener("change", update); };
  }, [moving]);

  useEffect(() => {
    stickers.update(ticket, eligible);
    return () => stickers.update(ticket, false);
  }, [ticket, eligible]);

  useEffect(() => {
    if (format !== "tgs" || !visibility.viewed || !canvas.current || error) return;
    const operation = new AbortController();
    const surface = canvas.current;
    let player: AnimationItem | null = null;
    void (async () => {
      const response = await fetch(source, { signal: operation.signal, cache: "no-store" });
      if (!response.ok || !response.body) throw new Error("Sticker unavailable.");
      const data = await decodeSticker(response.body);
      if (operation.signal.aborted) return;
      const { default: lottie } = await import("lottie-web/build/player/lottie_light_canvas");
      if (operation.signal.aborted) return;
      player = lottie.loadAnimation({ container: surface, renderer: "canvas", animationData: data, loop: true, autoplay: false });
      player.addEventListener("data_failed", () => { if (!operation.signal.aborted) setError(true); });
      player.addEventListener("DOMLoaded", () => {
        if (operation.signal.aborted) return;
        player?.goToAndStop(0, true);
        setAnimation(player);
      });
    })().catch(() => { if (!operation.signal.aborted) setError(true); });
    return () => { operation.abort(); player?.destroy(); };
  }, [format, source, visibility.viewed, error]);

  useEffect(() => {
    const clip = video.current;
    if (playing) {
      animation?.play();
      if (clip) void clip.play().catch((failure: unknown) => {
        if (clip.isConnected && (!(failure instanceof DOMException) || failure.name !== "AbortError")) setError(true);
      });
    } else {
      animation?.pause();
      clip?.pause();
    }
  }, [playing, animation, visibility.viewed]);

  const automatic = choice === "system" && !reduced || choice === "play";
  return <div className="sticker-preview" ref={frame} role="group" aria-label={label}>
    {format === "unsupported" || error ? <p className="note" role="status">Sticker preview unavailable.</p>
      : format === "image" ? <img src={source} alt={label} loading="lazy" onError={() => setError(true)} />
        : format === "video"
          ? <video ref={video} src={visibility.viewed ? source : undefined} aria-label={label} playsInline muted loop
            preload="metadata" onError={() => setError(true)} />
          : <div className="sticker-canvas" ref={canvas} role="img" aria-label={label} />}
    {moving && !error && <button type="button" className="quiet" onClick={() => setChoice(automatic ? "pause" : "play")}>
      {automatic ? "Pause sticker" : "Play sticker"}
    </button>}
  </div>;
}
