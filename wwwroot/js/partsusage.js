//Parts assigned to the record that is currently being edited.
var supplyUsageHistory = [];
var deletedSupplyUsageHistory = [];
var assignedPartRows = []; //assigned parts by row index, unaffected by removals
var pendingParts = []; //supplies that are selected but not saved yet
var pendingPartsCost = 0;

//Dialogs remain in the page after they are closed, every element id therefore ends with the type of the record.
function getPartsElement(name) {
    return $(`#partsSection${name}-${GetCaller().tab}`);
}
function initAssignedParts() {
    deletedSupplyUsageHistory = [];
    assignedPartRows = supplyUsageHistory.slice();
    pendingParts = [];
    pendingPartsCost = 0;
}
function getAssignedPartsCost() {
    return supplyUsageHistory.reduce((sum, x) => sum + globalParseFloat(x.cost), 0) + pendingPartsCost;
}
//Changes the total by the difference in parts cost so that labour and other expenses are retained.
//An empty total is populated with the cost of all parts, an explicit zero is treated like any other total.
function adjustCostForParts(costInputId, difference) {
    let costInput = $(`#${costInputId}`);
    let currentValue = (costInput.val() ?? '').trim();
    if (currentValue == '') {
        let partsCost = getAssignedPartsCost();
        if (partsCost > 0) {
            costInput.val(globalFloatToString(partsCost.toFixed(2)));
        }
        return;
    }
    let currentCost = globalParseFloat(currentValue);
    //ignore floating point remainders
    if (isNaN(currentCost) || Math.abs(difference) < 0.000001) {
        return;
    }
    let newCost = currentCost + difference;
    if (newCost < 0 && currentCost >= 0) {
        newCost = 0;
    }
    //do not reduce the precision of the existing total.
    let existingDecimals = (currentCost.toString().split('.')[1] ?? '').length;
    costInput.val(globalFloatToString(newCost.toFixed(Math.min(Math.max(existingDecimals, 2), 10))));
}
function returnAssignedPart(index, sender, costInputId) {
    let part = assignedPartRows[index];
    let historyIndex = supplyUsageHistory.indexOf(part);
    if (historyIndex == -1) {
        return;
    }
    supplyUsageHistory.splice(historyIndex, 1);
    deletedSupplyUsageHistory.push({ id: part.id, usageId: part.usageId, quantity: part.quantity, cost: part.cost });
    $(sender).closest('.supply-row').remove();
    adjustCostForParts(costInputId, -globalParseFloat(part.cost));
    updatePartsSection();
}
//Called whenever the selection in the supply store changes.
function setPendingParts(selection, costInputId) {
    let difference = selection.totalCost - pendingPartsCost;
    pendingParts = selection.details;
    pendingPartsCost = selection.totalCost;
    adjustCostForParts(costInputId, difference);
    let template = getPartsElement('PendingRow')[0];
    if (template == undefined) {
        return; //dialog does not have a parts section
    }
    getPartsElement('Table').find('.pending-part').remove();
    selection.details.forEach(part => {
        let row = $(template.content.firstElementChild.cloneNode(true));
        let cells = row.children('td');
        cells.eq(0).text(part.partNumber);
        row.find('.pending-part-description').text(part.description);
        cells.eq(2).text(part.partSupplier);
        cells.eq(3).text(part.quantity);
        cells.eq(4).text(formatPartsCost(part.unitCost));
        cells.eq(5).text(formatPartsCost(part.cost));
        row.find('button').on('click', () => deselectSupply(part.supplyId));
        getPartsElement('Table').children('tbody').append(row);
    });
    updatePartsSection();
    if (selection.details.length > 0) {
        bootstrap.Collapse.getOrCreateInstance(getPartsElement('Body')[0], { toggle: false }).show();
    }
}
function deselectSupply(supplyId) {
    //the list of supplies is not necessarily loaded.
    $(`.supply-store-row input[type=checkbox][value='${supplyId}']`).prop('checked', false).trigger('change');
    selectedSupplies = selectedSupplies.filter(x => x.supplyId != supplyId);
    let details = pendingParts.filter(x => x.supplyId != supplyId);
    setPendingParts({ details: details, totalCost: details.reduce((sum, x) => sum + x.cost, 0) }, getCostInputId());
}
//Applies the selection of the current dialog after the list of supplies was loaded.
function restoreSupplySelection() {
    $('.supply-store-row input[type=checkbox]:checked').each((index, elem) => {
        if (!selectedSupplies.some(x => x.supplyId == elem.value)) {
            $(elem).prop('checked', false).trigger('change');
        }
    });
    selectedSupplies.forEach(x => {
        let row = $(`.supply-store-row:has(input[type=checkbox][value='${x.supplyId}'])`);
        row.find('.supplyquantityinput input').val(x.quantity);
        row.find('input[type=checkbox]').prop('checked', true).trigger('change');
    });
    $('#inputCopySuppliesAttachments').prop('checked', copySuppliesAttachments);
}
function formatPartsCost(cost) {
    return globalAppendCurrency(globalFloatToString(cost.toFixed(2)));
}
function updatePartsSection() {
    let partCount = getPartsElement('Table').find('tbody tr').length;
    getPartsElement('Count').text(partCount);
    getPartsElement('Empty').toggleClass('d-none', partCount > 0);
    getPartsElement('Subtotal').toggleClass('d-none', partCount == 0);
    getPartsElement('SubtotalValue').text(formatPartsCost(getAssignedPartsCost()));
}
//Part numbers match regardless of spaces, hyphens, other punctuation and casing. Same rules as PartsHelper.NormalizePartNumber.
function normalizePartNumber(input) {
    return input.replace(/[^\p{L}\p{Nd}]/gu, '').toUpperCase();
}
function getRowsByPartNumber(tabName, searchString) {
    let searchKey = normalizePartNumber(searchString);
    if (searchKey.length < 3) {
        return $();
    }
    return $(`#${tabName} table tbody tr td[data-part-keys]`).filter((index, elem) => $(elem).attr('data-part-keys').split('|').some(x => x.includes(searchKey))).parent();
}
function exportPartsUsage() {
    exportVehicleData('PartsUsage', '/Vehicle/ExportPartsUsageToCsv');
}
