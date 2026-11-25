import { Fragment, useState, type ReactNode } from "react";
import { type TextEntity } from "./reader-api";
import { Follow, type Navigate } from "./dashboard";
import { isSearchTag } from "./search-tag";
import { copyEmojiAsText, CustomEmoji, type EmojiDisplay } from "./custom-emoji";

export type TagLink = { path: (token: string) => string; navigate: Navigate };

type Span = { entity: TextEntity; end: number; children: Span[] };

function validEntities(text: string, entities: readonly TextEntity[]) {
  const splitsSurrogate = (index: number) => {
    const next = text.charCodeAt(index);
    return next >= 0xdc00 && next <= 0xdfff;
  };
  return entities.slice(0, 256).filter(({ offset, length }) =>
    offset >= 0 && length > 0 && offset + length <= text.length &&
    !splitsSurrogate(offset) && !splitsSurrogate(offset + length));
}

export const textSpans = (text: string, entities: readonly TextEntity[]) => spanTree(validEntities(text, entities));

function spanTree(entities: TextEntity[]) {
  const roots: Span[] = [];
  const stack: Span[] = [];
  const ordered = entities.sort((left, right) => left.offset - right.offset || right.length - left.length);
  for (const entity of ordered) {
    while (stack.length && entity.offset >= (stack.at(-1)?.end ?? 0)) stack.pop();
    const parent = stack.at(-1);
    const end = entity.offset + entity.length;
    if ((parent && end > parent.end) || stack.length >= 32) continue;
    const node: Span = { entity, end, children: [] };
    (parent?.children ?? roots).push(node);
    stack.push(node);
  }
  return roots;
}

export function safeTextLink(entity: TextEntity, text: string): string | null {
  if (entity.kind !== "email" && entity.kind !== "url" && entity.kind !== "text_url") return null;
  let value = entity.kind === "text_url" ? entity.value ?? "" : text;
  if (entity.kind === "email" && /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(value)) value = "mailto:" + value;
  if (entity.kind === "url" && /^[a-z0-9.-]+\.[a-z]{2,}(?:[/?#]|$)/i.test(value)) value = "https://" + value;
  if (!value || value.length > 2048 || /[\u0000-\u0020\u007f]/.test(value)) return null;
  try {
    const url = new URL(value);
    if (!["http:", "https:", "tg:", "mailto:"].includes(url.protocol) || url.username || url.password) return null;
    return url.href;
  } catch { return null; }
}

function Spoiler({ children }: { children: ReactNode }) {
  const [show, setShow] = useState(false);
  return <span className="spoiler">
    <button type="button" aria-expanded={show} aria-label={show ? "Hide spoiler" : "Reveal spoiler"}
      onClick={() => setShow(previous => !previous)}>
      {show ? "Hide spoiler" : "Spoiler"}
    </button>
    {show && children}
  </span>;
}

function renderSpans(text: string, from: number, to: number, spans: Span[], insideLink: boolean, tagLink?: TagLink,
  emoji?: EmojiDisplay): ReactNode[] {
  const parts: ReactNode[] = [];
  let cursor = from;
  for (const span of spans) {
    const { entity, end } = span;
    if (entity.offset > cursor) parts.push(text.slice(cursor, entity.offset));
    const value = text.slice(entity.offset, end);
    const href = !insideLink ? safeTextLink(entity, value) : null;
    const tag = !insideLink && tagLink && (entity.kind === "hashtag" || entity.kind === "cashtag") && isSearchTag(value)
      ? tagLink : null;
    const children = renderSpans(text, entity.offset, end, span.children, insideLink || href !== null || tag !== null, tagLink, emoji);
    let content: ReactNode;
    switch (entity.kind) {
      case "bold": content = <strong>{children}</strong>; break;
      case "italic": content = <em>{children}</em>; break;
      case "underline": content = <u>{children}</u>; break;
      case "strike": content = <s>{children}</s>; break;
      case "code": content = <code>{children}</code>; break;
      case "pre": content = <pre><code>{value}</code></pre>; break;
      case "quote": content = <blockquote>{children}</blockquote>; break;
      case "email":
      case "url":
      case "text_url": content = href ? <a href={href} rel="noreferrer" target="_blank">{children}</a> : children; break;
      case "hashtag":
      case "cashtag": content = tag ? <Follow to={tag.path(value)} navigate={tag.navigate}>{children}</Follow> : children; break;
      case "custom_emoji": content = <CustomEmoji account={emoji?.account ?? 0} still={emoji?.still} fallback={value}
        asset={emoji?.ready && entity.value ? emoji.assets?.[entity.value] : undefined} />; break;
      default: content = <span className="archive-entity">{children}</span>;
    }
    parts.push(<Fragment key={`${entity.offset}:${end}:${entity.kind}`}>{content}</Fragment>);
    cursor = end;
  }
  if (cursor < to) parts.push(text.slice(cursor, to));
  return parts;
}

const clippableStyles = new Set<TextEntity["kind"]>(["bold", "italic", "underline", "strike", "code", "pre", "quote", "mention"]);

function spoilerRanges(entities: readonly TextEntity[]) {
  const ranges: { from: number; to: number }[] = [];
  for (const item of entities.filter(entity => entity.kind === "spoiler").sort((left, right) => left.offset - right.offset)) {
    const range = { from: item.offset, to: item.offset + item.length };
    const previous = ranges.at(-1);
    if (previous && range.from < previous.to) previous.to = Math.max(previous.to, range.to);
    else ranges.push(range);
  }
  return ranges;
}

export function plainTextPreview(text: string, entities: readonly TextEntity[] | null | undefined) {
  return entities?.some(entity => entity.kind === "spoiler") ? "Contains hidden text" : text;
}

function renderText(text: string, entities: TextEntity[], tagLink?: TagLink, emoji?: EmojiDisplay) {
  const hidden = spoilerRanges(entities);
  if (!hidden.length) return renderSpans(text, 0, text.length, spanTree(entities), false, tagLink, emoji);
  const styles = entities.filter(entity => entity.kind !== "spoiler");
  function section(start: number, end: number) {
    const spans: TextEntity[] = [];
    for (const entity of styles) {
      const from = Math.max(start, entity.offset);
      const to = Math.min(end, entity.offset + entity.length);
      if (from >= to) continue;
      if (from === entity.offset && to === entity.offset + entity.length) spans.push(entity);
      else if (clippableStyles.has(entity.kind)) spans.push({ ...entity, offset: from, length: to - from });
    }
    return renderSpans(text, start, end, spanTree(spans), false, tagLink, emoji);
  }

  const parts: ReactNode[] = [];
  let cursor = 0;
  for (const { from, to } of hidden) {
    if (cursor < from) parts.push(...section(cursor, from));
    parts.push(<Spoiler key={`${from}:${to}:${text.slice(from, to)}`}>{section(from, to)}</Spoiler>);
    cursor = to;
  }
  if (cursor < text.length) parts.push(...section(cursor, text.length));
  return parts;
}

export function RichText({ text, entities, tagLink, emoji }: {
  text: string; entities?: readonly TextEntity[] | null; tagLink?: TagLink; emoji?: EmojiDisplay;
}) {
  return <div className="message-body" onCopy={copyEmojiAsText}>{entities?.length
    ? renderText(text, validEntities(text, entities), tagLink, emoji)
    : text}</div>;
}
