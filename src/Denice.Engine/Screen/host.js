/* What a Denice page reports to the host that draws under it. The host reads these console lines from its own main
 * page only; nothing else goes over this channel.
 *
 * DeniceHost.orb({x, y, size}, {x, y, width, height}): the orb slot and the layout's orb area it sits in
 * (DeniceLayout.compute's orb and orbArea), in page points; the host draws the GPU orb in the slot, and a camera's zoom
 * grows it inside the area.
 */
(function () {
  'use strict';

  const orbPrefix = 'denice:orb ';

  window.DeniceHost = {
    orb(rect, area) {
      console.debug(orbPrefix + [rect.x, rect.y, rect.size, area.x, area.y, area.width, area.height].map((v) => Math.round(v * 100) / 100).join(' '));
    },
  };
})();
