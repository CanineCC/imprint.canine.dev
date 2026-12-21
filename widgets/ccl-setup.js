// <ccl-setup>: the Canine Code Linter's setup builder on ccl.canine.dev. The reader picks where CCL runs, the languages the repository
// has and whether new lines must be tested; the widget shows the image for those languages with its download size (or, on their own
// machine without Docker, the parts for their platform with each part's size and what it needs there), the files to write and the
// commands to run, each with a Copy button. Everything it shows comes from the setup API (kennel's tools/lint/setup.py,
// published as files at /api/v1/setup/), the same answers an AI reads, so the page and the AI can never tell two stories: the sizes
// are measured from the published images, never estimated here. It fetches only from its own site and sends nothing anywhere.
// Rendered in the page (no shadow root), so the site's own code blocks and light/dark colours apply.
const CIS = [
  ['github', 'GitHub Actions'],
  ['gitlab', 'GitLab'],
  ['azure', 'Azure Pipelines'],
  ['local', 'My own machine'],
  ['native', 'My own machine, without Docker'],
];

// CCL without Docker: the platforms its parts are built for (the setup API's local-native-<platform> answers).
const PLATFORMS = [
  ['linux-x64', 'Linux x64'],
  ['linux-arm64', 'Linux arm64'],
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
ccl-setup .ccl-image ul { margin: 6px 0 0; }
ccl-setup [hidden] { display: none; }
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

    this.platform = el('fieldset', { hidden: '' }, el('legend', { text: 'Your machine' }),
      el('p', { class: 'ccl-note', text: 'Linux with the GNU C library (not Alpine) and git. On macOS or Windows, use the image.' }));
    const platforms = el('div', { class: 'ccl-row' });
    PLATFORMS.forEach(([value, label], i) => {
      const input = el('input', { type: 'radio', name: 'ccl-platform', value });
      if (i === 0) input.checked = true;
      platforms.append(el('label', {}, input, label));
    });
    this.platform.append(platforms);

    this.hasNote = el('p', { class: 'ccl-note', text: 'C# is in every image. Pick the rest the repository has; each adds to the download.' });
    const has = el('fieldset', {}, el('legend', { text: 'What the repository has' }), this.hasNote);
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
    this.append(where, this.platform, has, checks, this.out, this.status);
    this.addEventListener('change', () => this.show());
    this.show();
  }

  parts() {
    return [...this.querySelectorAll('input[name="ccl-part"]:checked')].map((i) => i.value);
  }

  choice() {
    let ci = this.querySelector('input[name="ccl-ci"]:checked').value;
    if (ci === 'native') ci = 'local-native-' + this.querySelector('input[name="ccl-platform"]:checked').value;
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
    const native = name.startsWith('local-native-');
    this.platform.hidden = !native;
    this.hasNote.textContent = native
      ? 'C# is always installed. Pick the rest the repository has; each adds to the download.'
      : 'C# is in every image. Pick the rest the repository has; each adds to the download.';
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

    if (native) {
      this.showNative(answer, index, parts === 'core' ? [] : parts.split('-'), url);
      return;
    }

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
    out.push(this.forAi(ai));
    this.out.replaceChildren(...out);
  }

  // CCL without Docker: the parts for the reader's languages on their platform, each with its measured size and what it needs on the
  // machine (index.json, native), and the answer's command with those parts written into it.
  showNative(answer, index, chosen, url) {
    const platform = index.native && index.native.platforms[answer.native.platform];
    if (!platform) {
      this.out.replaceChildren(el('p', {}, 'CCL without Docker is not in the setup index yet. Every answer is listed in ',
        el('a', { href: new URL('index.json', this.api).href, text: 'the setup index' }), '.'));
      return;
    }
    const all = answer.fill.length ? answer.fill[0].text : 'core';
    const parts = ['core', ...chosen];
    const fit = (text) => String(text).split(`parts="${all}"`).join(`parts="${parts.join(' ')}"`);
    const out = [];
    const sized = parts.map((p) => platform.parts[p]);
    const box = el('div', { class: 'ccl-image' }, el('p', {}, `CCL ${index.native.version} for ${platform.title}, the parts `,
      el('code', { text: parts.join(' ') }), '.'));
    if (sized.every((p) => p && p.download)) {
      const total = sized.reduce((sum, p) => sum + p.download, 0);
      const unpacked = sized.reduce((sum, p) => sum + p.unpacked, 0);
      box.append(el('p', {}, `Download: ${mb(total)} (${parts.map((p) => `${p} ${mb(platform.parts[p].download)}`).join(', ')}); `
        + `${mb(unpacked)} on disk.`));
    }
    const needs = parts.filter((p) => platform.parts[p] && platform.parts[p].needs);
    box.append(needs.length
      ? el('div', {}, el('p', { text: 'It also needs on this machine:' }),
        el('ul', {}, ...needs.map((p) => el('li', {}, 'your own ' + platform.parts[p].needs))))
      : el('p', { text: 'Nothing else on this machine besides git.' }));
    out.push(box);
    for (const f of answer.files) {
      out.push(el('div', { class: 'ccl-file' },
        el('div', { class: 'ccl-head' }, el('h3', { text: f.path }), this.copy(f.content, 'Copy ' + f.path)),
        el('p', { class: 'ccl-when' }, 'If it is there already: ', withCode(f.whenExists)),
        el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': f.path }, el('code', { text: f.content }))));
    }
    const text = fit(answer.commands.join('\n'));
    out.push(el('div', { class: 'ccl-file' },
      el('div', { class: 'ccl-head' }, el('h3', { text: 'Run once' }), this.copy(text, 'Copy the commands')),
      el('p', { class: 'ccl-when' }, 'Fetches the parts, checks each against SHA256SUMS before unpacking it into ',
        el('code', { text: `~/.local/share/ccl/${index.native.version}` }), ', and links ', el('code', { text: 'ccl' }), ' into ',
        el('code', { text: '~/.local/bin' }), '.'),
      el('pre', { class: 'ip-code', tabindex: '0', role: 'region', 'aria-label': 'Commands' }, el('code', { text }))));
    const fill = answer.fill.slice(1);
    if (fill.length) {
      out.push(el('p', { class: 'ccl-when', text: 'Fill in:' }),
        el('ul', {}, ...fill.map((x) => el('li', {}, el('code', { text: x.text }), ': ' + x.means))));
    }
    out.push(el('ul', {}, ...answer.notes.map((n) => el('li', {}, withCode(n)))));
    out.push(this.forAi('Set up the Canine Code Linter in this repository, without Docker, following ' + url.href
      + ', with the parts ' + parts.join(' ') + '.'));
    this.out.replaceChildren(...out);
  }

  forAi(ai) {
    return el('div', { class: 'ccl-ai' },
      el('p', {}, el('strong', { text: 'Or let your AI do it.' }), ' Tell it:'),
      el('p', {}, el('code', { text: ai })),
      this.copy(ai, 'Copy the sentence for your AI'),
      el('p', { class: 'ccl-when' }, 'Every choice at once, for tools: ', el('a', { href: new URL('index.json', this.api).href, text: 'index.json' }), '.'));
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
