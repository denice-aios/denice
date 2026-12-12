import { style } from '@vanilla-extract/css';

// Neutral reference-document layout measurements, not product foundation tokens.
export const root = style({ minWidth: 0, overflowWrap: 'anywhere' });
export const title = style({ marginBlock: '1rem' });
export const layout = style({
  display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) minmax(12rem, 16rem)', gap: '2rem', alignItems: 'start',
  '@media': { '(max-width: 60rem)': { gridTemplateColumns: 'minmax(0, 1fr)', gap: '1rem' } },
});
export const navigation = style({
  gridColumn: '2', gridRow: '1', position: 'sticky', top: '1rem', maxHeight: 'calc(100dvh - 2rem)', overflowY: 'auto',
  '@media': { '(max-width: 60rem)': { position: 'static', maxHeight: 'none', gridColumn: 'auto', gridRow: 'auto' } },
});
export const menuTitle = style({ marginBlock: '0 0.5rem', fontWeight: 'bold' });
export const menu = style({ margin: 0, paddingInlineStart: '1.5rem', lineHeight: 1.6 });
export const content = style({ minWidth: 0, gridColumn: '1', gridRow: '1', '@media': { '(max-width: 60rem)': { gridColumn: 'auto', gridRow: 'auto' } } });
export const section = style({ marginBlockEnd: '2rem' });
export const heading = style({ marginBlock: '0 1rem', scrollMarginBlockStart: '1rem' });
