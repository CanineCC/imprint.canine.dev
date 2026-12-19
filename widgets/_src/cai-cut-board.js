// <cai-cut-board kicker="§3 By language" tip="…" lede="…" columns="2"
//                board='{"labelHeading":"Language","medianHeading":"Median CAI","shareHeading":"Vulnerable",
//                        "axis":{"lo":30,"hi":70,"reference":54.1,"referenceText":"54.1, the median of all …"},
//                        "rows":[{"label":"Elixir","href":"/…/","light":{"key":"green","label":"Sure","tip":"…"},
//                                 "median":60.7,"medianText":"…","share":0.71,"shareText":"71%","shareTip":"…"},
//                                {"label":"Unknown","unplaced":true,…},
//                                {"label":"…","unmeasured":"nothing a scanner could resolve",…}]}'>
//
// One cut of the corpus as a compact board (CAI decision 0029): per row a precision light, a dot for
// the row's median CAI against the median of the whole corpus (the dashed line), and a small bar for
// the share of measurable codebases that carry a known-vulnerable component. The rows run down
// `columns` columns (1 to 3), each with its own header, and fold to one column when the island is
// narrow.
//
// ★★ A ROW WHOSE SHARE WAS NOT MEASURED DRAWS NO BAR AND SAYS SO — the rule of cai-share-bars, kept:
// an empty track reads as "none affected", which nobody looked at.
//
// ★ THE LIGHT IS A CIRCLE AND NOTHING ELSE beside the row (light.js). Its words and counts are its
// tip and its accessible name.
//
// ★ THE AXIS IS THE PAGE'S. The widget positions what it is handed and computes nothing.
//
// DATA ONLY: no api-base, no fetch. Every row arrives as a prop from the page.
import { CaiIsland, TOKENS_CSS, BASE_CSS, escapeHtml, renderInline } from "./tokens.js";
import { HINT_CSS } from "./hint.js";
import { RAIL_CSS, railHtml } from "./rail.js";
import { LIGHT_CSS, lightHtml } from "./light.js";

const CSS = TOKENS_CSS + BASE_CSS + HINT_CSS + RAIL_CSS + LIGHT_CSS + `
.cb-lede { margin: 0 0 14px; color: var(--muted); font-size: var(--fs-sm); line-height: 1.55; }
.cb-wrap { container-type: inline-size; container-name: board; }
.cb-cols { display: grid; grid-template-columns: repeat(var(--cols, 1), minmax(0, 1fr)); gap: 0 26px;
  align-items: start; align-content: start; }
.cb-cols.is-2 { --cols: 2; }
.cb-cols.is-3 { --cols: 3; }
/* Narrower than the columns can hold: one fewer, then one. The rows keep their order down the page. */
@container board (max-width: 900px) { .cb-cols.is-3 { --cols: 2; } }
@container board (max-width: 600px) { .cb-cols.is-2, .cb-cols.is-3 { --cols: 1; } }
.cb-grid { display: grid; grid-template-columns: minmax(0, 1.15fr) 18px minmax(0, 1.1fr) minmax(0, 1fr);
  /* ★ EVERY ROW ONE HEIGHT, the header's too, and nothing stretched: a column with fewer rows was stretched to the
     other's height and its rows drifted out of line with their neighbours (owner, 19 December 2026). */
  grid-auto-rows: 29px; align-content: start; align-items: stretch; column-gap: 9px; font-size: var(--fs-sm); }
.cb-grid > * { padding: 3px 0; border-bottom: 1px solid var(--border); min-width: 0; position: relative; height: 100%;
  display: flex; align-items: center; }
.cb-grid > .cb-h { font-size: 10px; letter-spacing: .08em; text-transform: uppercase; color: var(--muted);
  font-weight: 700; border-bottom: 1px solid var(--border-strong); white-space: nowrap; overflow: hidden; }
.cb-label { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; display: block !important; line-height: 22px; }
.cb-label.is-unplaced { font-style: italic; color: var(--muted); }
.cb-light { justify-content: center; }
.cb-light .info-hint { position: static; }
.cb-grid > *:hover, .cb-grid > *:focus-within { z-index: 3; }
.cb-strip { min-height: 22px; }
.cb-strip::before { content: ""; position: absolute; left: 0; right: 0; top: 50%; border-top: 1px solid var(--border-strong); }
.cb-ref { position: absolute; top: 3px; bottom: 3px; border-left: 1px dashed var(--muted); }
.cb-dot { position: absolute; top: 50%; width: 10px; height: 10px; margin: -5px 0 0 -5px; border-radius: 50%;
  background: var(--accent); border: 2px solid var(--bg); box-sizing: content-box; }
.cb-mini { display: flex; align-items: center; gap: 6px; width: 100%; font: 10.5px var(--font-mono); color: var(--muted); }
.cb-track { flex: 1; height: 6px; border-radius: 3px; background: var(--surface-2); overflow: hidden; }
.cb-fill { display: block; height: 100%; border-radius: 3px; background: var(--accent); }
.cb-un { color: var(--muted); font-size: var(--fs-2xs); line-height: 1.3; }
`;

function pos(v, lo, hi) {
  const x = ((Number(v) - lo) / (hi - lo)) * 100;
  return Math.max(0, Math.min(100, x));
}

function headerHtml(b) {
  return (
    `<div class="cb-h" role="columnheader">${escapeHtml(b.labelHeading || "")}</div>` +
    `<div class="cb-h" role="columnheader">&nbsp;<span class="sr-only">How sure</span></div>` +
    `<div class="cb-h" role="columnheader">${escapeHtml(b.medianHeading || "")}</div>` +
    `<div class="cb-h" role="columnheader">${escapeHtml(b.shareHeading || "")}</div>`
  );
}

function rowHtml(r, axis, lo, hi) {
  let h = "";
  const text = escapeHtml(r.label || "");
  const label = r.href ? `<a href="${escapeHtml(r.href)}">${text}</a>` : text;
  h += `<div class="cb-label${r.unplaced ? " is-unplaced" : ""}" role="cell" title="${text}">${label}</div>`;
  h += `<div class="cb-light" role="cell">${lightHtml(r.light)}</div>`;
  h += `<div class="cb-strip" role="cell" title="${escapeHtml(r.medianText || "")}">`;
  if (axis.reference != null) {
    h += `<span class="cb-ref" style="left:${pos(axis.reference, lo, hi)}%" title="${escapeHtml(axis.referenceText || "")}"></span>`;
  }
  if (r.median != null) h += `<span class="cb-dot" style="left:${pos(r.median, lo, hi)}%"></span>`;
  h += `<span class="sr-only">${escapeHtml(r.medianText || "")}</span></div>`;
  if (r.share == null || r.unmeasured) {
    h += `<div role="cell"><span class="cb-un">${escapeHtml(r.unmeasured || "")}</span></div>`;
  } else {
    const w = Math.max(0, Math.min(100, Number(r.share) * 100));
    h += `<div role="cell"><span class="cb-mini" title="${escapeHtml(r.shareTip || "")}">` +
      `<span class="cb-track"><span class="cb-fill" style="width:${w}%"></span></span>` +
      `${escapeHtml(r.shareText || "")}<span class="sr-only">, ${escapeHtml(r.shareTip || "")}</span></span></div>`;
  }
  return h;
}

customElements.define(
  "cai-cut-board",
  class extends CaiIsland {
    render(root) {
      const b = this.json("board", {}) || {};
      const rows = (Array.isArray(b.rows) ? b.rows : []).filter((r) => r && r.label);
      const cols = Math.max(1, Math.min(3, parseInt(this.getAttribute("columns") || "1", 10) || 1));
      const axis = b.axis || {};
      const lo = Number(axis.lo ?? 0);
      const hi = Number(axis.hi ?? 100) > lo ? Number(axis.hi ?? 100) : lo + 1;
      const kicker = (this.getAttribute("kicker") || "").trim();
      const lede = this.getAttribute("lede");

      // Down each column, then across — the order a ranked list is read in.
      const per = Math.ceil(rows.length / cols);
      let content = "";
      if (lede) content += `<p class="cb-lede">${renderInline(lede)}</p>`;
      if (rows.length > 0) {
        content += `<div class="cb-wrap"><div class="cb-cols is-${cols}">`;
        for (let c = 0; c < cols; c++) {
          const part = rows.slice(c * per, (c + 1) * per);
          if (part.length === 0) continue;
          content += `<div class="cb-grid" role="table" aria-label="${escapeHtml(kicker)}">${headerHtml(b)}` +
            part.map((r) => rowHtml(r, axis, lo, hi)).join("") + `</div>`;
        }
        content += `</div></div>`;
      }
      let out = `<style>${CSS}</style>`;
      out += kicker ? railHtml({ kicker, tip: this.getAttribute("tip"), content }) : content;
      root.innerHTML = out;
    }
  }
);
