// <cai-overview cards='[{"label":"§2 Findings","href":"#findings",
//                        "figures":[{"value":"70%","text":"have known-vulnerable dependencies"},
//                                   {"value":"86%","text":"have no disclosure policy"}]}]'
//               legend-heading="How sure each figure is:"
//               legend='[{"key":"green","text":"Sure: …"},{"key":"yellow","text":"…"},{"key":"red","text":"…"}]'
//               legend-note="Hover a light for its counts.">
//
// The corpus sheet's overview (CAI decision 0029): one card per section, its headline and nothing
// else, linking down to the section; then the key to the precision lights the sections use. A card
// holds one figure or several of equal weight, side by side.
//
// ★ THE KEY IS THE ONLY PLACE THE LIGHTS' WORDS ARE PRINTED. Beside a row the light is a circle
// alone (light.js).
//
// DATA ONLY: no api-base, no fetch.
import { CaiIsland, TOKENS_CSS, BASE_CSS, escapeHtml } from "./tokens.js";
import { LIGHT_CSS, lightLegendHtml } from "./light.js";

const CSS = TOKENS_CSS + BASE_CSS + LIGHT_CSS + `
:host { container-type: inline-size; container-name: overview; }
.ov-cards { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
@container overview (max-width: 760px) { .ov-cards { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
@container overview (max-width: 480px) { .ov-cards { grid-template-columns: minmax(0, 1fr); } }
a.ov-card { display: block; padding: 14px 16px; text-decoration: none; color: inherit; background: var(--surface);
  border: 1px solid var(--border); border-radius: var(--r-md); transition: border-color 120ms ease; }
a.ov-card:hover, a.ov-card:focus-visible { border-color: var(--accent); text-decoration: none; }
.ov-label { font-size: 10.5px; letter-spacing: .12em; text-transform: uppercase; color: var(--muted); font-weight: 700; }
.ov-figs { display: grid; grid-auto-flow: column; grid-auto-columns: minmax(0, 1fr); gap: 14px; margin-top: 4px; }
.ov-value { display: block; font-family: var(--font-mono); font-variant-numeric: tabular-nums; font-size: 26px;
  font-weight: 700; line-height: 1.2; color: var(--heading); }
.ov-text { display: block; font-size: var(--fs-sm); color: var(--muted); line-height: 1.4; }
.ov-legend { margin: 26px 0 8px; display: flex; flex-wrap: wrap; align-items: center; gap: 8px 18px; }
.ov-legend-heading { font-size: var(--fs-xs); font-weight: 650; color: var(--ink); }
.ov-legend-note { font-size: var(--fs-xs); color: var(--muted); }
@media (prefers-reduced-motion: reduce) { a.ov-card { transition: none; } }
`;

customElements.define(
  "cai-overview",
  class extends CaiIsland {
    render(root) {
      const cards = (this.json("cards", []) || []).filter((c) => c && c.label && Array.isArray(c.figures));
      let html = `<style>${CSS}</style>`;
      if (cards.length > 0) {
        html += `<div class="ov-cards">`;
        for (const c of cards) {
          const figs = c.figures.filter((f) => f && f.value != null && String(f.value) !== "");
          html += `<a class="ov-card" href="${escapeHtml(c.href || "#")}">`;
          html += `<span class="ov-label">${escapeHtml(c.label)}</span><span class="ov-figs">`;
          for (const f of figs) {
            html += `<span><span class="ov-value">${escapeHtml(String(f.value))}</span>` +
              `<span class="ov-text">${escapeHtml(f.text || "")}</span></span>`;
          }
          html += `</span></a>`;
        }
        html += `</div>`;
      }
      const legend = lightLegendHtml(this.json("legend", []));
      if (legend) {
        const heading = this.getAttribute("legend-heading");
        const note = this.getAttribute("legend-note");
        html += `<div class="ov-legend">` +
          (heading ? `<span class="ov-legend-heading">${escapeHtml(heading)}</span>` : "") +
          legend +
          (note ? `<span class="ov-legend-note">${escapeHtml(note)}</span>` : "") +
          `</div>`;
      }
      root.innerHTML = html;
    }
  }
);
