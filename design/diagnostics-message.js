/* This page only (diagnostics-message.html): the Golden Diagnostics view the crash run plays in. The message card
 * itself is MessageCard in diagnostics.js.
 *   MessageView(props)   the cards in the order the script shows them, above the run (RunnerPanel). */
(function () {
  'use strict';
  const { h } = window.DeniceUI;

  /** MessageView: the cards in the order the run shows them, above the run (RunnerPanel, the bottom half). A card once
   *  shown stays (no hide action exists yet); when the cards outgrow their half, the newest is
   *  kept in view. props: footer (the RunnerPanel's element). add(card) shows one more card; done() when its entrance ends. */
  function MessageView(props) {
    const cards = h('div', { class: 'dn-dg-msg-cards' });
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics', 'data-density': 'golden' }, [cards, props.footer]);
    return {
      el,
      clear() { cards.replaceChildren(); },
      add(cardEl) {
        return new Promise((done) => {
          // done once the entrance ends (--dn-motion-display); the timer also covers a page that draws no frames
          let ended = false;
          const end = () => { if (ended) return; ended = true; delete cardEl.dataset.enter; done(); };
          cardEl.dataset.enter = 'true';
          cardEl.addEventListener('animationend', end, { once: true });
          setTimeout(end, parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--dn-motion-display')) + 100);
          cards.append(cardEl);
          cards.scrollTop = cards.scrollHeight;
        });
      },
    };
  }

  window.DeniceDiagnosticsMessage = { MessageView };
})();
