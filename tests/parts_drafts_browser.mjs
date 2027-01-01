// Unsaved dialogs must keep their own parts while other dialogs are used.
// Started by parts_traceability_integration.py: node parts_drafts_browser.mjs <base-url> <user:password> <json>
import { check, runInBrowser } from './parts_browser_harness.mjs';

const [base, credentials, parameters] = process.argv.slice(2);
// vehicle, extra (supply), records: [{ type, id, clean (record without changes), pending (quantity), ... }]
const { vehicle, extra, records } = JSON.parse(parameters);
const dialogs = {
  service: { tab: 'servicerecord-tab', modal: 'serviceRecordModal', show: 'showEditServiceRecordModal', save: 'saveServiceRecordToVehicle', values: 'getAndValidateServiceRecordValues' },
  repair: { tab: 'accident-tab', modal: 'collisionRecordModal', show: 'showEditCollisionRecordModal', save: 'saveCollisionRecordToVehicle', values: 'getAndValidateCollisionRecordValues' },
  upgrade: { tab: 'upgrade-tab', modal: 'upgradeRecordModal', show: 'showEditUpgradeRecordModal', save: 'saveUpgradeRecordToVehicle', values: 'getAndValidateUpgradeRecordValues' },
  gas: { tab: 'gas-tab', modal: 'gasRecordModal', show: 'showEditGasRecordModal', save: 'saveGasRecordToVehicle', values: 'getAndValidateGasRecordValues' },
  plan: { tab: 'plan-tab', modal: 'planRecordModal', show: 'showEditPlanRecordModal', save: 'savePlanRecordToVehicle', values: 'getAndValidatePlanRecordValues' }
};

await runInBrowser(base, credentials, async ({ evaluate, until, open, shown }) => {
  const closed = `!document.querySelector('.modal.show') && !document.querySelector('.modal-backdrop')`;
  const showTab = async type => {
    const { tab, modal } = dialogs[type];
    await evaluate(`document.querySelector('.lubelogger-tab #${tab}').classList.contains('active') || bootstrap.Tab.getOrCreateInstance(document.querySelector('.lubelogger-tab #${tab}')).show()`);
    await until(`$('#${tab}-pane.active #${modal}').length == 1`, `${type} tab`);
  };
  const openRecord = async (type, id) => {
    await showTab(type);
    await evaluate(`${dialogs[type].show}(${id})`);
    await until(shown(dialogs[type].modal), `${type} dialog ${id}`);
  };
  const close = async type => {
    await evaluate(`$('#${dialogs[type].modal} .btn-close').click()`);
    await until(closed, `${type} dialog closed`);
  };
  // exactly what would be sent to the server, plus the unsaved marker
  const values = type => evaluate(`(() => { const v = ${dialogs[type].values}(); return {
    id: v.id, cost: v.cost, notes: v.notes, supplies: v.supplies.map(x => [Number(x.supplyId), x.quantity]), kept: v.requisitionHistory.map(x => Number(x.id)),
    returned: v.deletedRequisitionHistory.map(x => Number(x.id)), files: v.files.map(x => x.name), attachments: v.copySuppliesAttachment,
    unsaved: $('#${dialogs[type].modal} .cached-banner').is(':visible') }; })()`);
  const select = async (type, quantity, expected) => {
    await evaluate(`showSuppliesModal()`);
    await until(shown('inputSuppliesModal'), 'supply store');
    // the selection of this dialog, not the one of the previous dialog
    check(await evaluate(`$('.supply-store-row :checked').toArray().map(x => $(x).closest('.supply-store-row').find('.supplyquantityinput input').val())`), expected, `${type} preselected supplies`);
    await evaluate(`(() => { const row = $(".supply-store-row:has(input[value='${extra}'])"); if (!row.find(':checked').length) row.find('input[type=checkbox]').click();
      row.find('.supplyquantityinput input').val('${quantity}').trigger('change'); $('#inputCopySuppliesAttachments').prop('checked', ${type === 'upgrade'}); selectSupplies(); })()`);
    await until(shown(dialogs[type].modal), `back to ${type} dialog`);
  };

  await open(`/Vehicle/Index?vehicleId=${vehicle}`);
  await until(`typeof showEditGasRecordModal === 'function' && window.bootstrap?.Tab && document.readyState === 'complete'`, 'vehicle page');

  // leave an unsaved dialog of every type
  const expected = {};
  for (const { type, id, clean, pending } of records) {
    await openRecord(type, id);
    check((await values(type)).unsaved, false, `${type} freshly loaded`);
    await evaluate(`$('#${dialogs[type].modal} textarea').first().val('Entwurf ${type}')`);
    await evaluate(`$('#${dialogs[type].modal} .supply-row .btn-danger').first().click()`);
    await select(type, pending, []);
    await evaluate(`uploadedFiles.push({ name: '${type}.pdf', location: '/temp/${type}.pdf', isPending: true })`);
    expected[type] = { ...await values(type), unsaved: true };
    await close(type);
    // another record of the same type neither takes over nor removes the changes
    await openRecord(type, clean);
    const untouched = await values(type);
    check([untouched.supplies, untouched.returned, untouched.files, untouched.unsaved], [[], [], [], false], `${type} without changes`);
    await close(type);
  }
  for (const { type, id, pending, cost, kept, returned } of records) {
    const value = expected[type];
    check([value.id, value.cost, value.notes, value.supplies, value.kept, value.returned, value.files, value.attachments],
      [id, cost, `Entwurf ${type}`, [[extra, pending]], kept, returned, [`${type}.pdf`], type === 'upgrade'], `${type} before switching`);
  }
  // reopen in a different order, repeatedly
  for (const { type, id } of [...[...records].reverse(), records[1], records[3], records[0]]) {
    await openRecord(type, id);
    check(await values(type), expected[type], `${type} reopened`);
    await close(type);
  }
  // further changes start from the restored state
  const [first] = records;
  await openRecord(first.type, first.id);
  await select(first.type, '9', [first.pending]);
  const row = `$('#partsSectionTable-ServiceRecord .pending-part')`;
  check(await evaluate(`${row}.length`), 1, 'one pending row');
  await close(first.type);
  await openRecord(first.type, first.id);
  await evaluate(`${row}.find('.btn-danger').click()`);
  check([(await values(first.type)).supplies, (await values(first.type)).cost], [[], first.costWithoutPending], 'pending part removed after restoring');
  await select(first.type, first.pending, []);
  check(await values(first.type), expected[first.type], 'selected again');
  await close(first.type);

  // leaving through the browser history while supplies are selected
  await openRecord('repair', records[1].id);
  await evaluate(`showSuppliesModal()`);
  await until(shown('inputSuppliesModal'), 'supply store');
  await evaluate(`$('#inputSuppliesModal').modal('hide')`);
  await until(closed, 'supply store closed');
  await openRecord('repair', records[1].id);
  check(await values('repair'), expected.repair, 'repair after closing the supply store');
  // discarding loads the stored record again
  await evaluate(`$('#collisionRecordModal .cached-banner').click()`);
  await until(`getAndValidateCollisionRecordValues().deletedRequisitionHistory.length == 0 && !$('#collisionRecordModal .cached-banner').is(':visible')`, 'discarded');
  await close('repair');
  await openRecord('repair', records[1].id);
  check([(await values('repair')).supplies, (await values('repair')).unsaved], [[], false], 'discarded changes do not return');
  await evaluate(`$('#collisionRecordModal .supply-row .btn-danger').first().click()`);
  await select('repair', records[1].pending, []);
  await evaluate(`$('#collisionRecordNotes').val('Entwurf repair')`);
  await close('repair');

  // save every draft, the integration test verifies the result
  for (const { type, id } of records) {
    await openRecord(type, id);
    await evaluate(`uploadedFiles.length = 0`); // files do not exist on the server
    await evaluate(`${dialogs[type].save}(true)`);
    await until(closed, `${type} saved`);
    await until(`$('#${dialogs[type].tab}-pane #${dialogs[type].modal}').length == 1 && $('#${dialogs[type].modal}Content').children().length == 0`, `${type} reloaded`);
    await openRecord(type, id);
    const saved = await values(type);
    check([saved.supplies, saved.returned, saved.unsaved, saved.kept.length], [[], [], false, records.find(x => x.type === type).kept.length + 1], `${type} after saving`);
    await close(type);
  }
});
console.log('Draft checks passed');
