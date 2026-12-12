export interface DocumentPageProps {
  readonly title: string;
  readonly paragraphs: readonly string[];
}

/** Bootstrap prose only. Product controls are introduced through approved owners. */
export function DocumentPage({ title, paragraphs }: DocumentPageProps) {
  return (
    <article>
      <h2>{title}</h2>
      {paragraphs.map(paragraph => <p key={paragraph}>{paragraph}</p>)}
    </article>
  );
}
