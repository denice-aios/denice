import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { ApplicationShell } from './application-shell/ApplicationShell';
import type { ApplicationDefinition } from './application-shell/ApplicationShell';

export function mountApplication(definition: ApplicationDefinition): void {
  const element = document.getElementById('root');
  if (element === null) throw new Error('The application requires its root mount.');
  createRoot(element).render(<StrictMode><ApplicationShell title={definition.title} screens={definition.screens} /></StrictMode>);
}
