import { createContext, useContext } from "react";
import type { ViewerSession } from "./protocol";

export const ViewerAccess = createContext<ViewerSession["kind"]>("administrator");

export function useViewerAdministrator() {
  return useContext(ViewerAccess) === "administrator";
}
