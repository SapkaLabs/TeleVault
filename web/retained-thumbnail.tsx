import { useContext, useEffect, useId, useState } from "react";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadThumbnail } from "./reader-api";
import { ViewerThumbnailAccess } from "./viewer-access";

type Subject = { account: ChatScope["account"]; media: number; label: string };
type ImageState = { kind: "loading" } | { kind: "available"; url: string } | { kind: "unavailable" };

export function RetainedThumbnail(subject: Subject) {
  const access = useContext(ViewerThumbnailAccess);
  const [open, setOpen] = useState(false);
  const id = useId();
  if (!access) return null;
  return <div className="retained-thumbnail">
    <button type="button" className="quiet" aria-label={`${open ? "Hide" : "Show"} thumbnail for ${subject.label}`}
      aria-expanded={open} aria-controls={open ? id : undefined} onClick={() => setOpen(!open)}>
      {open ? "Hide thumbnail" : "Show thumbnail"}
    </button>
    {open && <div id={id}><ThumbnailImage key={`${subject.account}/${subject.media}/${access.grant}`} {...subject} {...access} /></div>}
  </div>;
}

function ThumbnailImage({ account, media, label, grant, lock }: Subject & { grant: BrowserGrant; lock: () => void }) {
  const [state, setState] = useState<ImageState>({ kind: "loading" });
  useEffect(() => {
    const controller = new AbortController();
    let url: string | undefined;
    setState({ kind: "loading" });
    void loadThumbnail(grant, account, media, controller.signal).then(image => {
      if (controller.signal.aborted) return;
      url = URL.createObjectURL(image);
      setState({ kind: "available", url });
    }).catch((error: unknown) => {
      if (controller.signal.aborted) return;
      if (error instanceof HttpError && error.status === 401) lock();
      else setState({ kind: "unavailable" });
    });
    return () => { controller.abort(); if (url) URL.revokeObjectURL(url); };
  }, [account, grant, lock, media]);

  if (state.kind === "available") return <img src={state.url} alt={`${label} thumbnail`}
    onError={() => setState({ kind: "unavailable" })} />;
  return <p className="note" role="status">{state.kind === "loading" ? "Loading thumbnail…" : "Thumbnail unavailable."}</p>;
}
