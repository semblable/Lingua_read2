import { createContext } from 'react';

export const SessionPortalContext = createContext<{
  container: HTMLElement;
  backgroundId: string;
  blocked: boolean;
} | null>(null);
