// <cai-kind-panels kicker="§5 By kind of software" tip="…" lede="…" footnote="…"
//                  key='{"above":"Median above all in this reading","below":"Below","half":"Bar: the middle half",
//                        "faded":"Faded: too few to read"}'
//                  reference='{"median":54.2,"q1":45.4,"q3":61.2,"lo":30,"hi":70,"text":"All 1,028 in this reading: …"}'
//                  panels='[{"heading":"Industry","rows":[{"label":"Education","light":{…},"median":52.1,"q1":44,
//                            "q3":60,"above":false,"faded":false,"tip":"…"}],"none":"Defined by the standard, none …"}]'
//                  bands='{"heading":"Each industry, by band","lede":"…","rows":[{"label":"All in this reading",
//                         "reference":true,"light":{…},"parts":[{"band":"Weak","count":414,"text":"40%","tip":"…"}]}],
//                         "after":"Too few to read yet: …"}'>
//
// What the codebases of each kind of software score (CAI decision 0029): one panel per facet of the
// standard's subject tags, a row per value with carriers, each row a middle-half bar and a median dot
// against every codebase in the same reading that says what kind it is (shaded: their middle half;
// dashed: their median). Then every industry by band.
//
// ★★ THE ROWS ARE THE PAGE'S, so a panel grows as more codebases carry tags; the widget draws what
// it is handed and decides nothing about which rows exist.
//
// ★ ABOVE AND BELOW ARE TOLD BY PLACE AND BY FILL, NOT BY BAND INK. A median is not banded on this
// page (its codebases were scored under several rubric versions), so the dot is the accent, filled
// above the median of all and hollow below it. Only the band chart wears the band colours, on the
// bands themselves.
//
// DATA ONLY: no api-base, no fetch.
import { CaiIsland, TOKENS_CSS, BASE_CSS, escapeHtml, renderInline } from "./tokens.js";
import { HINT_CSS } from "./hint.js";
import { RAIL_CSS, railHtml } from "./rail.js";
import { LIGHT_CSS, lightHtml } from "./light.js";

const BAND_VARS = {
  critical: "--band-critical",
  weak: "--band-poor",
  adequate: "--band-fair",
  strong: "--band-healthy",
  exemplary: "--band-exemplary",
};

const CSS = TOKENS_CSS + BASE_CSS + HINT_CSS + RAIL_CSS + LIGHT_CSS + `
:host { --on-band: #15191e; }
:host([data-theme="light"]) { --on-band: #ffffff; }
.kp-lede { margin: 0 0 10px; color: var(--muted); font-size: var(--fs-sm); line-height: 1.55; }
.kp-key { display: flex; flex-wrap: wrap; gap: 6px 18px; align-items: center; font-size: var(--fs-xs); color: var(--muted); margin: 0 0 14px; }
.kp-key > span { display: inline-flex; align-items: center; gap: 6px; }
.kp-wrap { container-type: inline-size; container-name: kinds; }
.kp-panels { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
@container kinds (max-width: 720px) { .kp-panels { grid-template-columns: minmax(0, 1fr); } }
.kp-card { background: var(--surface); border: 1px solid var(--border); border-radius: var(--r-lg); padding: 16px 18px; min-width: 0; }
.kp-card h3 { margin: 0 0 10px; font-size: var(--fs-lg); font-weight: 650; color: var(--heading); }
.kp-rows { display: grid; grid-template-columns: minmax(0, 1.2fr) 16px minmax(0, 1.4fr); column-gap: 10px; align-items: center; }
.kp-rows > * { min-width: 0; position: relative; }
.kp-rows > *:hover, .kp-rows > *:focus-within { z-index: 3; }
.kp-label { font-size: var(--fs-sm); text-align: right; line-height: 1.25; padding: 4px 0; overflow-wrap: anywhere; }
.kp-faded { opacity: .45; }
.kp-light { display: flex; justify-content: center; }
.kp-light .info-hint { position: static; }
.kp-track { height: 100%; min-height: 26px; }
.kp-half { position: absolute; top: 0; bottom: 0; background: var(--accent-wash); }
.kp-all { position: absolute; top: 0; bottom: 0; border-left: 1px dashed var(--ink-soft); }
.kp-bar { position: absolute; top: 50%; height: 4px; margin-top: -2px; border-radius: 2px; background: var(--border-strong); }
.kp-dot { position: absolute; top: 50%; width: 10px; height: 10px; margin: -7px 0 0 -7px; border-radius: 50%;
  border: 2px solid var(--accent-ink); background: var(--accent); box-sizing: content-box; }
.kp-dot.is-below { background: var(--bg); }
.kp-axis { grid-column: 3; display: flex; justify-content: space-between; font: 10px var(--font-mono); color: var(--muted); padding-top: 4px; }
.kp-none { margin: 12px 0 0; font-size: var(--fs-xs); color: var(--muted); line-height: 1.5; }
.kp-bands { margin-top: 16px; }
.kp-bands .kp-lede { font-size: var(--fs-xs); }
.kp-band-key { display: flex; flex-wrap: wrap; gap: 6px 14px; font-size: var(--fs-xs); color: var(--muted); margin: 0 0 10px; }
.kp-band-key > span { display: inline-flex; align-items: center; gap: 6px; }
.kp-chip { width: 11px; height: 11px; border-radius: 3px; display: inline-block; }
.kp-brows { display: grid; grid-template-columns: minmax(0, 15rem) 16px minmax(0, 1fr); column-gap: 10px; row-gap: 6px; align-items: center; }
.kp-brows > * { min-width: 0; position: relative; }
.kp-brows > *:hover, .kp-brows > *:focus-within { z-index: 3; }
.kp-blabel { font-size: var(--fs-xs); text-align: right; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.kp-blabel.is-ref { font-weight: 700; color: var(--heading); }
.kp-stack { display: flex; height: 22px; gap: 2px; }
.kp-seg { display: flex; align-items: center; justify-content: center; border-radius: 3px; min-width: 2px;
  font: 10.5px var(--font-mono); color: var(--on-band); overflow: hidden; white-space: nowrap; }
.kp-foot { margin: 12px 0 0; font-size: var(--fs-xs); color: var(--muted); line-height: 1.5; }
`;

function pos(v, lo, hi) {
  const x = ((Number(v) - lo) / (hi - lo)) * 100;
  return Math.max(0, Math.min(100, x));
}

function bandVar(band) {
  return BAND_VARS[String(band || "").toLowerCase()] || "--border-strong";
}

function panelHtml(p, ref, lo, hi) {
  const rows = (Array.isArray(p.rows) ? p.rows : []).filter((r) => r && r.label);
  let h = `<section class="kp-card"><h3>${escapeHtml(p.heading || "")}</h3>`;
  if (rows.length > 0) {
    h += `<div class="kp-rows">`;
    for (const r of rows) {
      const faded = r.faded ? " kp-faded" : "";
      h += `<div class="kp-label${faded}" title="${escapeHtml(r.label)}">${escapeHtml(r.label)}</div>`;
      h += `<div class="kp-light${faded}">${lightHtml(r.light)}</div>`;
      h += `<div class="kp-track${faded}" title="${escapeHtml(r.tip || "")}">`;
      if (ref.q1 != null && ref.q3 != null) {
        h += `<span class="kp-half" style="left:${pos(ref.q1, lo, hi)}%;width:${pos(ref.q3, lo, hi) - pos(ref.q1, lo, hi)}%"></span>`;
      }
      if (ref.median != null) h += `<span class="kp-all" style="left:${pos(ref.median, lo, hi)}%"></span>`;
      if (r.q1 != null && r.q3 != null) {
        h += `<span class="kp-bar" style="left:${pos(r.q1, lo, hi)}%;width:${Math.max(0.5, pos(r.q3, lo, hi) - pos(r.q1, lo, hi))}%"></span>`;
      }
      if (r.median != null) {
        h += `<span class="kp-dot${r.above ? "" : " is-below"}" style="left:${pos(r.median, lo, hi)}%"></span>`;
      }
      h += `<span class="sr-only">${escapeHtml(r.tip || "")}</span></div>`;
    }
    const ticks = [];
    for (let v = lo; v <= hi + 1e-9; v += 10) ticks.push(`<span>${escapeHtml(String(Math.round(v)))}</span>`);
    h += `<div class="kp-axis" aria-hidden="true">${ticks.join("")}</div>`;
    h += `</div>`;
  }
  if (p.none) h += `<p class="kp-none">${escapeHtml(p.none)}</p>`;
  h += `</section>`;
  return h;
}

function bandsHtml(b) {
  const rows = (Array.isArray(b.rows) ? b.rows : []).filter((r) => r && r.label);
  if (rows.length === 0 && !b.after) return "";
  let h = `<section class="kp-card kp-bands">`;
  if (b.heading) h += `<h3>${escapeHtml(b.heading)}</h3>`;
  if (b.lede) h += `<p class="kp-lede">${renderInline(b.lede)}</p>`;
  h += `<div class="kp-band-key">` +
    Object.keys(BAND_VARS).map((k) =>
      `<span><i class="kp-chip" style="background:var(${BAND_VARS[k]})"></i>${escapeHtml(k[0].toUpperCase() + k.slice(1))}</span>`).join("") +
    `</div>`;
  h += `<div class="kp-brows">`;
  for (const r of rows) {
    h += `<div class="kp-blabel${r.reference ? " is-ref" : ""}" title="${escapeHtml(r.label)}">${escapeHtml(r.label)}</div>`;
    h += `<div class="kp-light">${lightHtml(r.light)}</div>`;
    const parts = (Array.isArray(r.parts) ? r.parts : []).filter((p) => p && Number(p.count) > 0);
    h += `<div class="kp-stack" role="img" aria-label="${escapeHtml(parts.map((p) => p.tip || "").join("; "))}">`;
    for (const p of parts) {
      h += `<span class="kp-seg" style="flex:${Number(p.count)};background:var(${bandVar(p.band)})" title="${escapeHtml(p.tip || "")}">` +
        `${escapeHtml(p.text || "")}</span>`;
    }
    h += `</div>`;
  }
  h += `</div>`;
  if (b.after) h += `<p class="kp-none">${escapeHtml(b.after)}</p>`;
  h += `</section>`;
  return h;
}

customElements.define(
  "cai-kind-panels",
  class extends CaiIsland {
    render(root) {
      const panels = (this.json("panels", []) || []).filter((p) => p && p.heading);
      const ref = this.json("reference", {}) || {};
      const bands = this.json("bands", {}) || {};
      const key = this.json("key", {}) || {};
      const lo = Number(ref.lo ?? 0);
      const hi = Number(ref.hi ?? 100) > lo ? Number(ref.hi ?? 100) : lo + 10;
      const kicker = (this.getAttribute("kicker") || "").trim();
      const lede = this.getAttribute("lede");
      const footnote = this.getAttribute("footnote");

      let content = "";
      if (lede) content += `<p class="kp-lede">${renderInline(lede)}</p>`;
      const keys = [];
      if (key.above) keys.push(`<span><span class="kp-dot" style="position:static;margin:0"></span>${escapeHtml(key.above)}</span>`);
      if (key.below) keys.push(`<span><span class="kp-dot is-below" style="position:static;margin:0"></span>${escapeHtml(key.below)}</span>`);
      if (key.half) keys.push(`<span>${escapeHtml(key.half)}</span>`);
      if (key.faded) keys.push(`<span>${escapeHtml(key.faded)}</span>`);
      if (keys.length) content += `<div class="kp-key">${keys.join("")}</div>`;
      content += `<div class="kp-wrap">`;
      if (panels.length > 0) content += `<div class="kp-panels">${panels.map((p) => panelHtml(p, ref, lo, hi)).join("")}</div>`;
      content += bandsHtml(bands);
      content += `</div>`;
      if (footnote) content += `<p class="kp-foot">${renderInline(footnote)}</p>`;

      let out = `<style>${CSS}</style>`;
      out += kicker ? railHtml({ kicker, tip: this.getAttribute("tip"), content }) : content;
      root.innerHTML = out;
    }
  }
);
