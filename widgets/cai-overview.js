var l=`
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
`;function r(a){return String(a??"").replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;")}var d=`
:host { display: block; color: var(--ink); font: 400 var(--fs-md)/1.5 var(--font-ui); }
* { box-sizing: border-box; }
a { color: var(--accent-ink); text-decoration: none; }
a:hover { text-decoration: underline; }
code { background: var(--surface-2); padding: 1px 5px; border-radius: var(--r-sm); font: 500 var(--fs-xs) var(--font-mono); }
strong { font-weight: 600; }
.sr-only { position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; border: 0; }
`;var c=class extends HTMLElement{#e;connectedCallback(){this.shadowRoot||this.attachShadow({mode:"open"}),this.#t(),this.render(this.shadowRoot),typeof this.liveLoad=="function"&&Promise.resolve(this.liveLoad()).catch(()=>{}),this.#e=new MutationObserver(()=>{let t=this.dataset.theme;this.#t(),this.dataset.theme!==t&&this.render(this.shadowRoot)}),this.#e.observe(document.documentElement,{attributes:!0,attributeFilter:["data-theme"]})}apiBase(){return(this.getAttribute("api-base")||"").trim()}disconnectedCallback(){this.#e?.disconnect()}#t(){let t=document.documentElement.dataset.theme||(matchMedia("(prefers-color-scheme: dark)").matches?"dark":"light");this.dataset.theme=t;let e=(this.getAttribute("brand")||"").trim().toLowerCase();e==="assay"||e==="cai"||e==="watchdog"||e==="assert"?this.dataset.brand=e:delete this.dataset.brand}json(t,e){let i=this.getAttribute(t);if(i==null||i.trim()==="")return e;try{return JSON.parse(i)}catch{return e}}};var h=new Set(["green","yellow","red"]),f=`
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
`;function g(a){let t=String(a&&a.key||"").trim().toLowerCase();return h.has(t)?t:"red"}function m(a){return`<span class="lt lt-${g({key:a})}" aria-hidden="true"></span>`}function p(a){let t=(a||[]).filter(e=>e&&e.text);return t.length===0?"":'<div class="lt-legend">'+t.map(e=>`<span>${m(e.key)}${r(e.text)}</span>`).join("")+"</div>"}var b=l+d+f+`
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
`;customElements.define("cai-overview",class extends c{render(a){let t=(this.json("cards",[])||[]).filter(n=>n&&n.label&&Array.isArray(n.figures)),e=`<style>${b}</style>`;if(t.length>0){e+='<div class="ov-cards">';for(let n of t){let o=n.figures.filter(s=>s&&s.value!=null&&String(s.value)!=="");e+=`<a class="ov-card" href="${r(n.href||"#")}">`,e+=`<span class="ov-label">${r(n.label)}</span><span class="ov-figs">`;for(let s of o)e+=`<span><span class="ov-value">${r(String(s.value))}</span><span class="ov-text">${r(s.text||"")}</span></span>`;e+="</span></a>"}e+="</div>"}let i=p(this.json("legend",[]));if(i){let n=this.getAttribute("legend-heading"),o=this.getAttribute("legend-note");e+='<div class="ov-legend">'+(n?`<span class="ov-legend-heading">${r(n)}</span>`:"")+i+(o?`<span class="ov-legend-note">${r(o)}</span>`:"")+"</div>"}a.innerHTML=e}});
