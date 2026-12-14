import { createContext } from 'react';

export const SessionPortalContext = createContext<{
  container: HTMLElement;
  blocked: boolean;
} | null>(null);
