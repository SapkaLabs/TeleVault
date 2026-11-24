export type TagScope = "chat" | "mine" | "all";
export type TagSearch = { token: string; scope: TagScope };

export function isSearchTag(text: string) {
  return text.length <= 256 && new TextEncoder().encode(text).length <= 256 &&
    /^[#$][\p{L}\p{M}\p{N}_]+$/u.test(text) && /[\p{L}\p{N}]/u.test(text);
}
