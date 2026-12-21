import { createContext, type RefObject } from 'react';

export const SessionPortalContext = createContext<{
  container: HTMLElement;
  backgroundRef: RefObject<HTMLElement | null>;
  blocked: boolean;
} | null>(null);
