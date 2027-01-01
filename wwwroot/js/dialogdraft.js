//Keeps unsaved changes of record dialogs while other dialogs are used.
//Dialogs share page-wide variables, a draft therefore consists of the content of the dialog and its own copy of these variables.
const draftDialogs = {
    serviceRecordModal: 'getServiceRecordModelData',
    collisionRecordModal: 'getCollisionRecordModelData',
    upgradeRecordModal: 'getUpgradeRecordModelData',
    gasRecordModal: 'getGasRecordModelData',
    planRecordModal: 'getPlanRecordModelData'
};
const draftVariables = ['uploadedFiles', 'getUploaderId', 'recurringReminderRecordId', 'GetCaller', 'selectedSupplies', 'copySuppliesAttachments',
    'supplyUsageHistory', 'deletedSupplyUsageHistory', 'assignedPartRows', 'pendingParts', 'pendingPartsCost'];
var dialogDrafts = {}; //drafts by dialog and record
var supplySelectionActive = false; //dialog is only hidden while supplies are selected

function getDialogContent(modalName) {
    return $(`#${modalName}Content`);
}
function getDraftKey(modalName, recordId, isTemplate) {
    return `${modalName}:${isTemplate ? 'template:' : ''}${recordId}`;
}
//Everything the user can change, used to detect changes regardless of how they were made.
function getDialogFingerprint(modalName) {
    let fields = getDialogContent(modalName).find('input[id], select[id], textarea[id]').not('[type=file]').toArray()
        .map(x => [x.id, x.type == 'checkbox' || x.type == 'radio' ? x.checked : $(x).val()]);
    return JSON.stringify([fields, uploadedFiles, selectedSupplies, deletedSupplyUsageHistory, copySuppliesAttachments, window.recurringReminderRecordId]);
}
//Has to be called after an existing record was loaded into its dialog.
function trackDialogChanges(modalName, recordId, isTemplate) {
    let key = getDraftKey(modalName, recordId, isTemplate);
    delete dialogDrafts[key];
    //stored on the content, tracking ends when it is replaced.
    getDialogContent(modalName).children().first().data('draft', { key: key, fingerprint: getDialogFingerprint(modalName) });
}
//Has to be called when a dialog was saved or its record was deleted.
function discardDialogDraft(modalName) {
    let tracking = getDialogContent(modalName).children().first();
    if (tracking.data('draft') != undefined) {
        delete dialogDrafts[tracking.data('draft').key];
        tracking.removeData('draft');
    }
}
function storeDialogDraft(modalName) {
    let content = getDialogContent(modalName);
    let tracking = content.children().first().data('draft');
    if (tracking == undefined || tracking.fingerprint == getDialogFingerprint(modalName)) {
        return;
    }
    let draft = { variables: {} };
    draftVariables.concat(draftDialogs[modalName]).forEach(x => draft.variables[x] = window[x]);
    content.find('script').remove(); //already executed, must not reset the variables later.
    draft.nodes = content.contents().detach();
    dialogDrafts[tracking.key] = draft;
}
//Has to be called before the content of a tab is removed.
function storeDialogDrafts() {
    supplySelectionActive = false;
    Object.keys(draftDialogs).forEach(x => storeDialogDraft(x));
}
//Returns false if there are no unsaved changes for the record.
function restoreDialogDraft(modalName, recordId, isTemplate) {
    let key = getDraftKey(modalName, recordId, isTemplate);
    let draft = dialogDrafts[key];
    if (draft == undefined) {
        return false;
    }
    delete dialogDrafts[key];
    let content = getDialogContent(modalName);
    content.empty().append(draft.nodes);
    Object.assign(window, draft.variables);
    $('#inputSuppliesModalContent').html(''); //loaded for another dialog
    content.find('.cached-banner').show();
    $(`#${modalName}`).off('shown.bs.modal').on('shown.bs.modal', function () {
        if (getGlobalConfig().useMarkDown && content.find('.markdown-overlay').length == 0) {
            toggleMarkDownOverlay(modalName.replace('Modal', 'Notes'));
        }
    }).modal('show');
    return true;
}
$(document).on('hidden.bs.modal', '.modal', function (e) {
    if (e.target.id == 'inputSuppliesModal' && supplySelectionActive) {
        //supply selection was closed without returning to the dialog.
        storeDialogDrafts();
    } else if (e.target.id in draftDialogs && !supplySelectionActive) {
        storeDialogDraft(e.target.id);
    }
});
