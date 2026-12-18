// <ccl-setup>: the Canine Code Linter's setup builder on ccl.canine.dev. The reader picks where CCL runs, the languages the repository
// has and whether new lines must be tested; the widget shows the image for those languages with its download size, the files to write
// and the commands to run, each with a Copy button. Everything it shows comes from the setup API (kennel's tools/lint/setup.py,
// published as files at /api/v1/setup/), the same answers an AI reads, so the page and the AI can never tell two stories: the sizes
// are measured from the published images, never estimated here. It fetches only from its own site and sends nothing anywhere.
// Rendered in the page (no shadow root), so the site's own code blocks and light/dark colours apply.
const CIS = [
  ['github', 'GitHub Actions'],
  ['gitlab', 'GitLab'],
  ['azure', 'Azure Pipelines'],
  ['local', 'My own machine'],
];

// The parts an image is made of besides C#, in the order of their names in the image's tag (ccl:1-typescript-go).
const PARTS = [
  ['typescript', 'TypeScript or JavaScript'],
  ['go', 'Go'],
  ['python', 'Python'],
  ['java', 'Java'],
  ['pipelines', 'Pipelines and Docker files'],
];

const escape = (text) => text.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
const mb = (bytes) => `${Math.round(bytes / 1e6).toLocaleString('en')} MB`;

const css = `
ccl-setup { display: block; }
ccl-setup fieldset { border: 1px solid var(--border, #ccc); border-radius: var(--ip-radius, 8px); padding: 12px 16px; margin: 0 0 16px; }
ccl-setup legend { font-weight: 600; padding: 0 6px; }
ccl-setup .ccl-row { display: flex; flex-wrap: wrap; gap: 8px 20px; }
ccl-setup label { display: inline-flex; align-items: center; gap: 8px; cursor: pointer; min-height: 24px; }
ccl-setup input { accent-color: var(--accent, currentColor); width: 18px; height: 18px; margin: 0; flex: none; }
ccl-setup ul { margin: 16px 0 0; }
ccl-setup .ccl-file { margin: 20px 0 0; }
ccl-setup .ccl-head { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
ccl-setup .ccl-head h3 { margin: 0; font-family: var(--font-mono, monospace); font-size: var(--fs-md, 1rem); overflow-wrap: anywhere; }
ccl-setup button { font: inherit; font-size: var(--fs-sm, .875rem); min-height: 32px; padding: 4px 14px; border-radius: var(--ip-radius, 8px);
  border: 1px solid var(--border-strong, #999); background: var(--surface, transparent); color: var(--ink, inherit); cursor: pointer; }
ccl-setup button:hover { border-color: var(--accent, currentColor); }
ccl-setup button:focus-visible, ccl-setup input:focus-visible { outline: 2px solid var(--accent, currentColor); outline-offset: 2px; }
ccl-setup .ccl-when { color: var(--ink-soft, inherit); font-size: var(--fs-sm, .875rem); margin: 6px 0 8px; }
ccl-setup pre { margin: 0; }
ccl-setup .ccl-ai { margin: 24px 0 0; padding: 12px 16px; border-left: 3px solid var(--accent, currentColor); background: var(--surface, transparent); }
ccl-setup .ccl-ai code, ccl-setup li code { font-family: var(--font-mono, monospace); overflow-wrap: anywhere; }
ccl-setup .ccl-note { color: var(--ink-soft, inherit); font-size: var(--fs-sm, .875rem); margin: 0 0 8px; }
ccl-setup .ccl-image { margin: 0 0 8px; padding: 12px 16px; border: 1px solid var(--border, #ccc); border-radius: var(--ip-radius, 8px); }
ccl-setup .ccl-image p { margin: 0; }
ccl-setup .ccl-image p + p { margin-top: 6px; }
ccl-setup .ccl-image code { font-family: var(--font-mono, monospace); overflow-wrap: anywhere; }
ccl-setup .ccl-status { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
`;

const el = (tag, attrs = {}, ...children) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (k === 'text') e.textContent = v;
    else e.setAttribute(k, v);
  }
  e.append(...children);
  return e;
};

// `code` spans in the API's notes become <code>; everything else stays text, so nothing in an answer is ever read as markup.
const withCode = (text) => {
  const p = el('span');
  String(text).split('`').forEach((part, i) => p.append(i % 2 ? el('code', { text: part }) : part));
  return p;
};

class CclSetup extends HTMLElement {
  connectedCallback() {
    if (this.built) return;
    this.built = true;
    if (!document.getElementById('ccl-setup-css')) document.head.append(el('style', { id: 'ccl-setup-css', text: css }));
    this.api = new URL(this.getAttribute('api') || '/api/v1/setup/', location.href);
    this.replaceChildren();

    const where = el('fieldset', {}, el('legend', { text: 'Where it runs' }));
    const row = el('div', { class: 'ccl-row' });
    CIS.forEach(([value, label], i) => {
      const input = el('input', { type: 'radio', name: 'ccl-ci', value });
      if (i === 0) input.checked = true;
      row.append(el('label', {}, input, label));
    });
    where.append(row);

    const has = el('fieldset', {}, el('legend', { text: 'What the repository has' }),
      el('p', { class: 'ccl-note', text: 'C# is in every image. Pick the rest the repository has; each adds to the download.' }));
    const langs = el('div', { class: 'ccl-row' });
    PARTS.forEach(([value, label]) => {
      const input = el('input', { type: 'checkbox', name: 'ccl-part', value });
      input.checked = true;
      langs.append(el('label', {}, input, label));
    });
    has.append(langs);

    const checks = el('fieldset', {}, el('legend', { text: 'Tests' }));
    const coverage = el('input', { type: 'checkbox', name: 'ccl-coverage' });
    checks.append(el('div', { class: 'ccl-row' }, el('label', {}, coverage, 'Fails a change whose new lines are under 80 % tested')));

    this.out = el('div', { 'aria-live': 'polite' });
    this.status = el('p', { class: 'ccl-status', role: 'status' });
    this.append(where, has, checks, this.out, this.status);
    this.addEventListener('change', () => this.show());
    this.show();
  }

  parts() {
    return [...this.querySelectorAll('input[name="ccl-part"]:checked')].map((i) => i.value);
  }

  choice() {
    const ci = this.querySelector('input[name="ccl-ci"]:checked').value;
    const go = this.parts().includes('go');
    const coverage = this.querySelector('input[name="ccl-coverage"]').checked;
    return ci + (go ? '-go' : '') + (coverage ? '-coverage' : '') + '/' + (this.parts().join('-') || 'core');
  }

  async load(url) {
    const r = await fetch(url);
    if (!r.ok) throw new Error(String(r.status));
    return r.json();
  }

  async show() {
    const choice = this.choice();
    const [name, parts] = choice.split('/');
    const url = new URL(name + '.json', this.api);
    let answer, index;
    try {
      this.index = this.index || this.load(new URL('index.json', this.api));
      [answer, index] = await Promise.all([this.load(url), this.index]);
    } catch {
      this.index = null;
      this.out.replaceChildren(el('p', {}, 'The recipes could not be loaded here. Every one of them is listed in ',
        el('a', { href: new URL('index.json', this.api).href, text: 'the setup index' }), '.'));
      return;
    }
    if (choice !== this.choice()) return; // a later choice is already on its way

    // The answers name the whole image; the reader's languages pick a smaller one (index.json, images), written in its place.
    const image = index.images && index.images[parts];
    const moving = new RegExp(escape(index.image) + '(?![\\w.-])', 'g');
    const pinned = new RegExp(escape(index.image.replace(/:[^:]*$/, ':' + index.version)) + '(?![\\w.-])', 'g');
    const fit = (text) => (image ? String(text).replace(pinned, image.pinned).replace(moving, image.image) : String(text));

    const out = [];
    if (image) {
      const box = el('div', { class: 'ccl-image' },
        el('p', {}, 'The image: ', el('code', { text: image.image })));
      if (image.download) {
        box.append(el('p', {}, `Download: ${mb(image.download.amd64)} on x86-64, ${mb(image.download.arm64)} on Arm.`));
      }
      out.push(box);
    }
    for (const f of answer.files) {
      const content = fit(f.content);
      out.push(el('div', { class: 'ccl-file' },
        el('div', { class: 'ccl-head' }, el('h3', { text: f.path }), this.copy(content, 'Copy ' + f.path)),
        el('p', { class: 'ccl-when' }, 'If it is there already: ', withCode(f.whenExists)),
        el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': f.path }, el('code', { text: content }))));
    }
    if (answer.commands.length) {
      const text = fit(answer.commands.join('\n'));
      out.push(el('div', { class: 'ccl-file' },
        el('div', { class: 'ccl-head' }, el('h3', { text: 'Run once' }), this.copy(text, 'Copy the commands')),
        el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': 'Commands' }, el('code', { text }))));
    }
    if (answer.fill.length) {
      out.push(el('p', { class: 'ccl-when', text: 'Fill in:' }),
        el('ul', {}, ...answer.fill.map((x) => el('li', {}, el('code', { text: x.text }), ': ' + x.means))));
    }
    out.push(el('ul', {}, ...answer.notes.map((n) => el('li', {}, withCode(fit(n))))));
    const ai = 'Set up the Canine Code Linter in this repository, following ' + url.href
      + (image ? ', with the image ' + image.image : '') + '.';
    out.push(el('div', { class: 'ccl-ai' },
      el('p', {}, el('strong', { text: 'Or let your AI do it.' }), ' Tell it:'),
      el('p', {}, el('code', { text: ai })),
      this.copy(ai, 'Copy the sentence for your AI'),
      el('p', { class: 'ccl-when' }, 'Every choice at once, for tools: ', el('a', { href: new URL('index.json', this.api).href, text: 'index.json' }), '.')));
    this.out.replaceChildren(...out);
  }

  copy(text, label) {
    const b = el('button', { type: 'button', 'aria-label': label, text: 'Copy' });
    b.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(text);
        this.status.textContent = 'Copied.';
        b.textContent = 'Copied';
      } catch {
        this.status.textContent = 'Copying is not allowed here; select the text instead.';
      }
      setTimeout(() => { b.textContent = 'Copy'; }, 2000);
    });
    return b;
  }
}

if (!customElements.get('ccl-setup')) customElements.define('ccl-setup', CclSetup);
