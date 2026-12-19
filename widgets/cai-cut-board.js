var u=`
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
`;function a(e){return String(e??"").replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;")}function c(e){if(e==null||e==="")return"";let i=/(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))/g,t="",s=0,n;for(;(n=i.exec(e))!==null;){n.index>s&&(t+=a(e.slice(s,n.index)));let r=n[0];if(r.startsWith("**"))t+=`<strong>${a(r.slice(2,-2))}</strong>`;else if(r.startsWith("`"))t+=`<code>${a(r.slice(1,-1))}</code>`;else{let o=/^\[([^\]]+)\]\(([^)]+)\)$/.exec(r);o?t+=`<a href="${a(o[2])}">${a(o[1])}</a>`:t+=a(r)}s=n.index+r.length}return s<e.length&&(t+=a(e.slice(s))),t}var x=`
:host { display: block; color: var(--ink); font: 400 var(--fs-md)/1.5 var(--font-ui); }
* { box-sizing: border-box; }
a { color: var(--accent-ink); text-decoration: none; }
a:hover { text-decoration: underline; }
code { background: var(--surface-2); padding: 1px 5px; border-radius: var(--r-sm); font: 500 var(--fs-xs) var(--font-mono); }
strong { font-weight: 600; }
.sr-only { position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; border: 0; }
`;var p=class extends HTMLElement{#e;connectedCallback(){this.shadowRoot||this.attachShadow({mode:"open"}),this.#t(),this.render(this.shadowRoot),typeof this.liveLoad=="function"&&Promise.resolve(this.liveLoad()).catch(()=>{}),this.#e=new MutationObserver(()=>{let i=this.dataset.theme;this.#t(),this.dataset.theme!==i&&this.render(this.shadowRoot)}),this.#e.observe(document.documentElement,{attributes:!0,attributeFilter:["data-theme"]})}apiBase(){return(this.getAttribute("api-base")||"").trim()}disconnectedCallback(){this.#e?.disconnect()}#t(){let i=document.documentElement.dataset.theme||(matchMedia("(prefers-color-scheme: dark)").matches?"dark":"light");this.dataset.theme=i;let t=(this.getAttribute("brand")||"").trim().toLowerCase();t==="assay"||t==="cai"||t==="watchdog"||t==="assert"?this.dataset.brand=t:delete this.dataset.brand}json(i,t){let s=this.getAttribute(i);if(s==null||s.trim()==="")return t;try{return JSON.parse(s)}catch{return t}}};var w=`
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
`;function v(e,{right:i=!1,label:t="More information"}={}){let s=e==null?"":String(e).trim();if(s==="")return"";let n=s.split(/\n\s*\n/).map(o=>o.trim()).filter(o=>o!=="").map(o=>`<p>${c(o)}</p>`).join("");return`<span class="${i?"info-hint hint-right":"info-hint"}" tabindex="0" role="note" aria-label="${a(t||"More information")}"><span class="info-hint-dot" aria-hidden="true">i</span><span class="info-hint-tip">${n}</span></span>`}var y=`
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
`;function k({kicker:e,tip:i,content:t}){return`<div class="rail"><div class="rail-side"><span class="rail-kicker">${a(e)}</span>`+v(i,{label:e})+`</div><div class="rail-body">${t}</div></div>`}var E=new Set(["green","yellow","red"]),S=`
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
`;function H(e){let i=String(e&&e.key||"").trim().toLowerCase();return E.has(i)?i:"red"}function $(e){if(!e)return"";let i=H(e),t=String(e.label||""),s=String(e.tip||"").trim(),n=s.split(/\n\s*\n/).map(r=>r.trim()).filter(r=>r!=="").map(r=>`<p>${c(r)}</p>`).join("");return`<span class="info-hint lt-hint" tabindex="0" role="img" aria-label="${a(s||t)}"><span class="lt lt-${i}" aria-hidden="true"></span>`+(n?`<span class="info-hint-tip" aria-hidden="true">${n}</span>`:"")+"</span>"}var N=u+x+w+y+S+`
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
  /* \u2605 EVERY ROW ONE HEIGHT, the header's too, and nothing stretched: a column with fewer rows was stretched to the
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
`;function T(e,i,t){let s=(Number(e)-i)/(t-i)*100;return Math.max(0,Math.min(100,s))}function C(e){return`<div class="cb-h" role="columnheader">${a(e.labelHeading||"")}</div><div class="cb-h" role="columnheader">&nbsp;<span class="sr-only">How sure</span></div><div class="cb-h" role="columnheader">${a(e.medianHeading||"")}</div><div class="cb-h" role="columnheader">${a(e.shareHeading||"")}</div>`}function I(e,i,t,s){let n="",r=a(e.label||""),o=e.href?`<a href="${a(e.href)}">${r}</a>`:r;if(n+=`<div class="cb-label${e.unplaced?" is-unplaced":""}" role="cell" title="${r}">${o}</div>`,n+=`<div class="cb-light" role="cell">${$(e.light)}</div>`,n+=`<div class="cb-strip" role="cell" title="${a(e.medianText||"")}">`,i.reference!=null&&(n+=`<span class="cb-ref" style="left:${T(i.reference,t,s)}%" title="${a(i.referenceText||"")}"></span>`),e.median!=null&&(n+=`<span class="cb-dot" style="left:${T(e.median,t,s)}%"></span>`),n+=`<span class="sr-only">${a(e.medianText||"")}</span></div>`,e.share==null||e.unmeasured)n+=`<div role="cell"><span class="cb-un">${a(e.unmeasured||"")}</span></div>`;else{let h=Math.max(0,Math.min(100,Number(e.share)*100));n+=`<div role="cell"><span class="cb-mini" title="${a(e.shareTip||"")}"><span class="cb-track"><span class="cb-fill" style="width:${h}%"></span></span>${a(e.shareText||"")}<span class="sr-only">, ${a(e.shareTip||"")}</span></span></div>`}return n}customElements.define("cai-cut-board",class extends p{render(e){let i=this.json("board",{})||{},t=(Array.isArray(i.rows)?i.rows:[]).filter(l=>l&&l.label),s=Math.max(1,Math.min(3,parseInt(this.getAttribute("columns")||"1",10)||1)),n=i.axis||{},r=Number(n.lo??0),o=Number(n.hi??100)>r?Number(n.hi??100):r+1,h=(this.getAttribute("kicker")||"").trim(),f=this.getAttribute("lede"),m=Math.ceil(t.length/s),d="";if(f&&(d+=`<p class="cb-lede">${c(f)}</p>`),t.length>0){d+=`<div class="cb-wrap"><div class="cb-cols is-${s}">`;for(let l=0;l<s;l++){let g=t.slice(l*m,(l+1)*m);g.length!==0&&(d+=`<div class="cb-grid" role="table" aria-label="${a(h)}">${C(i)}`+g.map(A=>I(A,n,r,o)).join("")+"</div>")}d+="</div></div>"}let b=`<style>${N}</style>`;b+=h?k({kicker:h,tip:this.getAttribute("tip"),content:d}):d,e.innerHTML=b}});
