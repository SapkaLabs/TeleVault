import { useEffect, useRef, useState } from "react";
import { type Media } from "./reader-api";

export function previewSize(width: number | null | undefined, height: number | null | undefined) {
  return width && height && width > 0 && height > 0
    ? { ratio: width / height, width, height }
    : { ratio: 4 / 3, width: undefined, height: undefined };
}

export function GalleryThumbnail({ item, source, label }: { item: Media; source: string; label: string }) {
  const frame = useRef<HTMLDivElement>(null);
  const [loaded, setLoaded] = useState(false);
  const [failed, setFailed] = useState(false);
  const video = item.preview?.startsWith("video/") === true;

  useEffect(() => {
    const element = frame.current;
    if (!video || !element) return;
    const observer = new IntersectionObserver(([entry]) => {
      if (!entry?.isIntersecting) return;
      setLoaded(true);
      observer.disconnect();
    }, { rootMargin: "100px" });
    observer.observe(element);
    return () => observer.disconnect();
  }, [video]);

  return <div className="media-placeholder" ref={frame}>
    {!failed && item.preview?.startsWith("image/") && item.preview !== "image/gif"
      ? <img src={source} alt={label} loading="lazy" decoding="async" width={item.width ?? undefined}
          height={item.height ?? undefined} onError={() => setFailed(true)} />
      : !failed && video && loaded
        ? <video src={source + "#t=0.1"} aria-label={label} muted playsInline preload="metadata" onError={() => setFailed(true)} />
        : <span>{label}</span>}
  </div>;
}

export function InlineMedia({ item, label, source }: { item: Media; label: string; source: string }) {
  const frame = useRef<HTMLDivElement>(null);
  const [visible, setVisible] = useState(false);
  const [reduced, setReduced] = useState(() => matchMedia("(prefers-reduced-motion: reduce)").matches);
  const [optedIn, setOptedIn] = useState(false);
  const [muted, setMuted] = useState(true);
  const [error, setError] = useState(false);
  const round = item.kind === "round_video";
  const animation = round || item.preview === "image/gif" || item.kind === "animation" || item.kind === "sticker" && item.preview === "image/webp";
  useEffect(() => {
    if (!animation || !frame.current) return;
    const observer = new IntersectionObserver(([entry]) => setVisible(entry?.isIntersecting ?? false), { threshold: 0.2 });
    observer.observe(frame.current);
    return () => observer.disconnect();
  }, [animation]);
  useEffect(() => {
    const preference = matchMedia("(prefers-reduced-motion: reduce)");
    const apply = () => setReduced(preference.matches);
    preference.addEventListener("change", apply);
    return () => preference.removeEventListener("change", apply);
  }, []);
  const playing = !animation || visible && (!reduced || optedIn);
  const size = previewSize(item.width, item.height);
  return <div className="inline-media" ref={frame} data-round={round}
    style={{ aspectRatio: round ? 1 : size.ratio }}>
    {error ? <p className="note" role="status">The saved {label.toLowerCase()} could not be previewed.</p>
      : playing ? item.preview?.startsWith("image/")
        ? <img src={source} alt={label} width={size.width} height={size.height} loading="lazy" onError={() => setError(true)} />
        : <video src={source} controls={!animation || round} autoPlay={animation} loop={animation && !round}
          muted={animation && muted} preload="metadata" playsInline aria-label={label} onError={() => setError(true)} />
      : reduced && <button className="quiet" onClick={() => setOptedIn(true)}>Play {label.toLowerCase()}</button>}
    {round && playing && !error && <button className="quiet round-sound" onClick={() => setMuted(value => !value)}>
      {muted ? "Unmute" : "Mute"}
    </button>}
  </div>;
}
