// <ccl-setup>: the Canine Code Linter's setup builder on ccl.canine.dev. The reader picks where CCL runs and what the repository
// has; the widget shows the files to write and the commands to run, each with a Copy button. Everything it shows comes from the
// setup API (kennel's tools/lint/setup.py, published as files at /api/v1/setup/), the same answers an AI reads, so the page and
// the AI can never tell two stories. It fetches only from its own site and sends nothing anywhere.
// Rendered in the page (no shadow root), so the site's own code blocks and light/dark colours apply.
const CIS = [
  ['github', 'GitHub Actions'],
  ['gitlab', 'GitLab'],
  ['azure', 'Azure Pipelines'],
  ['local', 'My own machine'],
];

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

    const has = el('fieldset', {}, el('legend', { text: 'The repository' }));
    const go = el('input', { type: 'checkbox', name: 'ccl-go' });
    const coverage = el('input', { type: 'checkbox', name: 'ccl-coverage' });
    has.append(el('div', { class: 'ccl-row' },
      el('label', {}, go, 'Has Go code'),
      el('label', {}, coverage, 'Fails a change whose new lines are under 80 % tested')));

    this.out = el('div', { 'aria-live': 'polite' });
    this.status = el('p', { class: 'ccl-status', role: 'status' });
    this.append(where, has, this.out, this.status);
    this.addEventListener('change', () => this.show());
    this.show();
  }

  choice() {
    const ci = this.querySelector('input[name="ccl-ci"]:checked').value;
    const go = this.querySelector('input[name="ccl-go"]').checked;
    const coverage = this.querySelector('input[name="ccl-coverage"]').checked;
    return ci + (go ? '-go' : '') + (coverage ? '-coverage' : '');
  }

  async show() {
    const name = this.choice();
    const url = new URL(name + '.json', this.api);
    let answer;
    try {
      const r = await fetch(url);
      if (!r.ok) throw new Error(String(r.status));
      answer = await r.json();
    } catch {
      this.out.replaceChildren(el('p', {}, 'The recipes could not be loaded here. Every one of them is listed in ',
        el('a', { href: new URL('index.json', this.api).href, text: 'the setup index' }), '.'));
      return;
    }
    if (name !== this.choice()) return; // a later choice is already on its way

    const parts = [];
    for (const f of answer.files) {
      const code = el('code', { text: f.content });
      parts.push(el('div', { class: 'ccl-file' },
        el('div', { class: 'ccl-head' }, el('h3', { text: f.path }), this.copy(f.content, 'Copy ' + f.path)),
        el('p', { class: 'ccl-when' }, 'If it is there already: ', withCode(f.whenExists)),
        el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': f.path }, code)));
    }
    if (answer.commands.length) {
      const text = answer.commands.join('\n');
      parts.push(el('div', { class: 'ccl-file' },
        el('div', { class: 'ccl-head' }, el('h3', { text: 'Run once' }), this.copy(text, 'Copy the commands')),
        el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': 'Commands' }, el('code', { text }))));
    }
    if (answer.fill.length) {
      parts.push(el('p', { class: 'ccl-when', text: 'Fill in:' }),
        el('ul', {}, ...answer.fill.map((x) => el('li', {}, el('code', { text: x.text }), ': ' + x.means))));
    }
    parts.push(el('ul', {}, ...answer.notes.map((n) => el('li', {}, withCode(n)))));
    const ai = 'Set up the Canine Code Linter in this repository, following ' + url.href;
    parts.push(el('div', { class: 'ccl-ai' },
      el('p', {}, el('strong', { text: 'Or let your AI do it.' }), ' Tell it:'),
      el('p', {}, el('code', { text: ai })),
      this.copy(ai, 'Copy the sentence for your AI'),
      el('p', { class: 'ccl-when' }, 'Every choice at once, for tools: ', el('a', { href: new URL('index.json', this.api).href, text: 'index.json' }), '.')));
    this.out.replaceChildren(...parts);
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
