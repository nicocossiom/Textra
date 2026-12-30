import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { JSDOM } from 'jsdom';

const script = readFileSync('../Textra.Engine/Resources/diff.js', 'utf8');
function openDiff(html: string) {
  const { window } = new JSDOM(html, { runScripts: 'outside-only', url: 'file:///diff.html?request=42#studio' });
  const messages: string[] = [];
  window.invokeCSharpAction = (message: string) => messages.push(message);
  window.eval(script);
  return { window, latest: () => JSON.parse(messages.at(-1)!) };
}

const empty = openDiff('<img alt="image comparison">');
assert.deepEqual(empty.latest(), { type: 'diffState', request: 42, items: [], count: '' });
empty.window.close();

const { window: page, latest } = openDiff(`
  <script type="application/json" id="diff-words">{"one":"1 change","other":"{0} changes"}</script>
  <div id="diff-bar">
    <span id="count"></span><span class="plus">+4</span><span class="minus">-2</span>
    ${['previous', 'next', 'rendered', 'source', 'only-changes', 'whole-topic'].map(id =>
      `<button id="${id}">${id}</button>`).join('')}
  </div>
  <div id="rendered-view"><p class="added"></p></div>
  <div id="source-view"><p class="change"></p><p class="change"></p></div>`);
assert.equal(page.document.getElementById('diff-bar'), null);
assert.equal(latest().count, '1 change');
assert.equal(latest().added, '+4');
assert.equal(latest().removed, '-2');
page.diffCommand('source');
assert.equal(latest().request, 42);
assert.equal(latest().count, '2 changes');
assert.equal(latest().items[3].pressed, true);
page.close();
