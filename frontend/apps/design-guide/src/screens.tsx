import { ReferencePage } from '@denice/ui';
import type { ScreenDefinition } from '@denice/ui';

export const screens: readonly ScreenDefinition[] = [
  { id: 'screen-organization', title: 'Screen organization', content: <ReferencePage title="Screen organization" sections={{}} /> },
  { id: 'regions-and-composed-patterns', title: 'Regions and composed patterns', content: <ReferencePage title="Regions and composed patterns" sections={{}} /> },
  { id: 'components', title: 'Components', content: <ReferencePage title="Components" sections={{}} /> },
  { id: 'foundations', title: 'Foundations', content: <ReferencePage title="Foundations" sections={{}} /> },
];
