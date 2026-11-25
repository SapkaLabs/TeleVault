import { createContext, useContext, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { mediaUrl } from "./media";
import { auth, request, type BrowserGrant, type ChatScope } from "./protocol";
import { type Media } from "./reader-api";

type Account = ChatScope["account"];
type AudioKind = "voice" | "audio";
type Track = { id: number; kind: AudioKind; title: string };
type Queue = { account: Account; grant: BrowserGrant; tracks: Track[]; index: number };
type AudioCommands = { account: Account; play: (items: Media[], id: number) => void };
const commands = createContext<AudioCommands | null>(null);
export const useArchiveAudio = () => useContext(commands);

function isAudioPreview(kind: Media["kind"], preview: string | null) {
  return preview?.startsWith("audio/") || (kind === "audio" && preview === "video/mp4");
}

export function audioTrack(media: Media): Track | null {
  if (media.kind && media.kind !== "voice" && media.kind !== "audio" && media.kind !== "file" && media.kind !== "other") return null;
  if (media.state !== "available" || !isAudioPreview(media.kind, media.preview)) return null;
  const kind = media.kind === "voice" ? "voice" : "audio";
  return { id: media.id, kind, title: media.name ?? (kind === "voice" ? "Voice message" : "Audio file") };
}

export function audioQueue(account: Account, grant: BrowserGrant, items: Media[], id: number): Queue | null {
  const tracks = items.map(audioTrack).filter(track => track !== null);
  const index = tracks.findIndex(track => track.id === id);
  return index < 0 ? null : { account, grant, tracks, index };
}

export function admittedAudioQueue(queue: Queue | null, account: Account | null, grant: BrowserGrant, ready: boolean) {
  return ready && queue?.account === account && queue.grant === grant ? queue : null;
}

export function advanceAudio(queue: Queue, by: -1 | 1): Queue {
  const index = queue.index + by;
  return index >= 0 && index < queue.tracks.length ? { ...queue, index } : queue;
}

export function seekAudio(clock: Pick<HTMLAudioElement, "currentTime" | "duration">, position: number) {
  if (Number.isFinite(position) && Number.isFinite(clock.duration))
    clock.currentTime = Math.max(0, Math.min(clock.duration, position));
}

export function stopAudio(audio: Pick<HTMLAudioElement, "pause" | "removeAttribute" | "load">) {
  audio.pause();
  audio.removeAttribute("src");
  audio.load();
}

export async function loadAudioSource(audio: Pick<HTMLAudioElement, "src" | "playbackRate">, { account, track, grant, signal, rate }: {
  account: Account; track: Track; grant: BrowserGrant; signal: AbortSignal; rate: () => number;
}) {
  const url = mediaUrl(account, track.id, true);
  const response = await request(url, { method: "HEAD", headers: auth(grant), signal });
  signal.throwIfAborted();
  if (!isAudioPreview(track.kind, response.headers.get("Content-Type"))) throw new Error("Recording preview is unavailable.");
  audio.src = url;
  audio.playbackRate = rate();
}

const rates = [0.5, 1, 1.5, 2];
type AudioRates = Record<AudioKind, number>;
export function chooseAudioRate(speeds: AudioRates, kind: AudioKind, speed: number) {
  return rates.includes(speed) ? { ...speeds, [kind]: speed } : speeds;
}

export function ArchiveAudio({ account, grant, ready, children }: {
  account: Account | null; grant: BrowserGrant; ready: boolean; children: ReactNode;
}) {
  const [queue, setQueue] = useState<Queue | null>(null);
  const [launch, setLaunch] = useState(0);
  const [speeds, setSpeeds] = useState<AudioRates>({ voice: 1, audio: 1 });
  const active = admittedAudioQueue(queue, account, grant, ready);
  useLayoutEffect(() => {
    if (queue && !active) setQueue(null);
  }, [queue, active]);

  const value = account === null || !ready ? null : {
    account,
    play(items: Media[], id: number) {
      const selected = audioQueue(account, grant, items, id);
      if (selected) {
        setQueue(selected);
        setLaunch(value => value + 1);
      }
    },
  };
  const track = active?.tracks[active.index];
  return <commands.Provider value={value}>
    {children}
    {active && track && <Player track={track} account={active.account} grant={active.grant} launch={launch} speed={speeds[track.kind]}
      previous={active.index > 0} next={active.index < active.tracks.length - 1}
      changeSpeed={speed => setSpeeds(current => chooseAudioRate(current, track.kind, speed))}
      move={by => setQueue(current => current && advanceAudio(current, by))} close={() => setQueue(null)} />}
  </commands.Provider>;
}

function timeLabel(seconds: number) {
  const whole = Math.floor(seconds);
  return `${Math.floor(whole / 60)}:${String(whole % 60).padStart(2, "0")}`;
}

type SourceStatus = "loading" | "ready" | "needs-play" | "unavailable";

function Player({ track, account, grant, launch, speed, previous, next, move, changeSpeed, close }: {
  track: Track; account: Account; grant: BrowserGrant; launch: number; speed: number; previous: boolean; next: boolean;
  move: (by: -1 | 1) => void; changeSpeed: (speed: number) => void; close: () => void;
}) {
  const element = useRef<HTMLAudioElement>(null);
  const lifetime = useRef<AbortController | null>(null);
  const rate = useRef(speed);
  const [position, setPosition] = useState({ time: 0, duration: 0 });
  const [playing, setPlaying] = useState(false);
  const [status, setStatus] = useState<SourceStatus>("loading");

  function play(audio: HTMLAudioElement, signal: AbortSignal) {
    setStatus("ready");
    void audio.play().catch((error: unknown) => {
      if (!signal.aborted && !(error instanceof DOMException && error.name === "AbortError")) setStatus("needs-play");
    });
  }

  useLayoutEffect(() => {
    rate.current = speed;
    if (element.current) element.current.playbackRate = speed;
  }, [speed]);

  useLayoutEffect(() => {
    const audio = element.current;
    if (!audio) return;
    const controller = new AbortController();
    const { signal } = controller;
    lifetime.current = controller;
    setPosition({ time: 0, duration: 0 });
    setPlaying(false);
    setStatus("loading");
    void loadAudioSource(audio, { account, track, grant, signal, rate: () => rate.current }).then(() => {
      if (!signal.aborted) play(audio, signal);
    }).catch(() => {
      if (!signal.aborted) setStatus("unavailable");
    });
    return () => {
      controller.abort();
      stopAudio(audio);
    };
  }, [account, grant, launch, track]);

  function update(audio: HTMLAudioElement) {
    if (Number.isFinite(audio.duration)) setPosition({ time: audio.currentTime, duration: audio.duration });
  }

  const kind = track.kind === "voice" ? "Voice speed" : "Audio speed";
  const speedSelect = <select aria-label={kind} value={speed} onChange={event => changeSpeed(Number(event.currentTarget.value))}>
    {rates.map(rate => <option key={rate} value={rate}>{rate}×</option>)}
  </select>;
  const canPlay = status === "ready" || status === "needs-play";
  const message = status === "needs-play" ? "Press Play to start the recording."
    : status === "unavailable" ? "This recording can no longer be played." : "";

  return <section className="archive-audio" aria-label="Archived audio player">
    <div className="archive-audio-title">
      <strong title={track.title}>{track.title}</strong>
      <button type="button" className="quiet" onClick={close}>Close player</button>
    </div>
    <audio ref={element} preload="metadata" onPlay={() => setPlaying(true)} onPause={() => setPlaying(false)}
      onTimeUpdate={event => update(event.currentTarget)} onDurationChange={event => update(event.currentTarget)}
      onEnded={() => { setPlaying(false); if (next) move(1); }}
      onError={event => {
        const audio = event.currentTarget;
        if (!audio.error || !audio.getAttribute("src")) return;
        lifetime.current?.abort();
        stopAudio(audio);
        setPlaying(false);
        setPosition({ time: 0, duration: 0 });
        setStatus("unavailable");
      }} />
    <div className="archive-audio-seek">
      <span>{timeLabel(position.time)}</span>
      <input type="range" aria-label="Recording position" min={0} max={position.duration} step={.01} value={position.time}
        disabled={position.duration === 0} onChange={event => {
          const audio = element.current;
          if (!audio) return;
          seekAudio(audio, Number(event.currentTarget.value));
          update(audio);
        }} />
      <span>{timeLabel(position.duration)}</span>
    </div>
    <div className="archive-audio-controls">
      <button type="button" className="quiet" aria-disabled={!previous} onClick={() => move(-1)}>Previous</button>
      <button type="button" className="quiet" aria-disabled={!canPlay} onClick={() => {
        const audio = element.current;
        const signal = lifetime.current?.signal;
        if (!canPlay || !audio || !signal || signal.aborted) return;
        if (audio.paused) play(audio, signal);
        else audio.pause();
      }}>{playing ? "Pause" : "Play"}</button>
      <button type="button" className="quiet" aria-disabled={!next} onClick={() => move(1)}>Next</button>
      <label className="archive-audio-speed">{kind} {speedSelect}</label>
      <details className="archive-audio-speed-compact"><summary>Speed</summary>{speedSelect}</details>
    </div>
    {message && <p role="status" className="note">{message}</p>}
  </section>;
}
