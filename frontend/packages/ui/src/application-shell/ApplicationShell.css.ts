import { style } from '@vanilla-extract/css';

// Neutral shared-shell document navigation, not product foundation guidance.
export const root = style({ isolation: 'isolate' });
export const layout = style({
  display: 'grid', gridTemplateColumns: 'minmax(12rem, 16rem) minmax(0, 1fr)', gap: '2rem', alignItems: 'start',
  '@media': { '(max-width: 60rem)': { gridTemplateColumns: 'minmax(0, 1fr)', gap: '1rem' } },
});
export const navigation = style({ position: 'sticky', top: '1rem', maxHeight: 'calc(100dvh - 2rem)', overflowY: 'auto', overflowWrap: 'anywhere',
  '@media': { '(max-width: 60rem)': { position: 'static', maxHeight: 'none' } },
});
export const menuTitle = style({ marginBlock: '0 0.5rem', fontWeight: 'bold' });
export const menu = style({ margin: 0, paddingInlineStart: '1.5rem', lineHeight: 1.6 });
export const content = style({ minWidth: 0, scrollMarginBlockStart: '1rem' });
export const link = style({ fontWeight: 'normal' });
export const activeLink = style({ fontWeight: 'bold' });
