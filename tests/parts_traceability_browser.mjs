// Started by parts_traceability_integration.py: node parts_traceability_browser.mjs <base-url> <user:password> <vehicle> <repair> <supply> <extra supply> <service without parts>
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';

const [base, credentials, vehicle, repair, supply, extra, plain] = process.argv.slice(2);
const screenshots = process.env.PARTS_TEST_SCREENSHOTS;
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'lubelog-parts-chrome-'));
const chrome = spawn(process.env.PARTS_TEST_CHROMIUM, ['--headless=new', '--no-sandbox', '--disable-gpu',
  '--disable-dev-shm-usage', '--remote-allow-origins=*', '--remote-debugging-port=0',
  `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore' });
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const check = (actual, expected, message) => {
  const [a, e] = [actual, expected].map(x => JSON.stringify(x));
  if (a !== e) throw new Error(`${message}: expected ${e}, got ${a}`);
};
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
  const state = input => evaluate(`(tab => ({ cost: $('#${input}').val(), rows: $('#' + tab('Table') + ' tbody tr').length,
    count: $('#' + tab('Count')).text(), subtotal: $('#' + tab('SubtotalValue')).text().replace(/\\u00a0/g, ' ') }))(name => 'partsSection' + name + '-${input.startsWith('service') ? 'ServiceRecord' : 'RepairRecord'}')`);
  const noOverflow = async (selector, message) => check(await evaluate(`(() => { const e = document.querySelector('${selector}'); return e.scrollWidth <= e.clientWidth + 1; })()`), true, message);

  await command('Page.enable');
  await command('Runtime.enable');
  await command('Network.enable');
  await command('Network.setExtraHTTPHeaders', { headers: { Authorization: `Basic ${Buffer.from(credentials).toString('base64')}` } });
  await size(1280, 900, false);

  // the link of a usage opens the record
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=accident&id=${repair}`);
  await until(shown('collisionRecordModal'), 'repair dialog');
  check(await state('collisionRecordCost'), { cost: '9297', rows: 5, count: '5', subtotal: '8 039,00 Kč' }, 'initial state');
  check(await evaluate(`$('#partsSectionBody-RepairRecord').is(':visible')`), true, 'parts are visible without interaction');
  await shot('repair-desktop');

  // returning a part changes the total by its cost only, closing discards it
  await evaluate(`$('#partsSectionTable-RepairRecord .btn-danger').eq(1).click()`);
  check(await state('collisionRecordCost'), { cost: '8459,00', rows: 4, count: '4', subtotal: '7201,00 Kč' }, 'after returning a part');
  await evaluate(`showEditCollisionRecordModal(${repair}, true)`);
  await until(`$('#partsSectionTable-RepairRecord tbody tr').length == 5`, 'reloaded dialog');
  check((await state('collisionRecordCost')).cost, '9297', 'discarded change');

  // additional supply
  await until(shown('collisionRecordModal'), 'repair dialog again');
  await evaluate(`showSuppliesModal()`);
  await until(shown('inputSuppliesModal'), 'supply store');
  await evaluate(`(() => { const box = $(".supply-store-row input[type=checkbox][value='${extra}']"); box.click();
    box.closest('.supply-store-row').find('input[type=text]').val('1,5').trigger('change').trigger('keyup'); selectSupplies(); })()`);
  check(await state('collisionRecordCost'), { cost: '9347,00', rows: 6, count: '6', subtotal: '8089,00 Kč' }, 'after selecting a supply');
  check(await evaluate(`$('.pending-part-description').text()`), 'Zusatz <b>Teil</b>', 'description is not interpreted as HTML');
  await until(shown('collisionRecordModal'), 'return to dialog');
  await shot('repair-pending');
  await evaluate(`$('.pending-part .btn-danger').click()`);
  check(await state('collisionRecordCost'), { cost: '9297,00', rows: 5, count: '5', subtotal: '8039,00 Kč' }, 'after removing the selection');

  // saving without changes retains everything
  await evaluate(`saveCollisionRecordToVehicle(true)`);
  await until(`!document.querySelector('#collisionRecordModal.show')`, 'saved');
  await until(`$('#accident-tab-pane [data-part-keys]').length == 1`, 'overview');

  // overview: remaining parts can be expanded without opening the record
  check(await evaluate(`$('#accident-tab-pane .parts-list > div').length`), 3, 'parts shown initially');
  await evaluate(`document.querySelector('#accident-tab-pane .parts-list summary').click()`);
  await sleep(300);
  check(await evaluate(`[document.querySelector('#accident-tab-pane .parts-list details').open, !!document.querySelector('#collisionRecordModal.show')]`), [true, false], 'expanded list');
  await shot('overview-desktop');
  for (const [query, hidden] of [['600-000-600', 0], ['999999', 1], ['705708', 0], ['', 0]]) {
    await evaluate(`searchTableRows('accident-tab-pane')`);
    await until(`document.querySelector('#inputSearch')`, 'search dialog');
    await evaluate(`$('#inputSearch').val('${query}'); Swal.clickConfirm()`);
    await until(`!document.querySelector('.swal2-container')`, 'search finished');
    check(await evaluate(`$('#accident-tab-pane tbody tr.override-hide').length`), hidden, `search ${query}`);
  }

  await evaluate(`bootstrap.Tab.getOrCreateInstance(document.querySelector('.lubelogger-tab #servicerecord-tab')).show()`);
  await until(`$('#servicerecord-tab-pane [data-part-keys]').length == 1`, 'service overview');
  // an empty total is populated, an explicit zero is a total like any other
  for (const [initial, expected] of [['', '50,00'], ['0', '50,00'], ['120,5', '170,50']]) {
    await evaluate(`showEditServiceRecordModal(${plain}, true)`);
    await until(shown('serviceRecordModal') + ` && $('#partsSectionCount-ServiceRecord').text() == '0'`, 'service dialog');
    await evaluate(`$('#serviceRecordCost').val('${initial}'); showSuppliesModal()`);
    await until(shown('inputSuppliesModal'), 'supply store');
    await evaluate(`(() => { const box = $(".supply-store-row input[type=checkbox][value='${extra}']"); if (!box.is(':checked')) box.click();
      box.closest('.supply-store-row').find('input[type=text]').val('1,5').trigger('change').trigger('keyup'); selectSupplies(); })()`);
    check((await state('serviceRecordCost')).cost, expected, `total starting with "${initial}"`);
    await until(shown('serviceRecordModal'), 'return to service dialog');
  }
  await evaluate(`$('#serviceRecordModal').modal('hide')`);

  // usage history of a supply
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=supply&id=${supply}`);
  await until(shown('supplyRecordModal'), 'supply dialog');
  check(await evaluate(`[$('#supplyUsageTable tbody tr').length, $('#supplyUsageTable a').attr('href')]`),
    [1, `/Vehicle/Index?vehicleId=${vehicle}&tab=accident&id=${repair}`], 'usage history');
  await shot('supply-desktop');
  await evaluate(`$('#supplyRecordModal').modal('hide')`);
  await until(`!document.querySelector('#supplyRecordModal.show')`, 'closed');
  check(await evaluate(`$('#supply-tab-pane th[data-column=usedin]').is(':visible')`), false, 'additional columns are hidden by default');

  // mobile
  await size(375, 812, true);
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=accident&id=${repair}`);
  await until(shown('collisionRecordModal'), 'mobile repair dialog');
  await noOverflow('#collisionRecordModal .modal-body', 'mobile dialog scrolls horizontally');
  await evaluate(`document.querySelector('#partsSection-RepairRecord').scrollIntoView()`);
  await shot('repair-mobile');
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=supply&id=${supply}`);
  await until(shown('supplyRecordModal'), 'mobile supply dialog');
  await noOverflow('#supplyRecordModal .modal-body', 'mobile supply dialog scrolls horizontally');
  await evaluate(`document.querySelector('#supplyHistorySection').scrollIntoView()`);
  await shot('supply-mobile');
  await evaluate(`$('#supplyRecordModal').modal('hide')`);
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=accident`);
  await until(`$('#accident-tab-pane [data-part-keys]').length == 1`, 'mobile overview');
  await shot('overview-mobile');
  check(errors, [], 'script errors');
  console.log('Parts traceability browser checks passed');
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
