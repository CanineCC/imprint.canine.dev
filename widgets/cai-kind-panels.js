var v=`
:host {
  /* neutrals \u2014 dark "graphite" */
  --bg: #15191e;
  --surface: #1c2127;
  --surface-2: #232a31;
  --border: #2d353e;
  --border-strong: #3a444f;
  --ink: #e4e9ed;
  --ink-soft: #b9c2cb;
  --muted: #8694a1;
  --heading: #f2f5f8;
  /* accent \u2014 watchdog "steel" is the family default */
  --accent: #7faace;
  --accent-ink: #9bbedb;
  --accent-wash: #1e2c39;
  --accent-strong: #b7d2e8;
  --on-accent: #15191e;
  /* bands (identical across products \u2014 the CAI vocabulary). dark = DarkHex. */
  --band-exemplary: #3fb97c;
  --band-healthy: #62c088;
  --band-fair: #d6a93a;
  --band-poor: #e08a5c;
  --band-critical: #d8635c;
  --band-exemplary-text: #3fb97c;
  --band-healthy-text: #62c088;
  --band-fair-text: #d6a93a;
  --band-poor-text: #e08a5c;
  --band-critical-text: #d8635c;
  /* CAI ladder marker \u2014 THEME-FIXED dark ink + explicit white casing. */
  --mk: #1c2522;
  --mk-on: #ffffff;
  /* shape & depth */
  --r-sm: 6px;
  --r-md: 10px;
  --r-lg: 14px;
  --r-full: 999px;
  --shadow-overlay: 0 4px 16px rgb(0 0 0 / 0.35);
  /* type */
  --font-ui: "Schibsted Grotesk", system-ui, sans-serif;
  --font-mono: "JetBrains Mono", ui-monospace, monospace;
  --fs-2xs: 11px;
  --fs-xs: 12px;
  --fs-sm: 13px;
  --fs-md: 14px;
  --fs-lg: 16px;
  --fs-xl: 20px;
  --fs-2xl: 25px;
  --fs-3xl: 31px;
  --fs-4xl: 39px;
  --hairline: var(--border);
}
:host([data-theme="light"]) {
  --bg: #fcfcfd;
  --surface: #f5f7f9;
  --surface-2: #edf0f3;
  --border: #e1e6eb;
  --border-strong: #cbd3da;
  --ink: #1c2126;
  --ink-soft: #434b54;
  --muted: #616b76;
  --heading: #14181d;
  --accent: #4682b4;
  --accent-ink: #2f5d85;
  --accent-wash: #eaf1f7;
  --accent-strong: #264b6b;
  --on-accent: #ffffff;
  --band-exemplary: #0e5c3a;
  --band-healthy: #3c8f59;
  --band-fair: #ad8217;
  --band-poor: #cf6b3a;
  --band-critical: #9c2d2a;
  --band-exemplary-text: #0e5c3a;
  --band-healthy-text: #2e6e45;
  --band-fair-text: #7e5f10;
  --band-poor-text: #a84e22;
  --band-critical-text: #9c2d2a;
  --shadow-overlay: 0 4px 16px rgb(20 25 30 / 0.1);
}
/* Per-product accents (harmonized siblings of the watchdog steel). */
:host([data-brand="assay"]) {
  --accent: #8fa2d4;
  --accent-ink: #a9b8de;
  --accent-wash: #232a44;
  --accent-strong: #c2cdea;
  --on-accent: #15191e;
}
:host([data-brand="assay"][data-theme="light"]) {
  --accent: #4a5d96;
  --accent-ink: #35456f;
  --accent-wash: #eceff7;
  --accent-strong: #2c3a61;
  --on-accent: #ffffff;
}
:host([data-brand="cai"]) {
  --accent: #6fbfa4;
  --accent-ink: #8fcdb8;
  --accent-wash: #1b332c;
  --accent-strong: #aedccb;
  --on-accent: #15191e;
}
:host([data-brand="cai"][data-theme="light"]) {
  --accent: #2e7d64;
  --accent-ink: #226050;
  --accent-wash: #e6f1ec;
  --accent-strong: #1c4f41;
  --on-accent: #ffffff;
}
:host([data-brand="assert"]) {
  --accent: #b6b6d6;
  --accent-ink: #cbcbe5;
  --accent-wash: #262635;
  --accent-strong: #dfdff1;
  --on-accent: #15191e;
}
:host([data-brand="assert"][data-theme="light"]) {
  --accent: #56557a;
  --accent-ink: #444367;
  --accent-wash: #efeff9;
  --accent-strong: #3d3b5d;
  --on-accent: #ffffff;
}
`;function s(t){return String(t??"").replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;")}function c(t){if(t==null||t==="")return"";let n=/(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))/g,e="",a=0,r;for(;(r=n.exec(t))!==null;){r.index>a&&(e+=s(t.slice(a,r.index)));let i=r[0];if(i.startsWith("**"))e+=`<strong>${s(i.slice(2,-2))}</strong>`;else if(i.startsWith("`"))e+=`<code>${s(i.slice(1,-1))}</code>`;else{let l=/^\[([^\]]+)\]\(([^)]+)\)$/.exec(i);l?e+=`<a href="${s(l[2])}">${s(l[1])}</a>`:e+=s(i)}a=r.index+i.length}return a<t.length&&(e+=s(t.slice(a))),e}var k=`
:host { display: block; color: var(--ink); font: 400 var(--fs-md)/1.5 var(--font-ui); }
* { box-sizing: border-box; }
a { color: var(--accent-ink); text-decoration: none; }
a:hover { text-decoration: underline; }
code { background: var(--surface-2); padding: 1px 5px; border-radius: var(--r-sm); font: 500 var(--fs-xs) var(--font-mono); }
strong { font-weight: 600; }
.sr-only { position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; border: 0; }
`;var g=class extends HTMLElement{#e;connectedCallback(){this.shadowRoot||this.attachShadow({mode:"open"}),this.#t(),this.render(this.shadowRoot),typeof this.liveLoad=="function"&&Promise.resolve(this.liveLoad()).catch(()=>{}),this.#e=new MutationObserver(()=>{let n=this.dataset.theme;this.#t(),this.dataset.theme!==n&&this.render(this.shadowRoot)}),this.#e.observe(document.documentElement,{attributes:!0,attributeFilter:["data-theme"]})}apiBase(){return(this.getAttribute("api-base")||"").trim()}disconnectedCallback(){this.#e?.disconnect()}#t(){let n=document.documentElement.dataset.theme||(matchMedia("(prefers-color-scheme: dark)").matches?"dark":"light");this.dataset.theme=n;let e=(this.getAttribute("brand")||"").trim().toLowerCase();e==="assay"||e==="cai"||e==="watchdog"||e==="assert"?this.dataset.brand=e:delete this.dataset.brand}json(n,e){let a=this.getAttribute(n);if(a==null||a.trim()==="")return e;try{return JSON.parse(a)}catch{return e}}};var y=`
.info-hint { position: relative; display: inline-flex; align-items: center; vertical-align: middle; margin-left: 6px; cursor: help; }
.info-hint:focus { outline: none; }
.info-hint-dot { width: 15px; height: 15px; border-radius: 50%; border: 1px solid var(--border-strong); color: var(--muted);
  font: italic 700 10px/1 Georgia, "Times New Roman", serif; display: grid; place-items: center; }
.info-hint:hover .info-hint-dot, .info-hint:focus .info-hint-dot { border-color: var(--accent); color: var(--accent); }
.info-hint-tip { position: absolute; left: 0; top: calc(100% + 8px); z-index: 60; width: max-content;
  max-width: min(320px, calc(100vw - 32px));
  background: var(--surface); color: var(--muted); border: 1px solid var(--border-strong); border-radius: 8px;
  box-shadow: var(--shadow-overlay); padding: 10px 12px; font-size: var(--fs-sm); font-weight: 400; line-height: 1.5;
  white-space: normal; text-align: left; opacity: 0; visibility: hidden; transform: translateY(-3px);
  transition: opacity .12s ease, transform .12s ease; pointer-events: none; }
.info-hint-tip a { pointer-events: auto; }
/* Paragraphs inside a tip sit tight \u2014 the UA's 1em block margins read as gaps in a small pop. */
.info-hint-tip > p { margin: 4px 0 0; }
.info-hint-tip > p:first-child { margin-top: 0; }
.info-hint-tip > p:last-child { margin-bottom: 0; }
.info-hint:hover .info-hint-tip, .info-hint:focus .info-hint-tip, .info-hint:focus-within .info-hint-tip {
  opacity: 1; visibility: visible; transform: none; pointer-events: auto; }
/* Flip to the right edge when the dot sits at the end of a row or the last column of a grid \u2014
   a tip anchored left:0 there hangs off the island, and in the last column off the page. */
.info-hint.hint-right .info-hint-tip { left: auto; right: 0; }

/* \u2500\u2500 Anchoring the tip to its SUBJECT rather than its dot \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500
   app.css carries a third variant, .hint-card, for the case neither left:0 nor right:0 can
   solve, and its comment states the reason: "the dot sits at the card's right edge, so any tip
   wider than the dot's offset overhangs the card's LEFT edge and, in the first column, the
   viewport. Spanning the card makes the tip exactly as wide as its subject, so it can never
   overflow at any column or width."

   An island hits that case constantly, because an absolutely positioned tip STILL COUNTS toward
   the document's scroll width even while it is hidden. A single 320px tip hanging off the last
   column of a four-up grid is enough to make the whole page scroll sideways at every viewport \u2014
   measured, not assumed: it was the only thing over the line at both 1280 and 400.

   app.css pins .hint-card's insets to one particular card's padding, which does not generalise.
   Here the geometry belongs to the SUBJECT \u2014 a grid cell, a table row, a figures row \u2014 so each
   island scopes these three declarations to its own container instead, and this comment is the
   one place that says why they all look the same:

     <subject> { position: relative; }              the tip's containing block
     <subject> .info-hint { position: static; }     so left/right resolve against the subject
     <subject> .info-hint-tip { left: 0; right: auto; max-width: min(320px, 100%); }

   The max-width is the whole trick: 320px where the subject has room for it, the subject's own
   width where it does not, and never a pixel past either. A subject that is itself inside the
   island cannot then push the page.

   One consequence to hold onto: a positioned subject paints its tip inside its own stacking
   order, so a LATER sibling row would draw over a tip that opens across it. Each island lifts
   the subject on :hover/:focus-within for that reason \u2014 see the z-index bumps at the call sites. */
@media (prefers-reduced-motion: reduce) { .info-hint-tip { transition: none; } }
`;function $(t,{right:n=!1,label:e="More information"}={}){let a=t==null?"":String(t).trim();if(a==="")return"";let r=a.split(/\n\s*\n/).map(l=>l.trim()).filter(l=>l!=="").map(l=>`<p>${c(l)}</p>`).join("");return`<span class="${n?"info-hint hint-right":"info-hint"}" tabindex="0" role="note" aria-label="${s(e||"More information")}"><span class="info-hint-dot" aria-hidden="true">i</span><span class="info-hint-tip">${r}</span></span>`}var S=`
/* \u2605 THE ONE CONTAINER, DECLARED ONCE FOR THE FOUR ISLANDS THAT TAKE THIS RAIL.
   Every width question an island asks is about a box inside the page, never about the page: a
   rail takes 112px and a gutter out of the column, so an island 648px wide has 512px of content
   and a viewport media query calls that a wide page. It is named rather than left to
   nearest-ancestor resolution because naming is what makes the answer stable \u2014 an unnamed
   @container binds to whichever container is nearest when the rule RUNS, so adding a container
   anywhere inside an island would silently re-point every unnamed query beneath it at a
   different box. That is not hypothetical: it is what would have happened to the wide bar's
   legend in cai-share-bars the moment a container was put on .rail-body.
   \u2605 AND IT IS ON :host, NOT ON .rail \u2014 a @container rule styles the DESCENDANTS of its
   container and never the container itself, so the stacking rule at the foot of this file could
   not have asked a container that was .rail. */
:host { container-type: inline-size; container-name: island; }
.rail { display: grid; grid-template-columns: 112px minmax(0, 1fr); gap: 0 24px;
  align-items: start; position: relative; }
.rail-side { display: flex; align-items: flex-start; padding-top: 3px; min-width: 0; }
.rail-kicker { font-size: 10.5px; letter-spacing: .16em; text-transform: uppercase;
  color: var(--muted); font-weight: 700; overflow-wrap: anywhere; }
.rail-body { min-width: 0; }
/* The KICKER's (i) \u2014 and only that one \u2014 takes the rail as its subject, so its tip can never
   reach past the island. Every other (i) inside keeps the subject its own island gave it. */
.rail-side .info-hint { position: static; }
.rail-side .info-hint-tip { left: 0; right: auto; max-width: min(320px, 100%); }
/* A tip opens across the content beside it, which would otherwise paint over it. */
.rail:hover, .rail:focus-within { z-index: 2; }
/* The label takes its own line under 560px OF THE ISLAND \u2014 the same width at which
   cai-share-bars reflows, so two adjacent sections never disagree about when a page has become
   narrow. A 112px column plus a 24px gutter is a third of a 400px screen spent on two words.
   Of the island, because an island is not the page: dropped into a 380px column of a 1280px
   page, a viewport query kept the rail beside 244px of content and nothing failed. */
@container island (max-width: 560px) {
  .rail { grid-template-columns: minmax(0, 1fr); gap: 10px; }
  .rail-side { padding-top: 0; }
}
`;function A({kicker:t,tip:n,content:e}){return`<div class="rail"><div class="rail-side"><span class="rail-kicker">${s(t)}</span>`+$(n,{label:t})+`</div><div class="rail-body">${e}</div></div>`}var T=new Set(["green","yellow","red"]),E=`
:host { --light-green: #66bb6a; --light-yellow: #e0b13a; --light-red: #ef6f66; }
:host([data-theme="light"]) { --light-green: #2e7d32; --light-yellow: #9a6e00; --light-red: #b3261e; }
.lt { display: inline-block; width: 12px; height: 12px; border-radius: 50%; flex: none;
  border: 2px solid var(--lt); background: var(--lt); vertical-align: middle; }
.lt-green { --lt: var(--light-green); }
.lt-yellow { --lt: var(--light-yellow); background: linear-gradient(90deg, var(--lt) 50%, transparent 50%); }
.lt-red { --lt: var(--light-red); background: transparent; }
.lt-hint { margin-left: 0; cursor: help; }
/* \u2605 A CLOSED TIP TAKES NO ROOM. hint.js hides a tip with visibility, so a hidden tip still counts toward the page's scroll width;
   a light sits mid-row, and a 280px tip hanging off it made a 400px page scroll sideways. Not displayed until it is asked for. */
.lt-hint .info-hint-tip { display: none; left: 0; right: auto; width: max-content; max-width: min(280px, 55vw); }
.lt-hint:hover .info-hint-tip, .lt-hint:focus .info-hint-tip, .lt-hint:focus-within .info-hint-tip { display: block; }
.lt-hint:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 50%; }
.lt-legend { display: flex; flex-wrap: wrap; gap: 6px 18px; align-items: center; font-size: var(--fs-xs); color: var(--muted); }
.lt-legend > span { display: inline-flex; align-items: center; gap: 6px; }
`;function H(t){let n=String(t&&t.key||"").trim().toLowerCase();return T.has(n)?n:"red"}function u(t){if(!t)return"";let n=H(t),e=String(t.label||""),a=String(t.tip||"").trim(),r=a.split(/\n\s*\n/).map(i=>i.trim()).filter(i=>i!=="").map(i=>`<p>${c(i)}</p>`).join("");return`<span class="info-hint lt-hint" tabindex="0" role="img" aria-label="${s(a||e)}"><span class="lt lt-${n}" aria-hidden="true"></span>`+(r?`<span class="info-hint-tip" aria-hidden="true">${r}</span>`:"")+"</span>"}var b={critical:"--band-critical",weak:"--band-poor",adequate:"--band-fair",strong:"--band-healthy",exemplary:"--band-exemplary"},j=v+k+y+S+E+`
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
`;function p(t,n,e){let a=(Number(t)-n)/(e-n)*100;return Math.max(0,Math.min(100,a))}function C(t){return b[String(t||"").toLowerCase()]||"--border-strong"}function N(t,n,e,a){let r=(Array.isArray(t.rows)?t.rows:[]).filter(l=>l&&l.label),i=`<section class="kp-card"><h3>${s(t.heading||"")}</h3>`;if(r.length>0){i+='<div class="kp-rows">';for(let o of r){let h=o.faded?" kp-faded":"";i+=`<div class="kp-label${h}" title="${s(o.label)}">${s(o.label)}</div>`,i+=`<div class="kp-light${h}">${u(o.light)}</div>`,i+=`<div class="kp-track${h}" title="${s(o.tip||"")}">`,n.q1!=null&&n.q3!=null&&(i+=`<span class="kp-half" style="left:${p(n.q1,e,a)}%;width:${p(n.q3,e,a)-p(n.q1,e,a)}%"></span>`),n.median!=null&&(i+=`<span class="kp-all" style="left:${p(n.median,e,a)}%"></span>`),o.q1!=null&&o.q3!=null&&(i+=`<span class="kp-bar" style="left:${p(o.q1,e,a)}%;width:${Math.max(.5,p(o.q3,e,a)-p(o.q1,e,a))}%"></span>`),o.median!=null&&(i+=`<span class="kp-dot${o.above?"":" is-below"}" style="left:${p(o.median,e,a)}%"></span>`),i+=`<span class="sr-only">${s(o.tip||"")}</span></div>`}let l=[];for(let o=e;o<=a+1e-9;o+=10)l.push(`<span>${s(String(Math.round(o)))}</span>`);i+=`<div class="kp-axis" aria-hidden="true">${l.join("")}</div>`,i+="</div>"}return t.none&&(i+=`<p class="kp-none">${s(t.none)}</p>`),i+="</section>",i}function I(t){let n=(Array.isArray(t.rows)?t.rows:[]).filter(a=>a&&a.label);if(n.length===0&&!t.after)return"";let e='<section class="kp-card kp-bands">';t.heading&&(e+=`<h3>${s(t.heading)}</h3>`),t.lede&&(e+=`<p class="kp-lede">${c(t.lede)}</p>`),e+='<div class="kp-band-key">'+Object.keys(b).map(a=>`<span><i class="kp-chip" style="background:var(${b[a]})"></i>${s(a[0].toUpperCase()+a.slice(1))}</span>`).join("")+"</div>",e+='<div class="kp-brows">';for(let a of n){e+=`<div class="kp-blabel${a.reference?" is-ref":""}" title="${s(a.label)}">${s(a.label)}</div>`,e+=`<div class="kp-light">${u(a.light)}</div>`;let r=(Array.isArray(a.parts)?a.parts:[]).filter(i=>i&&Number(i.count)>0);e+=`<div class="kp-stack" role="img" aria-label="${s(r.map(i=>i.tip||"").join("; "))}">`;for(let i of r)e+=`<span class="kp-seg" style="flex:${Number(i.count)};background:var(${C(i.band)})" title="${s(i.tip||"")}">${s(i.text||"")}</span>`;e+="</div>"}return e+="</div>",t.after&&(e+=`<p class="kp-none">${s(t.after)}</p>`),e+="</section>",e}customElements.define("cai-kind-panels",class extends g{render(t){let n=(this.json("panels",[])||[]).filter(m=>m&&m.heading),e=this.json("reference",{})||{},a=this.json("bands",{})||{},r=this.json("key",{})||{},i=Number(e.lo??0),l=Number(e.hi??100)>i?Number(e.hi??100):i+10,o=(this.getAttribute("kicker")||"").trim(),h=this.getAttribute("lede"),x=this.getAttribute("footnote"),d="";h&&(d+=`<p class="kp-lede">${c(h)}</p>`);let f=[];r.above&&f.push(`<span><span class="kp-dot" style="position:static;margin:0"></span>${s(r.above)}</span>`),r.below&&f.push(`<span><span class="kp-dot is-below" style="position:static;margin:0"></span>${s(r.below)}</span>`),r.half&&f.push(`<span>${s(r.half)}</span>`),r.faded&&f.push(`<span>${s(r.faded)}</span>`),f.length&&(d+=`<div class="kp-key">${f.join("")}</div>`),d+='<div class="kp-wrap">',n.length>0&&(d+=`<div class="kp-panels">${n.map(m=>N(m,e,i,l)).join("")}</div>`),d+=I(a),d+="</div>",x&&(d+=`<p class="kp-foot">${c(x)}</p>`);let w=`<style>${j}</style>`;w+=o?A({kicker:o,tip:this.getAttribute("tip"),content:d}):d,t.innerHTML=w}});
