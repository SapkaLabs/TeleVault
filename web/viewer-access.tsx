import { createContext, useContext } from "react";
import type { BrowserGrant, ViewerSession } from "./protocol";

export const ViewerAccess = createContext<ViewerSession["kind"]>("administrator");
export const ViewerThumbnailAccess = createContext<{ grant: BrowserGrant; lock: () => void } | null>(null);

export function useViewerAdministrator() {
  return useContext(ViewerAccess) === "administrator";
}
