/* What a Denice page reports to the host that draws under it. The host reads these console lines from its own main
 * page only; nothing else goes over this channel.
 *
 * DeniceHost.orb({x, y, size}): the orb slot, in page points; the host draws the GPU orb there.
 * DeniceHost.motion(): the reader's motion preference (prefers-reduced-motion), now and whenever it changes; the host's
 *   boot show follows it.
 */
(function () {
  'use strict';

  const orbPrefix = 'denice:orb ';
  const motionPrefix = 'denice:motion ';
  const reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
  let following = false;

  function reportMotion() {
    console.debug(motionPrefix + (reduced.matches ? 'reduce' : 'full'));
  }

  window.DeniceHost = {
    orb(rect) {
      console.debug(orbPrefix + [rect.x, rect.y, rect.size].map((v) => Math.round(v * 100) / 100).join(' '));
    },
    motion() {
      reportMotion();
      if (!following) {
        following = true;
        reduced.addEventListener('change', reportMotion);
      }
    },
  };
})();
