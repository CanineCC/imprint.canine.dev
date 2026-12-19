// The corpus sheet's version 2 islands (CAI decision 0029): cai-overview, cai-cut-board and
// cai-kind-panels, rendered from the BUILT bundles by a real Chromium.
//
//   node --test widgets/_src/tests/
//
import { test, describe, before, after } from "node:test";
import assert from "node:assert/strict";
import { withIslands } from "./harness.mjs";

const light = (key, tip) => ({ key, label: key === "green" ? "Sure" : key === "yellow" ? "Indicative" : "Too few to read", tip });

const OVERVIEW = {
  cards: JSON.stringify([
    { label: "§1 Population", href: "#population", figures: [{ value: "28%", text: "had no readable dependency graph" }] },
    {
      label: "§2 Findings",
      href: "#findings",
      figures: [
        { value: "70%", text: "have known-vulnerable dependencies" },
        { value: "86%", text: "have no disclosure policy" },
      ],
    },
  ]),
  "legend-heading": "How sure each figure is:",
  legend: JSON.stringify([
    { key: "green", text: "Sure: median within ±2 points, a share within ±5" },
    { key: "yellow", text: "Indicative: within ±5 and ±10" },
    { key: "red", text: "Too few to read: wider than that" },
  ]),
  "legend-note": "Hover a light for its counts.",
};

const ROWS = [
  { label: "Elixir", href: "/x/", light: light("green", "Sure. The median of 412 codebases …"), median: 60.7, medianText: "Elixir: median CAI 60.7", share: 0.71, shareText: "71%", shareTip: "71% of …" },
  { label: "Erlang", light: light("yellow", "Indicative. …"), median: 58.1, medianText: "Erlang: median CAI 58.1", share: null, unmeasured: "nothing a scanner could resolve" },
  { label: "Iran", light: light("red", "Too few to read. …"), median: 45.0, medianText: "Iran", share: 0.9, shareText: "90%", shareTip: "…" },
  { label: "Japan", light: light("yellow", "…"), median: 50.0, medianText: "Japan", share: 0.6, shareText: "60%", shareTip: "…" },
  { label: "Peru", light: light("red", "…"), median: 48.0, medianText: "Peru", share: 0.5, shareText: "50%", shareTip: "…" },
  { label: "Unknown", unplaced: true, light: light("green", "Sure. …"), median: 52.0, medianText: "Unknown", share: 0.69, shareText: "69%", shareTip: "…" },
];

const BOARD = {
  kicker: "§4 By country",
  tip: "How sure a row is.",
  lede: "The same, per country the owners say they are in.",
  columns: "3",
  board: JSON.stringify({
    labelHeading: "Country",
    medianHeading: "Median CAI",
    shareHeading: "Vulnerable",
    axis: { lo: 30, hi: 70, reference: 54.1, referenceText: "54.1, the median of all" },
    rows: ROWS,
  }),
};

const KINDS = {
  kicker: "§5 By kind of software",
  lede: "What the codebases of one kind score.",
  footnote: "§5 is taken over a smaller population.",
  key: JSON.stringify({ above: "Median above all in this reading", below: "Below", half: "Bar: the middle half", faded: "Faded: too few to read" }),
  reference: JSON.stringify({ median: 54.2, q1: 45.4, q3: 61.2, lo: 30, hi: 70, text: "All 1,028" }),
  panels: JSON.stringify([
    {
      heading: "Industry",
      rows: [
        { label: "Developer tools and infrastructure", light: light("yellow", "…"), median: 56.1, q1: 49, q3: 63, above: true, faded: false, tip: "…" },
        { label: "Healthcare and life sciences", light: light("red", "…"), median: 51, q1: 44, q3: 58, above: false, faded: true, tip: "…" },
      ],
      none: "Defined by the standard, none in this reading yet: Insurance.",
    },
    { heading: "Architecture", rows: [], none: "Defined by the standard, none in this reading yet: Vertical slices, CQRS." },
  ]),
  bands: JSON.stringify({
    heading: "Each industry, by band",
    lede: "How the codebases of each industry fall into the bands.",
    rows: [
      { label: "All in this reading", reference: true, light: light("green", "…"), parts: [{ band: "Weak", count: 414, text: "40%", tip: "Weak" }, { band: "Adequate", count: 576, text: "56%", tip: "Adequate" }] },
    ],
    after: "Too few to read yet: Healthcare and life sciences.",
  }),
};

describe("cai-overview", () => {
  let r;
  before(async () => {
    r = await withIslands([{ tag: "cai-overview", attrs: OVERVIEW }], { width: 1280 });
  });
  after(() => r?.close());

  test("a card carries its headline figures and nothing else, two of them side by side", async () => {
    const text = await r.page.evaluate(() =>
      [...document.querySelector("cai-overview").shadowRoot.querySelectorAll("a.ov-card")].map((a) => a.innerText.replace(/\s+/g, " ").trim()));
    assert.deepEqual(text, [
      "§1 POPULATION 28% had no readable dependency graph",
      "§2 FINDINGS 70% have known-vulnerable dependencies 86% have no disclosure policy",
    ]);
    const two = await r.page.evaluate(() => {
      const spans = document.querySelector("cai-overview").shadowRoot.querySelectorAll("a.ov-card")[1].querySelectorAll(".ov-value");
      return [...spans].map((s) => s.getBoundingClientRect().y);
    });
    assert.equal(two.length, 2);
    assert.equal(Math.round(two[0]), Math.round(two[1]), "the two figures share a line");
  });

  test("the key states the lights' words, and it is the only place they are written", async () => {
    const legend = await r.page.evaluate(() => document.querySelector("cai-overview").shadowRoot.querySelector(".ov-legend").innerText);
    assert.match(legend, /How sure each figure is:/);
    assert.match(legend, /Sure: median within ±2 points/);
    assert.equal(await r.page.evaluate(() => document.querySelector("cai-overview").shadowRoot.querySelectorAll(".lt").length), 3);
  });
});

describe("cai-cut-board", () => {
  let r;
  before(async () => {
    r = await withIslands([{ tag: "cai-cut-board", attrs: BOARD }], { width: 1280 });
  });
  after(() => r?.close());

  test("the rows run down three columns, each with its own header", async () => {
    const grids = await r.page.evaluate(() =>
      [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-grid")].map((g) => g.getBoundingClientRect().x));
    assert.equal(grids.length, 3);
    assert.ok(grids[0] < grids[1] && grids[1] < grids[2], "side by side");
  });

  test("a light is a circle with no word beside it; its words are its tip and its name", async () => {
    const cells = await r.page.evaluate(() =>
      [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-light")].map((c) => ({
        visible: [...c.querySelectorAll(":scope > .info-hint > :not(.info-hint-tip)")].map((e) => e.innerText).join(""),
        name: c.querySelector(".lt-hint")?.getAttribute("aria-label"),
        shapes: c.querySelector(".lt")?.className,
      })));
    assert.equal(cells.length, 6);
    for (const c of cells) assert.equal(c.visible.trim(), "");
    assert.match(cells[0].name, /^Sure\. The median of 412 codebases/);
    assert.deepEqual(cells.slice(0, 3).map((c) => c.shapes), ["lt lt-green", "lt lt-yellow", "lt lt-red"]);
  });

  test("a row with no measured share draws no bar and says why", async () => {
    const row = await r.page.evaluate(() => {
      const cells = [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-grid [role=cell]")];
      return { bars: cells.slice(4, 8).filter((c) => c.querySelector(".cb-track")).length, text: cells[7].innerText };
    });
    assert.equal(row.bars, 0);
    assert.equal(row.text.trim(), "nothing a scanner could resolve");
  });

  test("the unplaced row is set apart, and the dot sits where its median is on the axis", async () => {
    assert.equal(
      await r.page.evaluate(() => document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-label.is-unplaced").length),
      1);
    const left = await r.page.evaluate(() => document.querySelector("cai-cut-board").shadowRoot.querySelector(".cb-dot").style.left);
    assert.equal(left, `${((60.7 - 30) / 40) * 100}%`);
  });

  test("every row lines up with its neighbour across columns, though one column is shorter", async () => {
    const two = await withIslands([{ tag: "cai-cut-board", attrs: { ...BOARD, columns: "2", board: JSON.stringify({
      ...JSON.parse(BOARD.board), rows: ROWS.slice(0, 5) }) } }], { width: 1280 });
    try {
      const ys = await two.page.evaluate(() =>
        [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-grid")].map((g) =>
          [...g.querySelectorAll(".cb-label, .cb-h:first-child")].map((c) => Math.round(c.getBoundingClientRect().y))));
      assert.equal(ys.length, 2);
      assert.deepEqual(ys[1], ys[0].slice(0, ys[1].length), `left ${ys[0]} right ${ys[1]}`);
      const headers = await two.page.evaluate(() =>
        [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-h")].map((h) => Math.round(h.getBoundingClientRect().height)));
      assert.equal(new Set(headers).size, 1, `header heights ${headers}`);
    } finally {
      await two.close();
    }
  });

  test("narrow, the rows fold to one column and the page does not scroll sideways", async () => {
    const n = await withIslands([{ tag: "cai-cut-board", attrs: BOARD }], { width: 400 });
    try {
      const xs = await n.page.evaluate(() =>
        [...document.querySelector("cai-cut-board").shadowRoot.querySelectorAll(".cb-grid")].map((g) => Math.round(g.getBoundingClientRect().x)));
      assert.equal(new Set(xs).size, 1);
      assert.equal(await n.overflows(), false);
    } finally {
      await n.close();
    }
  });
});

describe("cai-kind-panels", () => {
  let r;
  before(async () => {
    r = await withIslands([{ tag: "cai-kind-panels", attrs: KINDS }], { width: 1280 });
  });
  after(() => r?.close());

  test("a row too few to read is faded, and the others are not", async () => {
    const faded = await r.page.evaluate(() =>
      [...document.querySelector("cai-kind-panels").shadowRoot.querySelectorAll(".kp-label")].map((l) => l.classList.contains("kp-faded")));
    assert.deepEqual(faded, [false, true]);
  });

  test("a panel with no rows still names the values nobody carries", async () => {
    const nones = await r.page.evaluate(() =>
      [...document.querySelector("cai-kind-panels").shadowRoot.querySelectorAll(".kp-none")].map((p) => p.innerText));
    assert.ok(nones.includes("Defined by the standard, none in this reading yet: Vertical slices, CQRS."));
    assert.ok(nones.includes("Too few to read yet: Healthcare and life sciences."));
  });

  test("above and below are told by fill, not only by colour", async () => {
    const below = await r.page.evaluate(() =>
      [...document.querySelector("cai-kind-panels").shadowRoot.querySelectorAll(".kp-track .kp-dot")].map((d) => d.classList.contains("is-below")));
    assert.deepEqual(below, [false, true]);
  });

  test("the band chart draws each band in proportion to its count", async () => {
    const widths = await r.page.evaluate(() =>
      [...document.querySelector("cai-kind-panels").shadowRoot.querySelectorAll(".kp-seg")].map((s) => s.getBoundingClientRect().width));
    assert.equal(widths.length, 2);
    assert.ok(Math.abs(widths[0] / widths[1] - 414 / 576) < 0.05, `${widths}`);
  });
});
