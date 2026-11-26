import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { useDisplayTime } from "./display-time";
import { mediaUrl } from "./media";
import { type Anchor, type GalleryItem, type Media } from "./reader-api";
import { type ChatScope } from "./protocol";
import { RichText, type TagLink } from "./rich-text";
import { activateModal, cancelModal, handleModalKeys, viewerKey } from "./viewer-keys";

export type LightboxSelection = { items: GalleryItem[]; index: number; trigger: HTMLButtonElement };

export function canOpenLightbox(media: Media) {
  return media.state === "available" && (media.kind === "photo" || media.kind === "video" || media.kind === "animation") &&
    (media.preview?.startsWith("image/") === true || media.preview?.startsWith("video/") === true);
}

export function lightboxQueue(items: GalleryItem[], selected: number) {
  const eligible = items.filter(item => canOpenLightbox(item.media));
  const index = eligible.findIndex(item => item.media.id === selected);
  return index < 0 ? null : { items: eligible, index };
}

export function lightboxKey(key: string, index: number, length: number) {
  switch (key) {
    case "ArrowLeft": return Math.max(0, index - 1);
    case "ArrowRight": return Math.min(length - 1, index + 1);
    default: return null;
  }
}

function LightboxGif({ source, title, failed }: { source: string; title: string; failed: () => void }) {
  const [preference] = useState(() => typeof matchMedia === "function" ? matchMedia("(prefers-reduced-motion: reduce)") : null);
  const [reduced, setReduced] = useState(() => preference?.matches ?? true);
  const [requested, setRequested] = useState(false);
  useEffect(() => {
    if (!preference) return;
    function update(event: MediaQueryListEvent) {
      setReduced(event.matches);
      setRequested(false);
    }
    preference.addEventListener("change", update);
    return () => preference.removeEventListener("change", update);
  }, [preference]);
  return reduced && !requested
    ? <button type="button" className="quiet" onClick={() => setRequested(true)}>Play GIF</button>
    : <img src={source} alt={title} onError={failed} />;
}

export function MediaLightbox({ account, selection, close, show, tagLink }: {
  account: ChatScope["account"]; selection: LightboxSelection; close: () => void; show: (anchor: Anchor, topic?: number) => void;
  tagLink?: TagLink;
}) {
  const { dateTime } = useDisplayTime();
  const frame = useRef<HTMLDialogElement>(null);
  const closer = useRef<HTMLButtonElement>(null);
  const [index, setIndex] = useState(selection.index);
  const [failed, setFailed] = useState<number>();
  const item = selection.items[index];
  const total = selection.items.length;

  useLayoutEffect(() => {
    const dialog = frame.current;
    const button = closer.current;
    if (dialog && button) return activateModal(dialog, button, selection.trigger);
  }, [selection.trigger]);

  if (!item) return null;
  const { media } = item;
  const title = media.name ?? "Archived media";
  const source = mediaUrl(account, media.id, true);

  function keys(event: KeyboardEvent<HTMLDialogElement>) {
    handleModalKeys(event);
    if (!viewerKey(event) || event.target instanceof HTMLMediaElement) return;
    const next = lightboxKey(event.key, index, total);
    if (next === null) return;
    event.preventDefault();
    setIndex(next);
  }

  return <dialog ref={frame} className="media-lightbox" aria-labelledby="media-lightbox-title" onKeyDown={keys}
    data-route-focus-source={selection.trigger.dataset.routeFocus}
    onCancel={event => cancelModal(event, close)}>
    <header>
      <h2 id="media-lightbox-title">{title}</h2>
      <button className="quiet" type="button" ref={closer} onClick={close}>Close preview</button>
    </header>
    <div className="media-lightbox-frame" key={media.id}>
      {failed === media.id ? <p role="status">Could not open the retained preview.</p>
        : media.preview === "image/gif" ? <LightboxGif source={source} title={title} failed={() => setFailed(media.id)} />
        : media.preview?.startsWith("image/")
          ? <img src={source} alt={title} onError={() => setFailed(media.id)} />
          : <video src={source} controls preload="metadata" playsInline aria-label={title} onError={() => setFailed(media.id)} />}
    </div>
    <div className="media-lightbox-actions">
      <button type="button" className="quiet" aria-disabled={index === 0}
        onClick={() => setIndex(value => Math.max(0, value - 1))}>Previous</button>
      <span role="status">{index + 1} of {total}</span>
      <button type="button" className="quiet" aria-disabled={index + 1 === total}
        onClick={() => setIndex(value => Math.min(total - 1, value + 1))}>Next</button>
      <button type="button" className="quiet" onClick={() => { close(); show(item.anchor, item.topic ?? undefined); }}>Show in chat</button>
    </div>
    <p className="note">{item.sender ?? "Unknown sender"} · {dateTime(item.sent_at)}</p>
    {item.deleted_at !== null && <p className="note">Observed deleted {dateTime(item.deleted_at)}</p>}
    {item.caption && <RichText key={`caption-${media.id}`} text={item.caption} entities={item.entities} tagLink={tagLink} />}
  </dialog>;
}
