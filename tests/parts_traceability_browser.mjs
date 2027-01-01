// Started by parts_traceability_integration.py: node parts_traceability_browser.mjs <base-url> <user:password> <vehicle> <repair> <supply> <extra supply> <service without parts>
import { check, runInBrowser } from './parts_browser_harness.mjs';

const [base, credentials, vehicle, repair, supply, extra, plain] = process.argv.slice(2);
await runInBrowser(base, credentials, async ({ evaluate, until, shot, size, open, shown, noOverflow, sleep }) => {
  const state = input => evaluate(`(tab => ({ cost: $('#${input}').val(), rows: $('#' + tab('Table') + ' tbody tr').length,
    count: $('#' + tab('Count')).text(), subtotal: $('#' + tab('SubtotalValue')).text().replace(/\\u00a0/g, ' ') }))(name => 'partsSection' + name + '-${input.startsWith('service') ? 'ServiceRecord' : 'RepairRecord'}')`);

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
});
console.log('Parts traceability browser checks passed');
