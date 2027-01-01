// Shared by the browser tests of parts traceability, drives Chromium through the DevTools protocol.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
export const check = (actual, expected, message) => {
  const [a, e] = [actual, expected].map(x => JSON.stringify(x));
  if (a !== e) throw new Error(`${message}: expected ${e}, got ${a}`);
};
export async function runInBrowser(base, credentials, test) {
  const screenshots = process.env.PARTS_TEST_SCREENSHOTS;
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'lubelog-parts-chrome-'));
  const chrome = spawn(process.env.PARTS_TEST_CHROMIUM, ['--headless=new', '--no-sandbox', '--disable-gpu',
    '--disable-dev-shm-usage', '--remote-allow-origins=*', '--remote-debugging-port=0',
    `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
  let socket;
  try {
    const portFile = path.join(profile, 'DevToolsActivePort');
    for (let i = 0; i < 200 && !fs.existsSync(portFile); i++) {
      if (chrome.exitCode !== null) throw new Error('Chromium exited before opening DevTools');
      await sleep(100);
    }
    const port = fs.readFileSync(portFile, 'utf8').split('\n')[0];
    const tabs = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
    socket = new WebSocket(tabs.find(tab => tab.type === 'page').webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
      socket.addEventListener('open', resolve, { once: true });
      socket.addEventListener('error', reject, { once: true });
    });
    let nextId = 0;
    const pending = new Map();
    const errors = [];
    socket.addEventListener('message', event => {
      const message = JSON.parse(event.data);
      if (message.method === 'Runtime.exceptionThrown') {
        errors.push(message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text);
      }
      if (!pending.has(message.id)) return;
      const { resolve, reject } = pending.get(message.id);
      pending.delete(message.id);
      if (message.error) reject(new Error(message.error.message));
      else resolve(message.result);
    });
    const command = (method, params = {}) => new Promise((resolve, reject) => {
      const id = ++nextId;
      pending.set(id, { resolve, reject });
      socket.send(JSON.stringify({ id, method, params }));
    });
    const evaluate = async expression => {
      const result = await command('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
      if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
      return result.result.value;
    };
    const until = async (expression, message) => {
      for (let i = 0; i < 150; i++) {
        if (await evaluate(`(() => { try { return !!(${expression}); } catch { return false; } })()`)) return;
        await sleep(100);
      }
      const visible = await evaluate(`[...document.querySelectorAll('.modal.show, .swal2-container')].map(x => x.id + ': ' + x.innerText.slice(0, 300))`);
      throw new Error(`Timeout: ${message}, visible: ${JSON.stringify(visible)}, script errors: ${JSON.stringify(errors)}`);
    };
    const shot = async name => {
      if (!screenshots) return;
      await sleep(400);
      const { data } = await command('Page.captureScreenshot', { format: 'png' });
      fs.writeFileSync(path.join(screenshots, `${name}.png`), Buffer.from(data, 'base64'));
    };
    const size = (width, height, mobile) => command('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile });
    const open = async url => {
      await command('Page.navigate', { url: 'about:blank' });
      await command('Page.navigate', { url: base + url });
    };
    const shown = id => `document.querySelector('#${id}.show') && !bootstrap.Modal.getInstance('#${id}')._isTransitioning`;
    const noOverflow = async (selector, message) => check(await evaluate(`(() => { const e = document.querySelector('${selector}'); return e.scrollWidth <= e.clientWidth + 1; })()`), true, message);

    await command('Page.enable');
    await command('Runtime.enable');
    await command('Network.enable');
    await command('Network.setExtraHTTPHeaders', { headers: { Authorization: `Basic ${Buffer.from(credentials).toString('base64')}` } });
    await size(1280, 900, false);

    await test({ command, evaluate, until, shot, size, open, shown, noOverflow, sleep });
    check(errors, [], 'script errors');
  } finally {
    socket?.close();
    if (chrome.exitCode === null) {
      chrome.kill();
      await new Promise(resolve => chrome.once('exit', resolve));
    }
    try {
      fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    } catch {
      // Chromium might still be writing, the integration test removes the parent directory.
    }
  }
}
