import { useEffect, useId, useRef, useState, type MouseEventHandler } from "react";
import { useDisplayTime } from "./display-time";
import { HttpError, type BrowserGrant, type ChatScope } from "./protocol";
import { loadPreviousEdit, type Message } from "./reader-api";
import { compareRevisionText } from "./revision-diff";
import { plainTextPreview } from "./rich-text";
import { viewerKey } from "./viewer-keys";

type Preview = { kind: "loading" | "error" } |
  { kind: "loaded"; previous: Awaited<ReturnType<typeof loadPreviousEdit>>["previous"] };

export function EditMarker({ grant, account, row, lock, history }: {
  grant: BrowserGrant; account: ChatScope["account"]; row: Message; lock: () => void;
  history: MouseEventHandler<HTMLButtonElement>;
}) {
  const { dateTime, zone } = useDisplayTime();
  const description = useId();
  const [visible, setVisible] = useState(false);
  const [preview, setPreview] = useState<Preview>({ kind: "loading" });
  const hold = useRef<number | undefined>(undefined);
  const suppressClick = useRef(false);
  useEffect(() => {
    if (!visible) return;
    const controller = new AbortController();
    setPreview({ kind: "loading" });
    void loadPreviousEdit(grant, account, row.anchor, row.observation, controller.signal).then(value => {
      if (!controller.signal.aborted) setPreview({ kind: "loaded", previous: value.previous });
    }).catch((failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof HttpError && failure.status === 401) lock();
      else setPreview({ kind: "error" });
    });
    return () => controller.abort();
  }, [visible, grant, account, row.anchor.chat, row.anchor.message, row.observation, lock]);
  useEffect(() => () => window.clearTimeout(hold.current), []);

  const previous = preview.kind === "loaded" ? preview.previous : null;
  const diff = visible && previous?.text
    ? compareRevisionText(previous.text, plainTextPreview(row.text ?? "", row.entities))
    : null;
  return <span className="edit-marker" onPointerLeave={() => setVisible(false)}>
    <button className="quiet" type="button" title={zone} aria-describedby={visible ? description : undefined}
      aria-label={`Edited ${dateTime(row.edited_at)}. ${row.revisions} captured observations. Open history.`}
      onFocus={() => setVisible(true)} onBlur={() => setVisible(false)}
      onPointerEnter={event => { if (event.pointerType === "mouse") setVisible(true); }}
      onPointerDown={event => {
        suppressClick.current = false;
        if (event.pointerType === "mouse") return;
        hold.current = window.setTimeout(() => { suppressClick.current = true; setVisible(true); }, 450);
      }}
      onPointerUp={() => window.clearTimeout(hold.current)}
      onPointerCancel={() => window.clearTimeout(hold.current)}
      onKeyDown={event => {
        if (event.key !== "Escape" || !visible || !viewerKey(event)) return;
        event.preventDefault();
        event.stopPropagation();
        setVisible(false);
      }}
      onClick={event => {
        if (!suppressClick.current || event.detail === 0) history(event);
        suppressClick.current = false;
      }}>Edited</button>
    {visible && <span className="edit-preview" role="tooltip" id={description}>
      <strong>Edited {dateTime(row.edited_at)}</strong>
      {preview.kind === "loading" && <span>Loading earlier text…</span>}
      {preview.kind === "error" && <span>Earlier text could not be loaded.</span>}
      {preview.kind === "loaded" && (previous ?
        <><span>Previous version observed {dateTime(previous.observed_at)}</span>
          <span className="edit-preview-text">{diff ? diff.earlier.map((part, index) =>
            diff.exact && part.changed && part.text.trim() ? <del key={index}>{part.text}</del> : part.text) : "No previous text"}</span></>
        : <span>No earlier version was captured.</span>)}
      <span>{diff?.exact === false ? "Open history to see the changed region." : "Open history for all captured observations."}</span>
    </span>}
  </span>;
}
