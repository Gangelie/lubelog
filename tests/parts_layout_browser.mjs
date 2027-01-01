// Started by parts_traceability_integration.py: node parts_layout_browser.mjs <base-url> <user:password> <vehicle> <supply used five times>
import { check, runInBrowser } from './parts_browser_harness.mjs';

const [base, credentials, vehicle, supply] = process.argv.slice(2);
const DESKTOP = [1366, 1400, 1920];
await runInBrowser(base, credentials, async ({ evaluate, until, shot, size, open, shown, noOverflow, sleep }) => {
  const show = async (tab, rows = 1) => {
    await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=${tab}`);
    await until(`document.readyState == 'complete' && $('#${tab}-tab-pane tbody tr').length >= ${rows}`, `${tab} overview`);
  };
  // cells whose text does not fit
  const truncated = selector => evaluate(`$('${selector}').filter(':visible').toArray().filter(x => x.scrollWidth > x.clientWidth || x.scrollHeight > x.clientHeight + 1).map(x => x.innerText)`);
  const misaligned = tab => evaluate(`$('#${tab}-tab-pane thead th:visible').toArray().filter(x => {
    const cell = $('#${tab}-tab-pane tbody tr').first().children('[data-column="' + x.dataset.column + '"]')[0];
    const [a, b] = [x, cell].map(y => y.getBoundingClientRect());
    return Math.abs(a.left - b.left) > 1 || Math.abs(a.width - b.width) > 1; }).map(x => x.innerText)`);
  const contrast = selector => evaluate(`(() => {
    const parse = value => { const n = value.match(/[\\d.]+/g).map(Number); return value.startsWith('color(') ? [...n.slice(0, 3).map(x => x * 255), n[3] ?? 1] : [...n.slice(0, 3), n[3] ?? 1]; };
    const blend = (top, bottom) => [0, 1, 2].map(i => top[i] * top[3] + bottom[i] * (1 - top[3]));
    const luminance = color => color.map(x => x / 255).map(x => x <= 0.04045 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4).reduce((sum, x, i) => sum + x * [0.2126, 0.7152, 0.0722][i], 0);
    return Math.min(...$('${selector}').filter(':visible').toArray().map(element => {
      const layers = [];
      for (let e = element; e; e = e.parentElement) layers.push(parse(getComputedStyle(e).backgroundColor));
      const background = layers.reverse().reduce((color, layer) => blend(layer, color), [255, 255, 255]);
      const [a, b] = [luminance(blend(parse(getComputedStyle(element).color), background)), luminance(background)];
      return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
    })); })()`);
  const readable = async (selector, message) => {
    for (const theme of ['light', 'dark']) {
      await evaluate(`document.documentElement.setAttribute('data-bs-theme', '${theme}')`);
      await sleep(350); // color transitions
      const ratio = await contrast(selector);
      if (!(ratio >= 4.5 && ratio < 22)) throw new Error(`Contrast of ${message} in ${theme} mode: ${ratio}`);
    }
  };

  // dates are complete and columns aligned in every overview
  for (const tab of ['accident', 'servicerecord', 'upgrade', 'tax', 'odometer', 'gas', 'supply']) {
    await size(1400, 900, false);
    await show(tab);
    for (const width of DESKTOP) {
      await size(width, 900, false);
      const dates = `#${tab}-tab-pane td:is([data-column=date], [data-column=daterefueled])`;
      check(await evaluate(`$('${dates}').filter(':visible').length > 0`), true, `${tab} has dates`);
      check(await truncated(dates), [], `${tab} dates at ${width}px`);
      check(await misaligned(tab), [], `${tab} columns at ${width}px`);
    }
    await size(390, 844, true);
    check(await truncated(`#${tab}-tab-pane td:is([data-column=date], [data-column=daterefueled])`), [], `${tab} dates on mobile`);
    await noOverflow(`#${tab}-tab-pane .vehicleDetailTabContainer`, `${tab} scrolls horizontally on mobile`);
  }

  // long fuel headers wrap, also after the unit was changed
  await show('gas');
  await evaluate(`setUnitHeader($('#gas-tab-pane th[data-column=fueleconomy]'), 'Durchschnittsverbrauch(l/100km)');
    setUnitHeader($('#gas-tab-pane th[data-column=odometer]'), 'Kilometerstand(km)'); $('#gas-tab-pane th[data-column=daterefueled]').text('Datum der Betankung')`);
  for (const width of DESKTOP) {
    await size(width, 900, false);
    check(await truncated('#gas-tab-pane th'), [], `fuel headers at ${width}px`);
    check(await misaligned('gas'), [], `fuel columns at ${width}px`);
  }

  // supply overview with every usage column
  await show('supply');
  const row = `#supply-tab-pane tr[data-rowId="${supply}"]`;
  await evaluate(`['originalquantity', 'originalcost', 'usedquantity', 'lastuseddate', 'lastusedodometer', 'usedin'].forEach(x => $('#supply-tab-pane [data-column=' + x + ']').show())`);
  for (const width of DESKTOP) {
    await size(width, 900, false);
    check(await truncated('#supply-tab-pane :is(th, td:is([data-column=date], [data-column=lastuseddate]))'), [], `supply headers and dates at ${width}px`);
    check(await misaligned('supply'), [], `supply columns at ${width}px`);
    await noOverflow('#supply-tab-pane .vehicleDetailTabContainer', `supply overview at ${width}px`);
  }
  const usedIn = `${row} [data-column=usedin]`;
  check(await evaluate(`[$('${usedIn} .parts-list > div').length, $('${usedIn} details > div').length, $('${usedIn} details').prop('open')]`), [3, 2, false], 'used in');
  for (const [query, hidden] of [['Ölwechsel 1', false], ['Ölwechsel 5', false], ['Ölwechsel 6', true], ['', false]]) {
    await evaluate(`searchTableRows('supply-tab-pane')`);
    await until(`document.querySelector('#inputSearch')`, 'search dialog');
    await evaluate(`$('#inputSearch').val('${query}'); Swal.clickConfirm()`);
    await until(`!document.querySelector('.swal2-container')`, 'search finished');
    check(await evaluate(`$('${row}').hasClass('override-hide')`), hidden, `search ${query}`);
  }
  await readable('#supply-tab-pane .parts-list summary', 'expandable list');
  await evaluate(`document.querySelector('${usedIn} summary').click()`);
  await sleep(300);
  check(await evaluate(`[$('${usedIn} a:visible').length, !!document.querySelector('#supplyRecordModal.show')]`), [5, false], 'expanded list');
  await shot('layout-supply');

  // import messages
  await evaluate(`showBulkImportModal('SupplyRecord')`);
  await until(shown('bulkImportModal'), 'import dialog');
  await evaluate(`showImportResults({ message: 'Importiert', additionalData: [{ success: true, message: 'Neu' }, { success: false, message: 'Konflikt' }] })`);
  await readable('.importValidationError div', 'import messages');

  // usage history is expanded, the transaction log is not
  await open(`/Vehicle/Index?vehicleId=${vehicle}&tab=supply&id=${supply}`);
  await until(shown('supplyRecordModal'), 'supply dialog');
  check(await evaluate(`[$('#supplyUsageTable tbody tr:visible').length, $('#supplyHistorySection details').length, $('#supplyHistorySection details').prop('open')]`), [5, 1, false], 'supply history');
  await readable('#supplyHistorySection .text-body-secondary', 'secondary text');
});
console.log('Parts layout browser checks passed');
