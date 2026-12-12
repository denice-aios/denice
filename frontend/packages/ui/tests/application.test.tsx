import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { ApplicationShell } from '../src/application-shell/ApplicationShell';
import { DocumentPage } from '../src';

afterEach(cleanup);
const screens = [
  { id: 'first', title: 'First', content: <DocumentPage title="First document" paragraphs={['First content']} /> },
  { id: 'second', title: 'Second', content: <DocumentPage title="Second document" paragraphs={['Second content']} /> },
];
describe('shared application implementation', () => {
  it('renders only the selected screen and changes it through keyboard navigation', async () => {
    const user = userEvent.setup();
    render(<ApplicationShell title="Setup test" screens={screens} />);
    expect(screen.getByRole('heading', { name: 'First document' })).toBeDefined();
    expect(screen.queryByText('Second content')).toBeNull();
    await user.tab();
    await user.tab();
    await user.keyboard('{Enter}');
    expect(screen.getByRole('link', { name: 'Second' }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByText('Second content')).toBeDefined();
    expect(screen.queryByText('First content')).toBeNull();
  });
  it('handles an empty production registry and screen removal', () => {
    const view = render(<ApplicationShell title="Denice" screens={screens} />);
    view.rerender(<ApplicationShell title="Denice" screens={[]} />);
    expect(screen.getByRole('main').textContent).toBe('');
    expect(screen.queryByRole('link')).toBeNull();
  });
  it('rejects duplicate screen identifiers', () => {
    expect(() => render(<ApplicationShell title="Denice" screens={[...screens, ...screens]} />)).toThrow('Screen IDs must be unique.');
  });
  it('has accessible landmarks, headings and navigation controls', async () => {
    const { container } = render(<ApplicationShell title="Setup test" screens={screens} />);
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } });
    expect(result.violations).toEqual([]);
  });
});
