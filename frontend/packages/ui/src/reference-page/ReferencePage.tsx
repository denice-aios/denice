import { useId } from 'react';
import * as styles from './ReferencePage.css';

const sections = [
  { key: 'purpose', title: 'Purpose' },
  { key: 'anatomy', title: 'Anatomy' },
  { key: 'behaviorAndStates', title: 'Behavior and states' },
  { key: 'constraints', title: 'Constraints' },
  { key: 'accessibility', title: 'Accessibility' },
  { key: 'implementationContract', title: 'Implementation contract' },
  { key: 'relatedParts', title: 'Related parts' },
] as const;

export type ReferenceSections = Readonly<Partial<Record<(typeof sections)[number]['key'], readonly string[]>>>;

export interface ReferencePageProps {
  readonly title: string;
  readonly sections: ReferenceSections;
}

/** Owns the reference outline and navigation. Consumers supply plain content only. */
export function ReferencePage({ title, sections: content }: ReferencePageProps) {
  const instance = useId();
  // Instance IDs distinguish simultaneous copies; the title distinguishes selected pages.
  const prefix = `${instance}-${encodeURIComponent(title)}`;
  const outline = sections.map(section => ({ ...section, id: `${prefix}-${section.key}` }));
  return (
    <article className={styles.root} aria-labelledby={`${prefix}-title`}>
      <h2 id={`${prefix}-title`} className={styles.title}>{title}</h2>
      <div className={styles.layout}>
        <nav aria-label="On this page" className={styles.navigation}>
          <p className={styles.menuTitle}>On this page</p>
          <ul className={styles.menu}>
            {outline.map(section => <li key={section.key}><a href={`#${encodeURIComponent(section.id)}`}>{section.title}</a></li>)}
          </ul>
        </nav>
        <div className={styles.content}>
          {outline.map(section => {
            const paragraphs = content[section.key]?.filter(paragraph => paragraph.trim().length > 0) ?? [];
            return (
              <section key={section.key} className={styles.section} aria-labelledby={section.id}>
                <h3 id={section.id} tabIndex={-1} className={styles.heading}>{section.title}</h3>
                {paragraphs.length === 0 ? <p>Not defined.</p> : paragraphs.map((paragraph, index) => <p key={`${String(index)}-${paragraph}`}>{paragraph}</p>)}
              </section>
            );
          })}
        </div>
      </div>
    </article>
  );
}
