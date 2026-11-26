const minimumVisible = 0.2;

export function observeMediaVisibility(frame: Element, changed: (visible: boolean) => void, Observer = globalThis.IntersectionObserver) {
  const page = frame.ownerDocument;
  let visible = false;
  let connected = true;
  const publish = () => { if (connected) changed(visible && !page.hidden); };
  const observer = Observer && new Observer(([entry]) => {
    visible = entry?.isIntersecting === true && entry.intersectionRatio >= minimumVisible;
    publish();
  }, { threshold: minimumVisible });
  observer?.observe(frame);
  page.addEventListener("visibilitychange", publish);
  return () => {
    connected = false;
    observer?.disconnect();
    page.removeEventListener("visibilitychange", publish);
  };
}

type Clip = Pick<HTMLMediaElement, "paused" | "play" | "pause">;
export type MediaPlaybackFailure = "blocked" | "unavailable";

export function mediaPlayback(report: (failure: MediaPlaybackFailure | null) => void) {
  let generation = 0;
  let pending: Clip | null = null;
  return {
    async play(clip: Clip) {
      if (pending === clip || !clip.paused) return;
      const requested = ++generation;
      pending = clip;
      let outcome: MediaPlaybackFailure | null | undefined = null;
      try { await clip.play(); }
      catch (failure) {
        const name = failure instanceof DOMException ? failure.name : undefined;
        outcome = name === "AbortError" ? undefined : name === "NotAllowedError" ? "blocked" : "unavailable";
      }
      if (requested !== generation) return;
      pending = null;
      if (outcome !== undefined) report(outcome);
    },
    stop(clip?: Clip | null) {
      generation++;
      pending = null;
      clip?.pause();
    },
  };
}
