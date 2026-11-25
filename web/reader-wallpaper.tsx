import { useEffect, useRef, useState } from "react";
import { type Wallpaper } from "./reader-api";

const jpg = "image/jpeg";
const inputTypes = "image/jpeg,image/png,image/webp";
export const plainWallpaper: Wallpaper = { kind: "plain", mime: null, image: null };

export function wallpaperBlob(wallpaper: Wallpaper) {
  return wallpaper.kind === "custom"
    ? new Blob([Uint8Array.from(atob(wallpaper.image), character => character.charCodeAt(0))], { type: wallpaper.mime })
    : null;
}

export function wallpaperSize(width: number, height: number) {
  const factor = Math.min(1, 1400 / Math.max(width, height));
  return { width: Math.max(1, Math.round(width * factor)), height: Math.max(1, Math.round(height * factor)) };
}

async function readWallpaper(file: File): Promise<Wallpaper> {
  if (!inputTypes.split(",").includes(file.type) || file.size > 12 * 1024 * 1024)
    throw new Error("Choose a JPEG, PNG, or WebP image under 12 MiB.");

  const bitmap = await createImageBitmap(file);
  const canvas = document.createElement("canvas");
  const size = wallpaperSize(bitmap.width, bitmap.height);
  canvas.width = size.width;
  canvas.height = size.height;
  try {
    const context = canvas.getContext("2d", { alpha: false });
    if (!context) throw new Error("Image preview is unavailable.");
    context.drawImage(bitmap, 0, 0, size.width, size.height);
  } finally { bitmap.close(); }

  const image = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, jpg, .78));
  if (!image || image.type !== jpg || image.size > 1024 * 1024) throw new Error("Choose a smaller wallpaper image.");
  const base64 = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      if (typeof reader.result === "string") resolve(reader.result.slice(reader.result.indexOf(",") + 1));
      else reject(new Error("Could not encode this image."));
    };
    reader.onerror = () => reject(new Error("Could not read this image."));
    reader.readAsDataURL(image);
  });
  return { kind: "custom", mime: jpg, image: base64 };
}

export function WallpaperSurface({ wallpaper }: { wallpaper: Wallpaper }) {
  const [asset, setAsset] = useState<{ wallpaper: Wallpaper; url: string } | null>(null);
  useEffect(() => {
    const blob = wallpaperBlob(wallpaper);
    if (!blob) return;
    const url = URL.createObjectURL(blob);
    setAsset({ wallpaper, url });
    return () => URL.revokeObjectURL(url);
  }, [wallpaper]);

  return <div className="wallpaper-surface" data-wallpaper={wallpaper.kind} aria-hidden="true">
    {asset?.wallpaper === wallpaper && <img src={asset.url} alt="" />}
  </div>;
}

export function WallpaperSettings({ saved, saving, save }: {
  saved: Wallpaper; saving: boolean; save: (wallpaper: Wallpaper) => void;
}) {
  const [draft, setDraft] = useState(saved);
  const [reading, setReading] = useState(false);
  const [error, setError] = useState("");
  const timedChoice = useRef(0);

  function choose(kind: "plain" | "grid" | "dots") {
    timedChoice.current++;
    setReading(false);
    setError("");
    setDraft({ kind, mime: null, image: null });
  }

  async function chooseFile(file: File | undefined) {
    if (!file) return;
    const choice = ++timedChoice.current;
    setReading(true);
    setError("");
    try {
      const wallpaper = await readWallpaper(file);
      if (timedChoice.current === choice) setDraft(wallpaper);
    } catch (failure: unknown) {
      if (timedChoice.current === choice) setError(failure instanceof Error ? failure.message : "Could not preview this image.");
    } finally {
      if (timedChoice.current === choice) setReading(false);
    }
  }

  return <section className="wallpaper-settings" aria-label="Conversation wallpaper">
    <div className="wallpaper-sample" aria-label="Wallpaper preview">
      <WallpaperSurface wallpaper={draft} />
      <p>Photo from the print studio</p>
      <p>Thanks for sending it.</p>
    </div>
    <div className="wallpaper-actions" aria-label="Built-in wallpapers">
      <button type="button" className="quiet" aria-pressed={draft.kind === "plain"} onClick={() => choose("plain")}>Plain</button>
      <button type="button" className="quiet" aria-pressed={draft.kind === "grid"} onClick={() => choose("grid")}>Grid</button>
      <button type="button" className="quiet" aria-pressed={draft.kind === "dots"} onClick={() => choose("dots")}>Dots</button>
    </div>
    <label>Choose a local image <input type="file" accept={inputTypes} onChange={event => {
      void chooseFile(event.currentTarget.files?.[0]);
      event.currentTarget.value = "";
    }} /></label>
    {reading && <p role="status" className="note">Preparing image preview…</p>}
    {error && <p role="alert" className="error">{error}</p>}
    <div className="wallpaper-actions">
      <button type="button" className="primary" disabled={reading || saving} onClick={() => save(draft)}>Apply wallpaper</button>
      <button type="button" className="quiet" disabled={saving} onClick={() => {
        choose("plain");
        save(plainWallpaper);
      }}>Reset wallpaper</button>
    </div>
  </section>;
}
