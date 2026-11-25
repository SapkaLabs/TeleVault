import { useEffect, useLayoutEffect, useMemo, useReducer, useRef, useState } from "react";
import { type Media } from "./reader-api";
import { observeMediaVisibility, videoPlayback, type VideoPlaybackFailure } from "./media-playback";

export function previewSize(width: number | null | undefined, height: number | null | undefined) {
  return width && height && width > 0 && height > 0
    ? { ratio: width / height, width, height }
    : { ratio: 4 / 3, width: undefined, height: undefined };
}

export function GalleryThumbnail({ item, source, label }: { item: Media; source: string; label: string }) {
  const frame = useRef<HTMLSpanElement>(null);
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

  return <span className="media-placeholder" ref={frame}>
    {!failed && item.preview?.startsWith("image/") && item.preview !== "image/gif"
      ? <img src={source} alt={label} loading="lazy" decoding="async" width={item.width ?? undefined}
          height={item.height ?? undefined} onError={() => setFailed(true)} />
      : !failed && video && loaded
        ? <video src={source + "#t=0.1"} aria-label={label} muted playsInline preload="metadata" onError={() => setFailed(true)} />
        : <span>{label}</span>}
  </span>;
}

type InlineMotion = { visible: boolean; requested: boolean; muted: boolean };
type MotionAction = { kind: "visibility"; visible: boolean } | { kind: "play" } | { kind: "mute"; muted: boolean };
export const initialInlineMotion: InlineMotion = { visible: false, requested: false, muted: true };

export function updateInlineMotion(current: InlineMotion, action: MotionAction): InlineMotion {
  switch (action.kind) {
    case "visibility":
      if (!action.visible) return initialInlineMotion;
      return current.visible ? current : { ...current, visible: true };
    case "play": return { ...current, requested: true };
    case "mute": return current.visible && action.muted !== current.muted ? { ...current, muted: action.muted } : current;
  }
}

export function inlineMediaShouldPlay(animated: boolean, reduced: boolean, motion: InlineMotion) {
  return !animated || motion.visible && (!reduced || motion.requested);
}

export function releaseInlineVideo(clip: Pick<HTMLVideoElement, "pause" | "removeAttribute" | "load">) {
  clip.pause();
  clip.removeAttribute("src");
  clip.load();
}

export function InlineMedia({ item, label, source }: { item: Media; label: string; source: string }) {
  const frame = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const [motion, updateMotion] = useReducer(updateInlineMotion, initialInlineMotion);
  const [reduced, setReduced] = useState(() => typeof matchMedia !== "undefined" && matchMedia("(prefers-reduced-motion: reduce)").matches);
  const [error, setError] = useState(false);
  const [failure, setFailure] = useState<VideoPlaybackFailure | null>(null);
  const playback = useMemo(() => videoPlayback(setFailure), []);
  const round = item.kind === "round_video";
  const animation = round || item.preview === "image/gif" || item.kind === "animation" || item.kind === "sticker" && item.preview === "image/webp";
  useEffect(() => {
    if (!animation || !frame.current) return;
    return observeMediaVisibility(frame.current, visible => {
      if (round && !visible) playback.stop(video.current);
      updateMotion({ kind: "visibility", visible });
    });
  }, [animation, playback, round]);
  useEffect(() => {
    const preference = matchMedia("(prefers-reduced-motion: reduce)");
    const apply = () => setReduced(preference.matches);
    preference.addEventListener("change", apply);
    return () => preference.removeEventListener("change", apply);
  }, []);
  const playing = inlineMediaShouldPlay(animation, reduced, motion);
  const isImage = item.preview?.startsWith("image/") === true;
  const unavailable = error || failure === "unavailable";
  const showVideo = (round ? motion.visible : playing) && !unavailable && !isImage;
  useLayoutEffect(() => {
    const clip = video.current;
    if (!showVideo || !clip) return;
    clip.src = source;
    return () => { playback.stop(); releaseInlineVideo(clip); };
  }, [showVideo, source, playback]);

  useEffect(() => {
    const clip = video.current;
    if (!round || !showVideo || !clip) return;
    if (!playing) playback.stop(clip);
    else if (failure === null) void playback.play(clip);
  }, [round, showVideo, playing, failure, playback, source]);

  function playPreview() {
    updateMotion({ kind: "play" });
    const clip = video.current;
    if (round && clip) {
      void playback.play(clip);
      clip.focus({ preventScroll: true });
    }
  }

  function toggleSound() {
    const clip = video.current;
    if (!clip) return;
    clip.muted = !clip.muted;
    updateMotion({ kind: "mute", muted: clip.muted });
  }

  const needsPlay = !unavailable && (round ? showVideo && (!playing || failure === "blocked") : !playing && reduced);
  const size = previewSize(item.width, item.height);
  return <div className="inline-media" ref={frame} data-round={round}
    style={{ aspectRatio: round ? 1 : size.ratio }}>
    {unavailable ? <p className="note" role="status">The saved {label.toLowerCase()} could not be previewed.</p>
      : isImage ? playing && <img src={source} alt={label} width={size.width} height={size.height} loading="lazy" onError={() => setError(true)} />
        : showVideo && <video ref={video} controls={!animation || round} autoPlay={animation && !round} loop={animation && !round}
          muted={animation && motion.muted} preload="metadata" playsInline aria-label={label} onError={() => setError(true)}
          onPlaying={() => {
            if (!round) return;
            setFailure(null);
            if (motion.visible && !playing) updateMotion({ kind: "play" });
          }}
          onVolumeChange={event => { if (round) updateMotion({ kind: "mute", muted: event.currentTarget.muted }); }} />}
    {needsPlay && <button type="button" className={round ? "quiet round-play" : "quiet"} onClick={playPreview}>
      {round ? "Play round video" : `Play ${label.toLowerCase()}`}
    </button>}
    {round && showVideo && <button type="button" className="quiet round-sound" onClick={toggleSound}
      aria-label={motion.muted ? "Unmute round video" : "Mute round video"}>
      {motion.muted ? "Unmute" : "Mute"}
    </button>}
  </div>;
}
