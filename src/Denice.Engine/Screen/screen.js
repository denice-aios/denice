/* The Denice screen: the decided layout (SPEC.md), with only what is real today. It starts in None, the orb alone. The
 * Diagnostics button opens the empty Diagnostics display in Golden Right, entering from the right, and pressing it again
 * returns to None. There is no speech region and no way to switch layouts yet. The host draws the GPU orb where the
 * Orb slot reports.
 */
(function () {
  'use strict';

  const shell = window.DeniceUI.LayoutShell.mount(document.body, {
    mode: 'none',
    width: innerWidth,
    height: innerHeight,
    speech: false,
    hostDrawn: true,
    display: { content: 'empty' },
    onDiagnostics: (open) => shell.set({ mode: open ? 'goldenRight' : 'none' }),
  });
  shell.parts.orb.set({ onRect: window.DeniceHost.orb });
  addEventListener('resize', () => shell.set({ width: innerWidth, height: innerHeight }));
})();
