import { ReferencePage } from '../src';
import type { ScreenDefinition } from '../src';

// Synthetic content used only by component and browser tests, never by either app.
export const referenceFixtures: readonly ScreenDefinition[] = [
  {
    id: 'short-fixture', title: 'Short fixture',
    content: <ReferencePage title="Short reference fixture" sections={{
      purpose: ['Synthetic short purpose.'], anatomy: [], behaviorAndStates: [' ', ''],
      accessibility: ['Synthetic accessibility content.'],
    }} />,
  },
  {
    id: 'long-fixture', title: 'Long fixture',
    content: <ReferencePage title="Long reference fixture" sections={{
      purpose: ['Synthetic long purpose.'],
      anatomy: Array.from({ length: 90 }, (_, index) => `Synthetic anatomy paragraph ${String(index + 1)}. ${'Long fixture content for scrolling and wrapping. '.repeat(8)}`),
      constraints: ['Unbroken wrapping fixture: ' + 'abcdefghij'.repeat(80)],
      relatedParts: ['Synthetic last section.'],
    }} />,
  },
];
