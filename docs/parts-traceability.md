# Parts traceability and usage history

Shows which parts were used in which record, and where each supply ended up. All information is derived from data LubeLogger already stores. There is no database migration, nothing is written to notes, and opening or exporting records never changes inventory or costs.

## Service, repair and upgrade records

The dialogs list assigned parts below the form. Supplies are added and returned to the inventory in the same section.

The total cost of the record follows these rules:

- An empty cost is filled with the cost of the selected parts.
- Otherwise adding or returning parts changes the cost by exactly the cost of those parts. Labour and other expenses are retained. An explicit `0` is treated like any other amount.
- Opening, viewing or saving a record without changing its parts never changes the cost.

The parts subtotal is always shown separately. Fuel records and plans use the same rules, but keep their previous layout.

The overviews have a **Parts** column that can be hidden under *Visible Columns*. If you saved your own column selection before, enable the column there once.

Searching ignores spaces, hyphens, other punctuation and casing in part numbers, e.g. `600000600` finds `600 0006 00`. At least three letters or digits are required. This applies to the vehicle search and to the search within a tab.

### Unsaved changes

Every dialog has its own list of assigned, selected and returned parts. If an existing record is changed and its dialog is closed without saving, or another tab is opened, the input is kept for that record and shown again when it is reopened. Saving or deleting the record discards it.

### Returning parts

The server compares returned parts with the stored record, the list sent by the browser is not trusted:

- Only parts assigned to the stored record can be returned, each entry once and with its stored quantity and cost.
- Every usage has its own id, so that repeating a request never returns another usage with the same quantity and cost. Entries of earlier versions have no id and are not changed. Identical ones are compared by their number: the request is rejected if the dialog was opened before one of them was returned.
- A part whose supply was deleted can not be returned. It remains assigned to the record and the dialog does not offer to return it.
- Newly used quantities must be positive and in stock.
- If any part is rejected, nothing is saved and the inventory is not changed.

Stock, usage history and the record are stored in one database transaction, for LiteDB and PostgreSQL. If the database reports an error, none of them is changed. This also applies to deleting and moving records and to completing plans. Attachments, reminders and automatic odometer records are not part of the transaction, the latter two are only updated after the record was saved.

### Permissions

The same rules apply to using and returning parts and to deleting records, in the web interface and in the API:

- Shop supplies are shared between all users.
- Supplies of the vehicle of the record require the permission for the action itself, e.g. to delete records of this vehicle.
- Supplies of any other vehicle require the permission to edit that vehicle. A record with such a part can not be deleted without it, because its parts would be returned to that inventory.

Deleting a record returns all of its parts. Parts whose supply was deleted are removed together with the record. If several records are deleted at once, every record is handled separately and the first error is reported.

Requests that change the inventory are processed one after another, so that sending the same request twice cannot return parts twice. This applies to a single server process, PostgreSQL additionally locks the affected rows.

The parts of a completed plan belong to the record created from it. They are read-only in the plan, the plan cannot be reopened, and deleting it does not return them.

## Supplies

The supply dialog shows purchase values, remaining stock and every usage with a link to the record. Additional columns (original quantity and cost, total used quantity, last used date and odometer, used in) are available under *Visible Columns* and hidden by default. *Used in* shows the three latest records, all others can be expanded and are found by the search within the tab. The log of all transactions of a supply is collapsed below its usage history.

LubeLogger only stores the remaining quantity and cost of a supply. Original values are therefore:

| Basis | Meaning |
| --- | --- |
| `Recorded` | The supply was never used, its current values are the original ones. |
| `Calculated` | Remaining stock plus all recorded usage. Wrong if the stock was edited or replenished by hand, because such changes are not recorded. |
| `Unknown` | Nothing left and no recorded usage. Values are left empty. |

**Since installation** is the latest odometer reading of the vehicle minus the reading of the record. It does not mean that the part is still installed. It is empty if a reading is missing or if the result would be negative, e.g. after an odometer replacement. Plans are marked as planned and do not count as last usage. Completed plans are not counted in addition to the record created from them.

Usage of shop supplies in vehicles a user has no access to is only shown as a quantity without a record. Descriptions in the log of shop supplies are only visible to the root user.

## CSV exports

New columns are appended after all existing ones. The affected files start with a UTF-8 byte order mark so that Excel detects the encoding. The delimiter is still a comma.

- **Service, repair, upgrade:** `RecordId`, `Parts`, `PartNumbers`, `PartsCost`
- **Supplies:** `SupplyId`, `OriginalQuantity`, `OriginalCost`, `OriginalUnitCost`, `UsedQuantity`, `LastUsageDate`, `LastUsageOdometer`, `UsageDescriptions`, `UsageRecordTypes`, `UsageRecordIds`, `OriginalValuesBasis`
- **Parts usage history** (*Export Parts Usage History*): one row per usage. Amounts are plain numbers in the number format of the server. This file is a report and cannot be imported.

Lists within a column are separated by ` | `.

Excel removes leading zeros when a CSV is opened by double click. Use *Data > From Text/CSV* and set the part number column to *Text* to retain them.

### Importing supplies

Supplies in files with a `SupplyId` column are compared with the existing supplies of the target vehicle. Existing supplies are never changed, and every row that is not imported normally is reported with its row number.

| Situation | Result |
| --- | --- |
| No `SupplyId` | Imported, as before |
| Same id, date, part number, description and supplier | Skipped as duplicate |
| Same details under another id, or same id and only the same part number or description | Conflict, not imported |
| Same id, but an unrelated supply | Imported with a new id |

Importing the same file again never adds supplies that were imported with a new id before, they are reported as conflicts. This no longer applies if the date, part number, description or supplier of the supply was edited in the meantime.

Rows rejected by the database are listed with their row number and counted as failed. The import is then not reported as successful, all other rows are imported.

Clear the `SupplyId` of a row to import it regardless. Service, repair and upgrade imports work as before: additional columns are ignored, no parts are assigned, and importing the same file twice creates the records twice.

## Translations

English, German and Czech labels are included in `wwwroot/defaults`. German and Czech labels from `wwwroot/defaults/translations` are only used for entries that are missing in the installed translation.

## Known limitations

- Deleting a whole vehicle does not return shop supplies used in its records, which is unchanged upstream behavior.
- Only the import of supplies reports rows rejected by the database.
- Entries created before part numbers or suppliers were stored show what is available. The supplier is looked up in the supply if it still exists.
- The remaining cost of a supply is rounded to three decimals with every usage, which is unchanged upstream behavior. Returning parts can leave a remainder below 0.001 per usage.
- Unsaved changes are kept in the browser page only. They are lost when the page is reloaded or left.
- Unsaved input in dialogs for *new* records is not kept, *Add* always opens an empty dialog.

## Tests

```sh
dotnet publish CarCareTracker.csproj -c Release -o /tmp/publish
DOTNET_ROOT=/path/to/dotnet python3 tests/parts_traceability_integration.py /tmp/publish
```

Set `PARTS_TEST_POSTGRES_CONNECTION` to use a disposable PostgreSQL database instead of LiteDB, and `PARTS_TEST_CHROMIUM` to the path of Chromium to include the browser tests.

The PostgreSQL database has to be empty, because `tests/fixtures/legacy_parts.db` is imported into it. It also has to allow connections without a password (`trust`), because the tests add a constraint and triggers to cause database errors. The fixture contains synthetic records written by an earlier version.
