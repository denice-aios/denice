import { useId, useState } from 'react';
import type { ReactNode } from 'react';
import * as styles from './ApplicationShell.css';

export interface ScreenDefinition {
  readonly id: string;
  readonly title: string;
  readonly content: ReactNode;
}

export interface ApplicationDefinition {
  readonly title: string;
  readonly screens: readonly ScreenDefinition[];
}

/** The only application frame. Screens supply content, never their own navigation. */
export function ApplicationShell({ title, screens }: ApplicationDefinition) {
  const contentId = useId();
  const [selectedId, setSelectedId] = useState(screens[0]?.id);
  const selected = screens.find(screen => screen.id === selectedId) ?? screens[0];
  const ids = new Set(screens.map(screen => screen.id));
  if (ids.size !== screens.length) throw new Error('Screen IDs must be unique.');

  return (
    <div className={styles.root}>
      <header><h1>{title}</h1></header>
      <div className={styles.layout}>
      <nav aria-label="Application navigation" className={styles.navigation}>
        <p className={styles.menuTitle}>Pages</p>
        <ul className={styles.menu}>
          {screens.map(screen => (
            <li key={screen.id}>
              <a href={`#${encodeURIComponent(contentId)}`} className={selected?.id === screen.id ? styles.activeLink : styles.link} aria-current={selected?.id === screen.id ? 'page' : undefined}
                onClick={() => { setSelectedId(screen.id); }}>
                {screen.title}
              </a>
            </li>
          ))}
        </ul>
      </nav>
      <main id={contentId} tabIndex={-1} className={styles.content}>{selected?.content}</main>
      </div>
    </div>
  );
}
