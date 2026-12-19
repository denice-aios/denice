/* What a Denice page reports to the host that draws under it. The host reads these console lines from its own main
 * page only; nothing else goes over this channel.
 *
 * DeniceHost.orb({x, y, size}): the orb slot, in page points; the host draws the GPU orb there.
 */
(function () {
  'use strict';

  const orbPrefix = 'denice:orb ';

  window.DeniceHost = {
    orb(rect) {
      console.debug(orbPrefix + [rect.x, rect.y, rect.size].map((v) => Math.round(v * 100) / 100).join(' '));
    },
  };
})();
