import { createContext, useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { mediaUrl } from "./media";
import { type BrowserGrant, type ChatScope } from "./protocol";
import { type Media } from "./reader-api";

type Account = ChatScope["account"];
type AudioKind = "voice" | "audio";
type Track = { id: number; kind: AudioKind; title: string };
type Queue = { account: Account; grant: BrowserGrant; tracks: Track[]; index: number };
type AudioCommands = { account: Account; play: (items: Media[], id: number) => void };
const commands = createContext<AudioCommands | null>(null);
export const useArchiveAudio = () => useContext(commands);

export function audioTrack(media: Media): Track | null {
  if (media.kind && media.kind !== "voice" && media.kind !== "audio" && media.kind !== "file" && media.kind !== "other") return null;
  if (media.state !== "available" || !media.preview ||
      (!media.preview.startsWith("audio/") && !(media.kind === "audio" && media.preview === "video/mp4"))) return null;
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
    {active && track && <Player key={`${launch}:${track.id}`} track={track} account={active.account} speed={speeds[track.kind]}
      previous={active.index > 0} next={active.index < active.tracks.length - 1}
      changeSpeed={speed => setSpeeds(current => chooseAudioRate(current, track.kind, speed))}
      move={by => setQueue(current => current && advanceAudio(current, by))} close={() => setQueue(null)} />}
  </commands.Provider>;
}

function timeLabel(seconds: number) {
  const whole = Math.floor(seconds);
  return `${Math.floor(whole / 60)}:${String(whole % 60).padStart(2, "0")}`;
}

function Player({ track, account, speed, previous, next, move, changeSpeed, close }: {
  track: Track; account: Account; speed: number; previous: boolean; next: boolean;
  move: (by: -1 | 1) => void; changeSpeed: (speed: number) => void; close: () => void;
}) {
  const element = useRef<HTMLAudioElement>(null);
  const [position, setPosition] = useState({ time: 0, duration: 0 });
  const [playing, setPlaying] = useState(false);
  const [message, setMessage] = useState("");
  const url = mediaUrl(account, track.id, true);

  function play(audio: HTMLAudioElement) {
    setMessage("");
    void audio.play().catch(() => {
      if (audio.isConnected && audio.getAttribute("src")) setMessage("Press Play to start the recording.");
    });
  }

  useLayoutEffect(() => {
    const audio = element.current;
    if (!audio) return;
    audio.src = url;
    play(audio);
    return () => stopAudio(audio);
  }, [url]);
  useEffect(() => {
    if (element.current) element.current.playbackRate = speed;
  }, [speed]);

  function update(audio: HTMLAudioElement) {
    if (Number.isFinite(audio.duration)) setPosition({ time: audio.currentTime, duration: audio.duration });
  }

  const kind = track.kind === "voice" ? "Voice speed" : "Audio speed";
  const speedSelect = <select aria-label={kind} value={speed} onChange={event => changeSpeed(Number(event.currentTarget.value))}>
    {rates.map(rate => <option key={rate} value={rate}>{rate}×</option>)}
  </select>;

  return <section className="archive-audio" aria-label="Archived audio player">
    <div className="archive-audio-title">
      <strong title={track.title}>{track.title}</strong>
      <button type="button" className="quiet" onClick={close}>Close player</button>
    </div>
    <audio ref={element} preload="metadata" onPlay={() => setPlaying(true)} onPause={() => setPlaying(false)}
      onTimeUpdate={event => update(event.currentTarget)} onDurationChange={event => update(event.currentTarget)}
      onEnded={() => { setPlaying(false); if (next) move(1); }}
      onError={event => { if (event.currentTarget.getAttribute("src")) setMessage("This recording can no longer be played."); }} />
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
      <button type="button" className="quiet" onClick={() => {
        const audio = element.current;
        if (!audio) return;
        if (audio.paused) play(audio);
        else audio.pause();
      }}>{playing ? "Pause" : "Play"}</button>
      <button type="button" className="quiet" aria-disabled={!next} onClick={() => move(1)}>Next</button>
      <label className="archive-audio-speed">{kind} {speedSelect}</label>
      <details className="archive-audio-speed-compact"><summary>Speed</summary>{speedSelect}</details>
    </div>
    {message && <p role="status" className="note">{message}</p>}
  </section>;
}
