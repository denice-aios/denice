/* The Denice screen: the decided layout (SPEC.md), with only what is real today. It starts in None, the orb alone. The
 * Diagnostics button opens the empty Diagnostics display in Golden Right, entering from the right, and pressing it again
 * returns to None. There is no speech region and no way to switch layouts yet. The host draws the GPU orb where the
 * Orb slot reports, and its boot show follows the motion preference the page reports.
 */
(function () {
  'use strict';

  const opensIn = 'goldenRight';
  const shell = window.DeniceUI.LayoutShell.mount(document.body, {
    mode: 'none',
    width: innerWidth,
    height: innerHeight,
    speech: false,
    hostDrawn: true,
    display: { content: 'empty' },
    onDiagnostics: (open) => shell.set({ mode: open ? opensIn : 'none' }),
  });
  shell.parts.orb.set({ onRect: window.DeniceHost.orb });
  window.DeniceHost.motion();
  // The display's slide runs once now, unseen, so the browser has prepared it and the first press slides.
  shell.warmDisplay(opensIn);
  addEventListener('resize', () => shell.set({ width: innerWidth, height: innerHeight }));
})();
