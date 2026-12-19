// The precision light of the corpus sheet (CAI decision 0029): how precise one row's figures are,
// read off the row's own counts by the standard, never by this widget.
//
//   {"key":"green|yellow|red","label":"Precise","tip":"Precise. The median of 1,204 codebases …"}
//
// ★★ THREE SHAPES, NOT THREE COLOURS. Filled, half and ring, so the level is never told by colour
// alone; the colours only repeat what the shape already says.
//
// ★★ NO WORD BESIDE IT. The owner took the word off the page: the circle is the whole mark, and the
// level in words is the trigger's accessible name and the first sentence of its tip, which also
// carries the counts and the interval each gives — the counts a reader checks a share against.
//
// The tip is the shared (i) mechanism of hint.js, with the circle as its trigger.
import { escapeHtml, renderInline } from "./tokens.js";

const KEYS = new Set(["green", "yellow", "red"]);

export const LIGHT_CSS = `
:host { --light-green: #66bb6a; --light-yellow: #e0b13a; --light-red: #ef6f66; }
:host([data-theme="light"]) { --light-green: #2e7d32; --light-yellow: #9a6e00; --light-red: #b3261e; }
.lt { display: inline-block; width: 12px; height: 12px; border-radius: 50%; flex: none;
  border: 2px solid var(--lt); background: var(--lt); vertical-align: middle; }
.lt-green { --lt: var(--light-green); }
.lt-yellow { --lt: var(--light-yellow); background: linear-gradient(90deg, var(--lt) 50%, transparent 50%); }
.lt-red { --lt: var(--light-red); background: transparent; }
.lt-hint { margin-left: 0; cursor: help; }
/* ★ A CLOSED TIP TAKES NO ROOM. hint.js hides a tip with visibility, so a hidden tip still counts toward the page's scroll width;
   a light sits mid-row, and a 280px tip hanging off it made a 400px page scroll sideways. Not displayed until it is asked for. */
.lt-hint .info-hint-tip { display: none; left: 0; right: auto; width: max-content; max-width: min(280px, 55vw); }
.lt-hint:hover .info-hint-tip, .lt-hint:focus .info-hint-tip, .lt-hint:focus-within .info-hint-tip { display: block; }
.lt-hint:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 50%; }
.lt-legend { display: flex; flex-wrap: wrap; gap: 6px 18px; align-items: center; font-size: var(--fs-xs); color: var(--muted); }
.lt-legend > span { display: inline-flex; align-items: center; gap: 6px; }
`;

/** The key a light is drawn by; anything unrecognised is drawn as the least precise, never the most. */
export function lightKey(light) {
  const k = String((light && light.key) || "").trim().toLowerCase();
  return KEYS.has(k) ? k : "red";
}

/** The circle alone, for a legend: no tip, hidden from a screen reader (the legend's text says it). */
export function lightDotHtml(key) {
  return `<span class="lt lt-${lightKey({ key })}" aria-hidden="true"></span>`;
}

/** The circle with its tip. Returns "" for no light at all. */
export function lightHtml(light) {
  if (!light) return "";
  const key = lightKey(light);
  const label = String(light.label || "");
  const tip = String(light.tip || "").trim();
  const paragraphs = tip
    .split(/\n\s*\n/)
    .map((p) => p.trim())
    .filter((p) => p !== "")
    .map((p) => `<p>${renderInline(p)}</p>`)
    .join("");
  return (
    `<span class="info-hint lt-hint" tabindex="0" role="img" aria-label="${escapeHtml(tip || label)}">` +
    `<span class="lt lt-${key}" aria-hidden="true"></span>` +
    (paragraphs ? `<span class="info-hint-tip" aria-hidden="true">${paragraphs}</span>` : "") +
    `</span>`
  );
}

/** The key to the three lights: [{key, text}]. */
export function lightLegendHtml(items) {
  const list = (items || []).filter((i) => i && i.text);
  if (list.length === 0) return "";
  return (
    `<div class="lt-legend">` +
    list.map((i) => `<span>${lightDotHtml(i.key)}${escapeHtml(i.text)}</span>`).join("") +
    `</div>`
  );
}
