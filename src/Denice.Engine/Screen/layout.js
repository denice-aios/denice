/* Denice screen layout: the one pure layout function (SPEC.md section 3) and the tokens it reads.
 *
 * DeniceLayout.compute(mode, W, H, options) -> every region's rect for a window of W x H points (one CSS pixel = one
 * window point). LayoutShell (components.js) places the components with it; the startup page uses it alone to report
 * where the host draws the orb. The layout numbers come from layout-data.json, given to the page as
 * window.DeniceLayoutData before this file runs: their one source, which the desktop also reads to draw the orb from the
 * window's first frame. The control and speech sizes come from components.css, the one source of the other tokens.
 */
(function () {
  'use strict';

  /** A token from components.css, as a number (px or ratio). The CSS is the one source. */
  function token(name) {
    return parseFloat(getComputedStyle(document.documentElement).getPropertyValue(name));
  }

  /** The layout numbers (layout-data.json); a page without them cannot lay out. margin: the window edge (JARVIS #controls
   *  top/right 16); gap: between regions (JARVIS --caption-gap); golden: the golden-ratio minor share; compactRatio,
   *  compactMin, compactMax: the compacted bar; rail: Full mode's orb rail; orbHeight: the large orb's greatest share of the
   *  window height (JARVIS style.css #orb: 36vh); displayMin: the narrowest readable display. */
  const DATA = window.DeniceLayoutData;
  if (!DATA) {
    throw new Error('The layout numbers (layout-data.js) must load before layout.js.');
  }

  const MODES = [
    { id: 'none', name: 'None' }, { id: 'goldenRight', name: 'Golden Right' }, { id: 'goldenLeft', name: 'Golden Left' },
    { id: 'compactLeft', name: 'Compacted Left' }, { id: 'compactBoth', name: 'Compacted Both' }, { id: 'full', name: 'Full' },
  ];
  const floor4 = (v) => Math.floor(v / 4) * 4;
  const clamp = (lo, v, hi) => Math.max(lo, Math.min(hi, v));

  /** The numbers compute reads: the layout numbers (layout-data.json) and the control and speech tokens (components.css). */
  function layoutTokens() {
    const M = DATA.margin, G = DATA.gap, C = token('--dn-size-control');
    return { M, G, C, TOP: M + C + G, GOLD: DATA.golden, CR: DATA.compactRatio,
      CMIN: DATA.compactMin, ORBH: DATA.orbHeight, CMAX: DATA.compactMax, RAIL: DATA.rail,
      DMIN: DATA.displayMin, SMIN: token('--dn-speech-min'), SMAX: token('--dn-speech-max'),
      SH: token('--dn-transcript-lines') * token('--dn-line-transcript') + 16 + token('--dn-speech-gap') + token('--dn-size-small') };
  }

  /** The large orb in its area: as big as fits, but at most orbHeight of the window height (JARVIS sizes
   *  its orb at 36vh), centred in the area, on the 4 grid. The one rule for every under-orb layout. */
  function orbIn(area, H, t) {
    const s = floor4(Math.min(area.width, area.height, (t || layoutTokens()).ORBH * H));
    return { x: area.x + Math.floor((area.width - s) / 2), y: area.y + Math.floor((area.height - s) / 2), size: s };
  }

  /** compute: pure. Window size (DIP) + mode -> every region's rect. Formulas are SPEC.md section 3.
   *  options.speech false: the window has no speech region (the app until speech is real); the columns then run to the
   *  bottom margin, and speech is null.
   *  Returns { mode, width, height, orb {x,y,size}, orbArea, speech {x,y,width,height}|null, speechPlacement 'under-orb'|'main-bottom',
   *            controls {x,y,width,height}, display rect|null, leftBar rect|null, rightBar rect|null, mainColumn rect|null, t, checks }. */
  function compute(mode, W, H, options) {
    const t = layoutTokens(), { M, G, C, TOP } = t;
    const hasSpeech = !options || options.speech !== false;
    const SH = hasSpeech ? t.SH : 0;
    const uw = W - 2 * M, uh = H - 2 * M;
    const R = (x, y, width, height) => ({ x, y, width, height });
    const out = { mode, width: W, height: H, t, controls: R(W - M - C, M, C, C), speech: null, display: null, leftBar: null, rightBar: null, mainColumn: null };
    const speechY = H - M - SH;
    const above = hasSpeech ? speechY - G : H - M;   // the bottom of anything that sits above the speech region
    const speechIn = (x0, w, placement) => {
      out.speechPlacement = placement;
      if (!hasSpeech) return;
      const sw = Math.min(t.SMAX, w);
      out.speech = R(x0 + Math.floor((w - sw) / 2), speechY, sw, SH);
    };
    const underOrb = (col) => {            // speech centred in the orb's column, bottom-anchored; orb centred above it
      speechIn(col.x, col.width, 'under-orb');
      const area = R(col.x, M, col.width, above - M);
      out.orbArea = area;
      out.orb = orbIn(area, H, t);
    };
    const mainBottom = (x0, w) => {         // speech centred at the bottom of the main (display) column
      speechIn(x0, w, 'main-bottom');
      out.mainColumn = R(x0, TOP, w, H - M - TOP);
      out.display = R(x0, TOP, w, above - TOP);
    };
    if (mode === 'none') {
      underOrb(R(M, M, uw, uh));
    } else if (mode === 'goldenRight') {
      const dw = floor4(t.GOLD * (uw - G)), lw = uw - G - dw;
      out.leftBar = R(M, M, lw, uh);
      underOrb(out.leftBar);
      out.display = R(M + lw + G, TOP, dw, H - M - TOP);
      out.mainColumn = out.display;
    } else if (mode === 'goldenLeft') {
      const bw = floor4(t.GOLD * (uw - G)), dw = uw - G - bw;
      out.leftBar = R(M, M, bw, uh);
      underOrb(out.leftBar);
      out.display = R(M + bw + G, TOP, dw, H - M - TOP);
      out.mainColumn = out.display;
    } else if (mode === 'compactLeft' || mode === 'compactBoth') {
      const cw = clamp(t.CMIN, floor4(t.CR * W), t.CMAX);
      out.leftBar = R(M, M, cw, uh);
      out.orb = { x: M, y: M, size: cw }; out.orbArea = R(M, M, cw, cw);
      const x0 = M + cw + G, right = mode === 'compactBoth' ? W - M - cw - G : W - M;
      if (mode === 'compactBoth') out.rightBar = R(W - M - cw, TOP, cw, H - M - TOP);
      mainBottom(x0, right - x0);
    } else if (mode === 'full') {
      out.leftBar = R(M, M, t.RAIL, uh);
      out.orb = { x: M, y: M, size: t.RAIL }; out.orbArea = R(M, M, t.RAIL, t.RAIL);
      const x0 = M + t.RAIL + G;
      mainBottom(x0, W - M - x0);
    }
    out.checks = {
      speechReadable: !out.speech || out.speech.width >= t.SMIN,
      displayWide: !out.display || out.display.width >= t.DMIN,
    };
    return out;
  }

  window.DeniceLayout = { MODES, token, layoutTokens, orbIn, compute };
})();
