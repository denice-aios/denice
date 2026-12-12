import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { ReferencePage } from '../src';
import { ApplicationShell } from '../src/application-shell/ApplicationShell';
import { screens as guideScreens } from '../../../apps/design-guide/src/screens';
import { referenceFixtures } from './reference-fixtures';

afterEach(cleanup);
const expected = ['Purpose', 'Anatomy', 'Behavior and states', 'Constraints', 'Accessibility', 'Implementation contract', 'Related parts'];
function anchors() {
  const menu = screen.getByRole('navigation', { name: 'On this page' });
  const links = within(menu).getAllByRole('link');
  expect(links.map(link => link.textContent)).toEqual(expected);
  const headings = screen.getAllByRole('heading', { level: 3 });
  expect(headings.map(heading => heading.textContent)).toEqual(expected);
  expect(new Set(headings.map(heading => heading.id)).size).toBe(expected.length);
  links.forEach((link, index) => {
    expect(decodeURIComponent(link.getAttribute('href')?.slice(1) ?? '')).toBe(headings[index]?.id);
    expect(headings[index]?.getAttribute('tabindex')).toBe('-1');
  });
  return headings.map(heading => heading.id);
}
describe('shared reference page', () => {
  it('selects every real outline page while keeping global and local navigation separate', async () => {
    const user = userEvent.setup();
    render(<ApplicationShell title="Guide" screens={guideScreens} />);
    const navigation = screen.getByRole('navigation', { name: 'Application navigation' });
    expect(within(navigation).getAllByRole('link').map(link => link.textContent)).toEqual(['Screen organization', 'Regions and composed patterns', 'Components', 'Foundations']);
    for (const page of guideScreens) {
      const link = within(navigation).getByRole('link', { name: page.title });
      await user.click(link);
      expect(link.getAttribute('aria-current')).toBe('page');
      expect(screen.getByRole('heading', { level: 2, name: page.title })).toBeDefined();
      expect(screen.getAllByText('Not defined.')).toHaveLength(7);
      anchors();
      const target = document.getElementById(decodeURIComponent(link.getAttribute('href')?.slice(1) ?? ''));
      expect(target).toBe(screen.getByRole('main'));
      expect(target?.getAttribute('tabindex')).toBe('-1');
    }
  });
  it('renders a fixed outline and missing content for absent, empty and whitespace inputs', () => {
    render(<ApplicationShell title="Reference tests" screens={referenceFixtures} />);
    anchors();
    expect(screen.getAllByText('Not defined.')).toHaveLength(5);
    expect(screen.getByText('Synthetic short purpose.')).toBeDefined();
  });
  it('switches two different pages through the shared shell and keeps page-specific stable anchors', async () => {
    const user = userEvent.setup();
    render(<ApplicationShell title="Reference tests" screens={referenceFixtures} />);
    const first = anchors();
    await user.tab();
    await user.tab();
    await user.keyboard('{Enter}');
    expect(screen.getByRole('heading', { name: 'Long reference fixture' })).toBeDefined();
    expect(screen.getByText(/Synthetic anatomy paragraph 90/u)).toBeDefined();
    expect(screen.getAllByText('Not defined.')).toHaveLength(3);
    const second = anchors();
    expect(second.every(id => !first.includes(id))).toBe(true);
    await user.tab();
    expect(document.activeElement).toBe(screen.getByRole('link', { name: 'Purpose' }));
    await user.click(screen.getByRole('link', { name: 'Short fixture' }));
    expect(anchors()).toEqual(first);
  });
  it('keeps simultaneous copies unique, even with equal titles', () => {
    const { container } = render(<><ReferencePage title="Repeated title / #" sections={{}} /><ReferencePage title="Repeated title / #" sections={{}} /></>);
    const ids = Array.from(container.querySelectorAll('[id]'), element => element.id);
    expect(new Set(ids).size).toBe(ids.length);
    for (const link of container.querySelectorAll('a')) expect(ids).toContain(decodeURIComponent(link.hash.slice(1)));
  });
  it('preserves supplied repeated paragraphs without suppressing blank section gaps', () => {
    render(<ReferencePage title="Text fixture" sections={{ purpose: ['Same', '', 'Same'] }} />);
    expect(screen.getAllByText('Same')).toHaveLength(2);
    expect(screen.getAllByText('Not defined.')).toHaveLength(6);
  });
  it('has accessible landmarks and headings for both fixtures', async () => {
    const user = userEvent.setup();
    const { container } = render(<ApplicationShell title="Reference tests" screens={referenceFixtures} />);
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([]);
    await user.click(screen.getByRole('link', { name: 'Long fixture' }));
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })).violations).toEqual([]);
  });
});
