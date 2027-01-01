"""Run against an isolated published app: python3 tests/parts_traceability_integration.py /path/to/publish

Environment:
  DOTNET_ROOT                       directory of the .NET runtime
  PARTS_TEST_POSTGRES_CONNECTION    run against this (disposable!) PostgreSQL database instead of LiteDB
  PARTS_TEST_CHROMIUM               Chromium executable, enables the browser test
  PARTS_TEST_SCREENSHOTS            existing directory for screenshots of the browser test
"""

import base64
import csv
import hashlib
import html
import io
import json
import os
import re
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import time
import threading
import unittest
import urllib.error
import urllib.parse
import urllib.request
from decimal import Decimal
from pathlib import Path

SERVICE, REPAIR, GAS, UPGRADE, SUPPLY, PLAN = 0, 1, 2, 4, 7, 8
KIND = {  # mode: (save action, form prefix, edit action, id parameter, list action, api name)
    SERVICE: ("SaveServiceRecordToVehicleId", "serviceRecord", "GetServiceRecordForEditById", "serviceRecordId", "GetServiceRecordsByVehicleId", "servicerecords"),
    REPAIR: ("SaveCollisionRecordToVehicleId", "collisionRecord", "GetCollisionRecordForEditById", "collisionRecordId", "GetCollisionRecordsByVehicleId", "repairrecords"),
    UPGRADE: ("SaveUpgradeRecordToVehicleId", "upgradeRecord", "GetUpgradeRecordForEditById", "upgradeRecordId", "GetUpgradeRecordsByVehicleId", "upgraderecords"),
    GAS: ("SaveGasRecordToVehicleId", "gasRecord", "GetGasRecordForEditById", "gasRecordId", "GetGasRecordsByVehicleId", "gasrecords"),
    PLAN: ("SavePlanRecordToVehicleId", "planRecord", "GetPlanRecordForEditById", "planRecordId", "GetPlanRecordsByVehicleId", "planrecords"),
}
# written by a version that stored neither ids nor part numbers of supplies
LEGACY_DATABASE = Path(__file__).with_name("fixtures") / "legacy_parts.db"
ACCEPTANCE_PARTS = [  # number, description, supplier, quantity, total cost
    ("600 0006 00", "LuK", "Autodoc", "1", "6774"),
    ("20020383B", "CORTECO", "Autodoc", "1", "838"),
    ("N 10209605", "Schraube", "Skoda", "2", "156"),
    ("N10406204", "Schraube M8", "Skoda", "3", "243"),
    ("705.708", "ELRING", "", "1", "28"),
]
ROOT, ALICE, BOB = "root:secret", "alice:wonder", "bob:builder"


def text(markup):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", markup))).replace("\xa0", " ")


def flatten(value, prefix):
    if isinstance(value, dict):
        return {k: v for key, item in value.items() for k, v in flatten(item, f"{prefix}.{key}").items()}
    if isinstance(value, list):
        return {k: v for i, item in enumerate(value) for k, v in flatten(item, f"{prefix}[{i}]").items()}
    return {prefix: value}


def sql(command):
    """Minimal PostgreSQL client to cause errors in the disposable test database, requires trust authentication."""
    settings = {k.strip().lower(): v for k, v in (x.split("=", 1) for x in os.environ["PARTS_TEST_POSTGRES_CONNECTION"].split(";") if "=" in x)}
    with socket.create_connection((settings["host"], int(settings.get("port", 5432))), timeout=10) as connection, connection.makefile("rb") as source:
        def send(kind, body):
            connection.sendall(kind + struct.pack("!i", len(body) + 4) + body)

        def wait_until_ready():
            error = None
            while True:
                kind, length = source.read(1), struct.unpack("!i", source.read(4))[0]
                body = source.read(length - 4)
                if kind == b"E":
                    error = body.decode(errors="replace")
                if kind == b"E" and b"FATAL" in body or kind == b"R" and body[:4] != bytes(4):
                    raise RuntimeError(error or "Trust authentication is required")
                if kind == b"Z":
                    break
            if error:
                raise RuntimeError(error)
        send(b"", struct.pack("!i", 196608) + f"user\0{settings['username']}\0database\0{settings['database']}\0\0".encode())
        wait_until_ready()
        send(b"Q", command.encode() + b"\0")
        wait_until_ready()


POSTGRES = bool(os.environ.get("PARTS_TEST_POSTGRES_CONNECTION"))
# accepted by the application but rejected by the database: by a constraint in PostgreSQL, LiteDB is limited to 16 MB per record
REJECTED = "rejected by the database" if POSTGRES else "x" * 17_000_000
TABLES = {SERVICE: "servicerecords", REPAIR: "collisionrecords", UPGRADE: "upgraderecords", GAS: "gasrecords", PLAN: "planrecords", SUPPLY: "supplyrecords"}


class PartsTraceability(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # class cleanups also run if the setup fails
        cls.temp = tempfile.TemporaryDirectory(prefix="lubelog-parts-")
        cls.addClassCleanup(cls.temp.cleanup)
        cls.app = Path(cls.temp.name) / "app"
        shutil.copytree(Path(PUBLISH), cls.app)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            cls.base = f"http://127.0.0.1:{listener.getsockname()[1]}"
        if not os.environ.get("PARTS_TEST_POSTGRES_CONNECTION") and LEGACY_DATABASE.exists():
            (cls.app / "data").mkdir(exist_ok=True)
            shutil.copy(LEGACY_DATABASE, cls.app / "data" / "cartracker.db")
        environment = {key: value for key, value in os.environ.items() if key != "POSTGRES_CONNECTION"}
        environment.update({
            "LUBELOGGER_LOCALE_OVERRIDE": "cs-CZ", "EnableAuth": "true", "EnableShopSupplies": "true",
            "EnableCsvImports": "true", "UserLanguage": "de_DE", "UseMPG": "false",
            **{f"VisibleTabs__{i}": str(tab) for i, tab in enumerate((8, 0, 1, 2, 4, 7, 10, 3))},
            "UserNameHash": hashlib.sha256(b"root").hexdigest(), "UserPasswordHash": hashlib.sha256(b"secret").hexdigest()})
        if os.environ.get("PARTS_TEST_POSTGRES_CONNECTION"):
            environment["POSTGRES_CONNECTION"] = os.environ["PARTS_TEST_POSTGRES_CONNECTION"]
        cls.log_path = Path(cls.temp.name) / "server.log"
        cls.environment = environment
        cls.start()
        cls.addClassCleanup(cls.stop)
        cls.prepare()

    @classmethod
    def start(cls):
        cls.log = cls.log_path.open("a")
        cls.process = subprocess.Popen([str(Path(os.environ["DOTNET_ROOT"]) / "dotnet"), "CarCareTracker.dll", "--urls", cls.base],
                                       cwd=cls.app, env=cls.environment, stdout=cls.log, stderr=subprocess.STDOUT)
        for _ in range(120):
            if cls.process.poll() is not None:
                raise RuntimeError("Application exited during startup: " + cls.log_path.read_text())
            try:
                urllib.request.urlopen(cls.base + "/health", timeout=5).read()
                break
            except urllib.error.HTTPError:
                break
            except (urllib.error.URLError, TimeoutError):
                time.sleep(0.25)

    @classmethod
    def prepare(cls):
        if os.environ.get("PARTS_TEST_POSTGRES_CONNECTION"):
            # the application's own migration from LiteDB, has to run before anything else is stored
            (cls.app / "data" / "temp").mkdir(parents=True, exist_ok=True)
            shutil.copy(LEGACY_DATABASE, cls.app / "data" / "temp" / "legacy.db")
            result = cls.get(cls, "/Migration/Import?fileName=temp/legacy.db")
            assert result["success"], result
            sql("".join(f"ALTER TABLE app.{x} ADD CONSTRAINT rejected CHECK (data->>'Notes' IS DISTINCT FROM '{REJECTED}');" for x in TABLES.values()))
        for name, password in (x.split(":") for x in (ALICE, BOB)):
            address = f"{name}@example.invalid"
            cls.get(cls, f"/Admin/GenerateNewToken?emailAddress={address}&autoNotify=false")
            tokens = cls.get(cls, "/Admin/GetTokenPartialView")
            token = re.search(r"[0-9a-fA-F]{8}", text(tokens)).group(0)
            result = cls.post(cls, "/Login/Register", {"userName": name, "password": password, "emailAddress": address, "token": token})
            assert result["success"], (result, tokens)

    @classmethod
    def stop(cls):
        cls.process.terminate()
        try:
            cls.process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            cls.process.kill()
            cls.process.wait(timeout=10)
        cls.log.close()
        time.sleep(0.5)  # Chromium's helper processes exit slightly later

    # --- helpers ---
    def call(self, path, payload=None, content_type=None, user=ROOT, method=None):
        headers = {"Authorization": "Basic " + base64.b64encode(user.encode()).decode()}
        if content_type:
            headers["Content-Type"] = content_type
        request = urllib.request.Request(self.base + path, data=payload, headers=headers, method=method)
        with urllib.request.urlopen(request, timeout=15) as response:
            body = response.read()
            return json.loads(body) if "json" in response.headers.get("Content-Type", "") else body.decode()

    def get(self, path, user=ROOT):
        return self.call(self, path, user=user) if isinstance(self, type) else self.call(path, user=user)

    def post(self, path, data, user=ROOT):
        payload = urllib.parse.urlencode(data).encode()
        args = (path, payload, "application/x-www-form-urlencoded", user)
        return self.call(self, *args) if isinstance(self, type) else self.call(*args)

    def api(self, path, data, method="POST", user=ROOT):
        result = self.call(path, json.dumps(data).encode(), "application/json", user, method)
        self.assertTrue(result["success"], result)
        return result.get("additionalData", {})

    def vehicle(self, plate, user=ROOT, **fields):
        return self.api("/api/vehicles/add", {"year": "2001", "make": "Skoda", "model": "Octavia 1U", "identifier": "LicensePlate",
                                              "licensePlate": plate, "fuelType": "Gasoline", **fields}, user=user)["vehicleId"]

    def supply(self, vehicle, number, description, supplier, quantity, cost, date="01.12.2026"):
        return self.api(f"/api/vehicle/supplyrecords/add?vehicleId={vehicle}", {
            "date": date, "partNumber": number, "description": description, "partSupplier": supplier, "partQuantity": quantity, "cost": cost})["recordId"]

    def supplies(self, vehicle):
        return {int(x["id"]): x for x in self.get(f"/api/vehicle/supplyrecords?vehicleId={vehicle}")}

    def records(self, mode, vehicle):
        return self.get(f"/api/vehicle/{KIND[mode][5]}?vehicleId={vehicle}")

    def save(self, mode, vehicle, description, parts=(), user=ROOT, **fields):
        """parts: (supply id, quantity) pairs. Returns the record id."""
        result = self.try_save(mode, vehicle, description, parts, user, **fields)
        self.assertTrue(result["success"], result)
        return fields.get("id") or max(int(x["id"]) for x in self.records(mode, vehicle))

    def try_save(self, mode, vehicle, description, parts=(), user=ROOT, **fields):
        action, prefix = KIND[mode][:2]
        record = {"id": 0, "vehicleId": vehicle, "date": "30.12.2026", "mileage": 1000, "description": description, "cost": "100", "notes": "",
                  "supplies": [{"supplyId": i, "quantity": q} for i, q in parts], **fields}
        if mode == GAS:
            record.setdefault("gallons", 40)
        if mode == PLAN:
            record = {"dateCreated": record["date"], "importMode": "ServiceRecord", "priority": "Normal", "progress": "Backlog", **record}
        return self.post(f"/Vehicle/{action}", flatten(record, prefix), user)

    def stock(self, vehicle, supply_id):
        supply = self.supplies(vehicle)[supply_id]
        return tuple(float(supply[x].replace(",", ".")) for x in ("partQuantity", "cost"))

    def returned(self, mode, record_id, **changes):
        """First part of a record as it is posted when it is returned."""
        part = self.client_history(mode, record_id)[0]
        return {**{x: part[x] for x in ("id", "usageId", "quantity", "cost")}, **changes}

    def dialog(self, mode, record_id):
        return self.get(f"/Vehicle/{KIND[mode][2]}?{KIND[mode][3]}={record_id}")

    def client_history(self, mode, record_id):
        """Requisition history exactly as the dialog posts it back."""
        return json.loads(re.search(r"var supplyUsageHistory = (\[.*?\]);", self.dialog(mode, record_id)).group(1))

    def supply_dialog(self, supply_id, user=ROOT):
        return self.get(f"/Vehicle/GetSupplyRecordForEditById?supplyRecordId={supply_id}", user)

    def supply_history(self, supply_id):
        """Only the history, the upload control contains random ids."""
        return self.supply_dialog(supply_id).split('id="supplyHistorySection"')[1]

    def export(self, path, user=ROOT, **parameters):
        filename = self.post(path, parameters, user)
        self.assertIsInstance(filename, str, filename)
        raw = (self.app / "data" / filename.lstrip("/")).read_bytes()
        self.assertTrue(raw.startswith(b"\xef\xbb\xbf"), "byte order mark")
        self.assertFalse(raw[3:].startswith(b"\xef\xbb\xbf"))
        return filename.lstrip("/"), list(csv.DictReader(io.StringIO(raw.decode("utf-8-sig"))))

    def export_records(self, mode, vehicle, user=ROOT):
        return self.export(f"/Vehicle/ExportFromVehicleToCsv?vehicleId={vehicle}&mode={mode}", user)

    def export_usage(self, vehicle, user=ROOT, **parameters):
        return self.export(f"/Vehicle/ExportPartsUsageToCsv?vehicleId={vehicle}", user, **parameters)[1]

    def import_csv(self, mode, vehicle, filename):
        return self.post(f"/Vehicle/ImportToVehicleIdFromCsv?vehicleId={vehicle}&mode={mode}&fileName={urllib.parse.quote(filename)}", {})

    def write_csv(self, rows):
        path = self.app / "data" / "temp" / f"test-{time.time_ns()}.csv"
        with path.open("w", newline="", encoding="utf-8") as target:
            writer = csv.DictWriter(target, rows[0].keys())
            writer.writeheader()
            writer.writerows(rows)
        return f"temp/{path.name}"

    def search(self, vehicle, query):
        markup = self.post("/Vehicle/SearchRecords", {"vehicleId": vehicle, "searchQuery": query, "caseSensitive": "false"})
        markup = html.unescape(markup)
        return {(kind, int(i)) for i, kind in re.findall(r"loadGlobalSearchResult\((\d+), '(\w+)'\)", markup)}

    def acceptance(self, plate):
        vehicle = self.vehicle(plate)
        supplies = [self.supply(vehicle, *part) for part in ACCEPTANCE_PARTS]
        repair = self.save(REPAIR, vehicle, "Kupplungstausch", list(zip(supplies, [x[3] for x in ACCEPTANCE_PARTS])), cost="9297", mileage=288430, notes="Notiz")
        return vehicle, supplies, repair

    # --- tests ---
    def test_acceptance(self):
        vehicle, supplies, repair = self.acceptance("ACC-1")
        self.api(f"/api/vehicle/odometerrecords/add?vehicleId={vehicle}", {"date": "31.12.2026", "initialOdometer": "288430", "odometer": "290000"})
        before = (self.records(REPAIR, vehicle), self.supplies(vehicle), self.client_history(REPAIR, repair), [self.supply_history(x) for x in supplies])

        dialog = self.dialog(REPAIR, repair)
        self.assertEqual(5, dialog.count('class="supply-row"'))
        self.assertNotIn("bi-shop", dialog)
        self.assertRegex(dialog, r'id="collisionRecordCost"[^>]*value="9297"')
        self.assertIn('class="collapse show" id="partsSectionBody-RepairRecord"', dialog)
        self.assertIn("8 039,00 Kč", text(dialog))
        for number, description, supplier, _, _ in ACCEPTANCE_PARTS:
            for value in (number, description, supplier):
                self.assertIn(value, text(dialog))

        for query in ("600 0006 00", "600000600", "600-0006-00", "20020383b", "705708", "n10209605", "corteco"):
            self.assertIn(("RepairRecord", repair), self.search(vehicle, query), query)
        self.assertEqual(set(), self.search(vehicle, "999000999"))
        overview = self.get(f"/Vehicle/{KIND[REPAIR][4]}?vehicleId={vehicle}")
        self.assertIn('data-part-keys="600000600|20020383B|N10209605|N10406204|705708"', overview)
        for part in ACCEPTANCE_PARTS:
            self.assertIn(part[0], text(overview))

        _, rows = self.export_records(REPAIR, vehicle)
        self.assertEqual(1, len(rows))
        self.assertEqual(["Date", "Description", "Cost", "Notes", "Odometer", "Tags", "RecordId", "Parts", "PartNumbers", "PartsCost"], list(rows[0]))
        self.assertEqual("600 0006 00 | 20020383B | N 10209605 | N10406204 | 705.708", rows[0]["PartNumbers"])
        self.assertTrue(rows[0]["Parts"].replace("\xa0", " ").startswith("1x LuK 600 0006 00 (6774 Kč) | 1x CORTECO 20020383B (838 Kč) | 2x ".replace("6774", "6 774")), rows[0]["Parts"])
        self.assertEqual("8 039,00 Kč", rows[0]["PartsCost"].replace("\xa0", " "))
        self.assertEqual("9 297,00 Kč", rows[0]["Cost"].replace("\xa0", " "))
        self.assertEqual(("Notiz", str(repair)), (rows[0]["Notes"], rows[0]["RecordId"]))

        for supply, part in zip(supplies, ACCEPTANCE_PARTS):
            history = text(self.supply_dialog(supply))
            for value in ("Kupplungstausch", "30.12.2026", "288430", "1570 km", "Skoda Octavia 1U (#ACC-1)"):
                self.assertIn(value, history)
            self.assertIn(f"/Vehicle/Index?vehicleId={vehicle}&tab=accident&id={repair}", html.unescape(self.supply_dialog(supply)))
            self.assertEqual("0", self.supplies(vehicle)[supply]["partQuantity"].split(",")[0])

        _, rows = self.export_records(SUPPLY, vehicle)
        self.assertEqual(["Date", "PartNumber", "PartSupplier", "PartQuantity", "Description", "Notes", "Cost", "Tags"], list(rows[0])[:8])
        row = next(x for x in rows if x["SupplyId"] == str(supplies[2]))
        self.assertEqual(("2", "156,00 Kč", "78,00 Kč", "2", "30.12.2026", "288430", "Kupplungstausch", "RepairRecord", str(repair), "Calculated"),
                         tuple(row[x] for x in ("OriginalQuantity", "OriginalCost", "OriginalUnitCost", "UsedQuantity", "LastUsageDate", "LastUsageOdometer",
                                                "UsageDescriptions", "UsageRecordTypes", "UsageRecordIds", "OriginalValuesBasis")))

        rows = self.export_usage(vehicle)
        self.assertEqual(5, len(rows))
        self.assertEqual(["VehicleId", "Vehicle", "SupplyId", "PartNumber", "PartDescription", "PartSupplier", "PurchaseDate", "OriginalQuantity", "OriginalCost",
                          "UsedQuantity", "UnitCost", "UsedCost", "UsageDate", "UsageOdometer", "DistanceSinceInstallation", "RecordType", "RecordId",
                          "RecordDescription", "RecordNotes"], list(rows[0])[:19])
        row = next(x for x in rows if x["PartNumber"] == "N10406204")
        self.assertEqual(("01.12.2026", "3", "243", "3", "81", "243", "30.12.2026", "288430", "1570", "RepairRecord", "Kupplungstausch", "Notiz", "km"),
                         tuple(row[x] for x in ("PurchaseDate", "OriginalQuantity", "OriginalCost", "UsedQuantity", "UnitCost", "UsedCost", "UsageDate", "UsageOdometer",
                                                "DistanceSinceInstallation", "RecordType", "RecordDescription", "RecordNotes", "DistanceUnit")))
        self.assertEqual(8039, sum(int(x["UsedCost"]) for x in rows))
        self.assertEqual(5, len(self.export_usage(vehicle, FilterByDateRange="true", StartDate="30.12.2026", EndDate="30.12.2026")))
        self.assertFalse(self.post(f"/Vehicle/ExportPartsUsageToCsv?vehicleId={vehicle}", {"FilterByDateRange": "true", "StartDate": "01.01.2026", "EndDate": "02.01.2026"})["success"])

        # viewing and exporting must not change anything
        self.assertEqual(before, (self.records(REPAIR, vehicle), self.supplies(vehicle), self.client_history(REPAIR, repair), [self.supply_history(x) for x in supplies]))

    def test_partial_usage_returns_and_precision(self):
        vehicle = self.vehicle("PART-1")
        oil = self.supply(vehicle, "0005W30", "Öl", "Castrol", "3", "10")
        service = self.save(SERVICE, vehicle, "Ölwechsel", [(oil, "1")], date="01.06.2026", mileage=1000)
        upgrade = self.save(UPGRADE, vehicle, "Umbau", [(oil, "0,125")], date="01.07.2026", mileage=2000)
        usage = {x["RecordType"]: x for x in self.export_usage(vehicle)}
        self.assertEqual({"ServiceRecord", "UpgradeRecord"}, set(usage))
        self.assertEqual(("0005W30", "3", "10", "Castrol"), tuple(usage["ServiceRecord"][x] for x in ("PartNumber", "OriginalQuantity", "OriginalCost", "PartSupplier")))
        self.assertTrue(usage["ServiceRecord"]["UsedCost"].startswith("3,33333333333333333"), usage["ServiceRecord"]["UsedCost"])
        self.assertEqual("0,125", usage["UpgradeRecord"]["UsedQuantity"])
        self.assertEqual("1000", usage["ServiceRecord"]["DistanceSinceInstallation"])

        # saving the dialogs without changes retains the full precision
        for mode, record, name, date, mileage in ((SERVICE, service, "Ölwechsel", "01.06.2026", 1000), (UPGRADE, upgrade, "Umbau", "01.07.2026", 2000)):
            self.save(mode, vehicle, name, id=record, date=date, mileage=mileage, requisitionHistory=self.client_history(mode, record))
        self.assertEqual(usage, {x["RecordType"]: x for x in self.export_usage(vehicle)})
        self.assertEqual("1,875", self.supplies(vehicle)[oil]["partQuantity"])
        cost = self.supplies(vehicle)[oil]["cost"]
        self.assertRegex(self.supply_dialog(oil), r'id="supplyRecordQuantity"[^>]*value="1,875"')
        shown = re.search(r'id="supplyRecordCost"[^>]*value="([^"]*)"', self.supply_dialog(oil)).group(1)
        self.assertEqual(Decimal(cost.replace(",", ".")), Decimal(shown.replace(",", ".")))

        # saving the supply keeps its log even if the client sends none or a forged one
        for forged in ([], [{"id": 1, "date": "01.01.2020", "description": "forged", "quantity": "99", "cost": "99"}]):
            result = self.post("/Vehicle/SaveSupplyRecordToVehicleId", flatten({
                "id": oil, "vehicleId": vehicle, "date": "01.12.2026", "partNumber": "0005W30", "partSupplier": "Castrol", "description": "Öl",
                "quantity": "1,875", "cost": cost, "requisitionHistory": forged}, "supplyRecord"))
            self.assertTrue(result["success"], result)
        self.assertNotIn("forged", self.supply_dialog(oil))
        self.assertEqual("3", self.export_usage(vehicle)[0]["OriginalQuantity"])

        # returning one part and deleting a record restores the inventory
        self.save(UPGRADE, vehicle, "Umbau", id=upgrade, date="01.07.2026", mileage=2000, deletedRequisitionHistory=[self.returned(UPGRADE, upgrade)])
        self.assertEqual("2", self.supplies(vehicle)[oil]["partQuantity"].rstrip("0").rstrip(","))
        self.assertEqual(1, len(self.export_usage(vehicle)))
        self.assertTrue(self.post("/Vehicle/DeleteServiceRecordById", {"serviceRecordId": service})["success"])
        _, rows = self.export_records(SUPPLY, vehicle)
        self.assertEqual(("3", "0", "10,00 Kč", "", ""), tuple(rows[0][x] for x in ("OriginalQuantity", "UsedQuantity", "OriginalCost", "LastUsageDate", "UsageRecordIds")))
        # the remaining cost is rounded to three decimals with every usage
        self.assertAlmostEqual(10, float(self.supplies(vehicle)[oil]["cost"].replace(",", ".")), delta=0.001)

    def test_plans_are_not_counted_twice(self):
        vehicle = self.vehicle("PLAN-1")
        filters = self.supply(vehicle, "F-1", "Filter", "", "4", "40")
        plan = {"vehicleId": vehicle, "dateCreated": "01.06.2026", "description": "Geplant", "cost": "10", "notes": "", "importMode": "ServiceRecord", "priority": "Normal",
                "progress": "Backlog", "supplies": [{"supplyId": filters, "quantity": "1"}]}
        self.assertTrue(self.post("/Vehicle/SavePlanRecordToVehicleId", flatten(plan, "planRecord"))["success"])
        rows = self.export_usage(vehicle)
        self.assertEqual([("PlanRecord", "", "")], [(x["RecordType"], x["UsageOdometer"], x["DistanceSinceInstallation"]) for x in rows])
        self.assertIn("geplant", self.supply_dialog(filters))
        self.assertEqual("", self.export_records(SUPPLY, vehicle)[1][0]["LastUsageDate"])
        self.assertTrue(self.post("/Vehicle/UpdatePlanRecordProgress", {"planRecordId": rows[0]["RecordId"], "planProgress": "Done", "odometer": 5000})["success"])
        rows = self.export_usage(vehicle)
        self.assertEqual([("ServiceRecord", "5000", "4")], [(x["RecordType"], x["UsageOdometer"], x["OriginalQuantity"]) for x in rows])
        self.assertEqual("1", self.export_records(SUPPLY, vehicle)[1][0]["UsedQuantity"])

        record = int(rows[0]["RecordId"])
        plan = int(self.records(PLAN, vehicle)[0]["id"])

        # the parts belong to the new record: saving, completing or deleting the plan again must not duplicate or return them
        part = self.returned(PLAN, plan)
        self.assertFalse(self.try_save(PLAN, vehicle, "Geplant", id=plan, deletedRequisitionHistory=[part])["success"])
        self.assertFalse(self.try_save(PLAN, vehicle, "Geplant", [(filters, "1")], id=plan)["success"])
        self.save(PLAN, vehicle, "Geplant", id=plan, progress="Backlog")
        self.assertEqual("Done", self.records(PLAN, vehicle)[0]["progress"])
        for progress in ("Done", "Backlog"):
            self.assertFalse(self.post("/Vehicle/UpdatePlanRecordProgress", {"planRecordId": plan, "planProgress": progress})["success"])
        self.assertNotIn("returnAssignedPart(", self.dialog(PLAN, plan))
        with self.assertRaises(urllib.error.HTTPError):
            self.api("/api/vehicle/planrecords/update", {"id": str(plan), "description": "x", "cost": "1", "type": "ServiceRecord", "priority": "Normal", "progress": "Backlog"}, "PUT")
        self.assertTrue(self.call(f"/api/vehicle/planrecords/delete?id={plan}", method="DELETE")["success"])
        self.assertEqual((3, 30), self.stock(vehicle, filters))
        self.save(SERVICE, vehicle, "Geplant", id=record, deletedRequisitionHistory=[part])
        self.assertEqual((4, 40), self.stock(vehicle, filters))

        # templates can't be used to create parts that were never taken from the inventory
        forged = [{"id": filters, "date": "01.01.2026", "description": "x", "quantity": "9", "cost": "90"}]
        template = {"vehicleId": vehicle, "description": "Vorlage", "cost": "1", "importMode": "ServiceRecord", "requisitionHistory": forged}
        self.assertTrue(self.post("/Vehicle/SavePlanRecordTemplateToVehicleId", flatten(template, "planRecord"))["success"])
        template = re.search(r"usePlannerRecordTemplate\((\d+)", self.get(f"/Vehicle/GetPlanRecordTemplatesForVehicleId?vehicleId={vehicle}")).group(1)
        self.assertTrue(self.post(f"/Vehicle/ConvertPlanRecordTemplateToPlanRecord?planRecordTemplateId={template}", {})["success"])
        self.assertEqual([], self.client_history(PLAN, int(self.records(PLAN, vehicle)[0]["id"])))

    def test_returns_are_validated(self):
        vehicle = self.vehicle("RET-1")
        for mode in KIND:
            with self.subTest(mode=mode):
                supply = self.supply(vehicle, f"R-{mode}", "Teil", "", "10", "100")
                other = self.supply(vehicle, f"O-{mode}", "Anderes", "", "10", "100")
                record = self.save(mode, vehicle, "Rückgabe", [(supply, "2"), (supply, "1")])
                second = self.save(mode, vehicle, "Zweiter", [(other, "4")])
                part = self.returned(mode, record)
                before = (self.stock(vehicle, supply), self.stock(vehicle, other), self.client_history(mode, record))
                self.assertEqual(((7, 70), (6, 60)), before[:2])
                rejected = {
                    "part of another record": [self.returned(mode, second)],
                    "wrong supply": [{**part, "id": other}],
                    "higher quantity": [{**part, "quantity": "3"}],
                    "negative quantity": [{**part, "quantity": "-2"}],
                    "wrong cost": [{**part, "cost": "2000"}],
                    "same part twice": [part, part],
                    "valid and invalid": [part, {**part, "id": other}],
                }
                for name, parts in rejected.items():
                    self.assertFalse(self.try_save(mode, vehicle, "Manipuliert", id=record, deletedRequisitionHistory=parts)["success"], name)
                self.assertFalse(self.try_save(mode, vehicle, "Neu", deletedRequisitionHistory=[part])["success"], "return in a new record")
                self.assertFalse(self.try_save(mode, vehicle, "x", id=999999, deletedRequisitionHistory=[part])["success"], "unknown record")
                for name, parts in {"negative": [(supply, "-5")], "zero": [(supply, "0")], "too many": [(supply, "8")], "sum too high": [(supply, "4"), (supply, "4")], "unknown": [(999999, "1")]}.items():
                    self.assertFalse(self.try_save(mode, vehicle, "Manipuliert", parts, id=record)["success"], name)
                # assigned parts can neither be replaced nor dropped without returning them
                self.save(mode, vehicle, "Rückgabe", id=record, requisitionHistory=[{"id": other, "date": "01.01.2026", "description": "x", "quantity": "9", "cost": "9"}])
                self.assertEqual(before, (self.stock(vehicle, supply), self.stock(vehicle, other), self.client_history(mode, record)))

                # simultaneous and repeated requests return the part once
                results = []
                threads = [threading.Thread(target=lambda: results.append(self.try_save(mode, vehicle, "Rückgabe", id=record, deletedRequisitionHistory=[part])["success"])) for _ in range(6)]
                for thread in threads:
                    thread.start()
                for thread in threads:
                    thread.join()
                self.assertEqual([False] * 5 + [True], sorted(results))
                self.assertEqual((9, 90), self.stock(vehicle, supply))
                self.assertEqual(["1"], [x["quantity"] for x in self.client_history(mode, record)])
                # returning and adding at once
                self.save(mode, vehicle, "Rückgabe", [(supply, "3")], id=record, deletedRequisitionHistory=[self.returned(mode, record)])
                self.assertEqual((7, 70), self.stock(vehicle, supply))

    def test_returns_respect_permissions(self):
        secret, own = self.vehicle("RETSEC-1"), self.vehicle("RETOWN-1", user=ALICE)
        shop = self.supply(0, "SHOP-R", "Fett", "", "5", "50")
        private = self.supply(secret, "SEC-R", "Privat", "", "5", "50")
        secret_repair = self.save(REPAIR, secret, "Fremd", [(shop, "1")])
        shared = self.save(SERVICE, own, "Eigen", [(shop, "1")], user=ALICE)
        mixed = self.save(SERVICE, own, "Vom Administrator", [(private, "2")])
        # neither another user's record nor another vehicle's inventory can be changed
        part = self.returned(REPAIR, secret_repair)
        for vehicle in (secret, own):
            self.assertFalse(self.try_save(REPAIR, vehicle, "Fremd", user=ALICE, id=secret_repair, deletedRequisitionHistory=[part])["success"])
        self.assertEqual("Fremd", self.records(REPAIR, secret)[0]["description"])
        private_part = self.returned(SERVICE, mixed)
        self.assertFalse(self.try_save(SERVICE, own, "x", user=ALICE, id=mixed, deletedRequisitionHistory=[private_part])["success"])
        self.assertFalse(self.try_save(SERVICE, own, "x", [(private, "1")], user=ALICE)["success"])
        self.assertEqual((3, 30), self.stock(secret, private))
        # the record itself remains editable and shop supplies are shared
        self.save(SERVICE, own, "Geändert", user=ALICE, id=mixed)
        self.assertEqual([private_part["id"]], [x["id"] for x in self.client_history(SERVICE, mixed)])
        self.save(SERVICE, own, "Eigen", user=ALICE, id=shared, deletedRequisitionHistory=[self.returned(SERVICE, shared)])
        self.assertEqual((4, 40), self.stock(0, shop))
        self.save(SERVICE, own, "Vom Administrator", id=mixed, deletedRequisitionHistory=[private_part])
        self.assertEqual((5, 50), self.stock(secret, private))

    def state(self, vehicle, *supplies):
        """Everything that has to remain unchanged if a request fails."""
        return [{mode: self.records(mode, vehicle) for mode in KIND},
                {mode: [self.client_history(mode, int(x["id"])) for x in self.records(mode, vehicle)] for mode in KIND},
                [self.stock(vehicle, x) for x in supplies], [self.supply_history(x) for x in supplies]]

    def delete(self, mode, record, user=ROOT, api=False):
        """Returns the success and the HTTP status."""
        try:
            if api:
                return self.call(f"/api/vehicle/{KIND[mode][5]}/delete?id={record}", method="DELETE", user=user)["success"], 200
            return self.post(f"/Vehicle/{KIND[mode][2].replace('Get', 'Delete').replace('ForEdit', '')}", {KIND[mode][3]: record}, user)["success"], 200
        except urllib.error.HTTPError as error:
            return json.loads(error.read())["success"], error.code

    def test_failed_record_save_keeps_inventory(self):
        vehicle = self.vehicle("FAIL-1")
        for mode in KIND:
            with self.subTest(mode=mode):
                supply, other = (self.supply(vehicle, f"F{x}-{mode}", "Teil", "", "10", "100") for x in range(2))
                record = self.save(mode, vehicle, "Gespeichert", [(supply, "2")])
                before = self.state(vehicle, supply, other)
                part = self.returned(mode, record)
                self.assertFalse(self.try_save(mode, vehicle, "Neu", [(supply, "1"), (other, "3")], notes=REJECTED)["success"])
                self.assertFalse(self.try_save(mode, vehicle, "Geändert", [(other, "3")], id=record, deletedRequisitionHistory=[part], notes=REJECTED)["success"])
                self.assertEqual(before, self.state(vehicle, supply, other))
                # the same request succeeds as soon as the record can be stored
                self.save(mode, vehicle, "Geändert", [(other, "3")], id=record, deletedRequisitionHistory=[part])
                self.assertEqual(((10, 100), (7, 70)), (self.stock(vehicle, supply), self.stock(vehicle, other)))
        # the API reports records that were not stored
        row = {"date": "30.12.2026", "odometer": "1", "description": "x", "cost": "1", "notes": REJECTED}
        with self.assertRaises(urllib.error.HTTPError) as error:
            self.api(f"/api/vehicle/repairrecords/add?vehicleId={vehicle}", row)
        self.assertEqual(500, error.exception.code)

    @unittest.skipIf(POSTGRES, "Uses the size limit of LiteDB")
    def test_failed_inventory_save_keeps_record(self):
        vehicle = self.vehicle("FAIL-2")
        small, large = (self.supply(vehicle, f"L-{x}", "Teil", "", "10", "100") for x in range(2))
        record = self.save(REPAIR, vehicle, "Voll", [(small, "1"), (large, "1")])

        def fill(size):
            return self.post("/Vehicle/SaveSupplyRecordToVehicleId", flatten({"id": large, "vehicleId": vehicle, "date": "01.12.2026", "partNumber": "L-1", "description": "Teil",
                                                                            "quantity": "9", "cost": "90", "notes": "x" * size}, "supplyRecord"))
        # leave less space in the supply than another entry in its history needs
        low, high = 16_600_000, 16_700_000
        while high - low > 50:
            middle = (low + high) // 2
            try:
                low, high = (middle, high) if fill(middle)["success"] else (low, middle)
            except urllib.error.HTTPError:
                high = middle
        self.assertGreater(low, 16_600_000)
        self.assertTrue(fill(low)["success"])
        before = (self.client_history(REPAIR, record), self.stock(vehicle, small), self.supply_history(small), self.stock(vehicle, large))
        parts = [{x: part[x] for x in ("id", "usageId", "quantity", "cost")} for part in self.client_history(REPAIR, record)]
        self.assertFalse(self.try_save(REPAIR, vehicle, "Voll", id=record, deletedRequisitionHistory=parts)["success"])
        self.assertEqual((False, 200), self.delete(REPAIR, record))
        self.assertEqual((False, 500), self.delete(REPAIR, record, api=True))
        self.assertEqual(before, (self.client_history(REPAIR, record), self.stock(vehicle, small), self.supply_history(small), self.stock(vehicle, large)))
        self.assertTrue(fill(10)["success"])
        self.assertEqual((True, 200), self.delete(REPAIR, record))
        self.assertEqual(((10, 100), (10, 100)), (self.stock(vehicle, small), self.stock(vehicle, large)))

    @unittest.skipUnless(POSTGRES, "Uses triggers")
    def test_any_failed_statement_changes_nothing(self):
        sql("""CREATE TABLE app.rejected (tablename text, operation text);
               CREATE FUNCTION app.reject() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                 IF EXISTS (SELECT 1 FROM app.rejected WHERE tablename = TG_TABLE_NAME AND operation = TG_OP) THEN RAISE EXCEPTION 'rejected by test'; END IF;
                 RETURN NULL; END $$;""" + "".join(f"CREATE TRIGGER reject AFTER INSERT OR UPDATE OR DELETE ON app.{x} FOR EACH ROW EXECUTE FUNCTION app.reject();" for x in TABLES.values()))
        self.addCleanup(sql, "DROP FUNCTION app.reject() CASCADE; DROP TABLE app.rejected;")
        vehicle = self.vehicle("FAIL-3")
        supply, other = (self.supply(vehicle, f"T-{x}", "Teil", "", "100", "1000") for x in range(2))

        def fails(table, operation, action):
            before = self.state(vehicle, supply, other)
            sql(f"INSERT INTO app.rejected VALUES ('{table}', '{operation}')")
            try:
                with self.subTest(table=table, operation=operation):
                    try:
                        self.assertFalse(action()["success"])
                    except urllib.error.HTTPError as error:
                        self.assertEqual(500, error.code)
                    self.assertEqual(before, self.state(vehicle, supply, other))
            finally:
                sql("DELETE FROM app.rejected")

        for mode in KIND:
            record = self.save(mode, vehicle, f"Eintrag {mode}", [(supply, "2"), (other, "1")])
            part = self.returned(mode, record)
            for table, operation in ((TABLES[mode], "UPDATE"), ("supplyrecords", "UPDATE")):
                fails(table, operation, lambda: self.try_save(mode, vehicle, "x", [(other, "3")], id=record, deletedRequisitionHistory=[part]))
                fails(table, operation, lambda: self.try_save(mode, vehicle, "x", [(supply, "3")]))
            fails(TABLES[mode], "INSERT", lambda: self.try_save(mode, vehicle, "x", [(supply, "3")]))
            for table, operation in ((TABLES[mode], "DELETE"), ("supplyrecords", "UPDATE")):
                fails(table, operation, lambda: {"success": self.delete(mode, record)[0]})
                fails(table, operation, lambda: {"success": self.delete(mode, record, api=True)[0]})
        # moving records and completing plans neither loses nor duplicates parts
        repair, plan = (int(self.records(x, vehicle)[0]["id"]) for x in (REPAIR, PLAN))
        for table, operation in (("collisionrecords", "DELETE"), ("upgraderecords", "INSERT"), ("upgraderecords", "UPDATE")):
            fails(table, operation, lambda: self.post("/Vehicle/MoveRecords", {"recordIds[0]": repair, "source": "RepairRecord", "destination": "UpgradeRecord"}))
        for table, operation in (("planrecords", "UPDATE"), ("servicerecords", "INSERT"), ("servicerecords", "UPDATE")):
            fails(table, operation, lambda: self.post("/Vehicle/UpdatePlanRecordProgress", {"planRecordId": plan, "planProgress": "Done", "odometer": 1}))
        self.assertTrue(self.post("/Vehicle/UpdatePlanRecordProgress", {"planRecordId": plan, "planProgress": "Done", "odometer": 1})["success"])
        for mode in KIND:
            for record in self.records(mode, vehicle):
                self.assertEqual((True, 200), self.delete(mode, int(record["id"])))
        self.assertEqual(((100, 1000), (100, 1000)), (self.stock(vehicle, supply), self.stock(vehicle, other)))

    def test_parts_of_deleted_supplies_stay_assigned(self):
        vehicle = self.vehicle("GONE-1")
        for mode in KIND:
            with self.subTest(mode=mode):
                gone, kept = (self.supply(vehicle, f"{x}-{mode}", "Teil", "", "5", "50") for x in ("GONE", "KEPT"))
                record = self.save(mode, vehicle, "Eintrag", [(gone, "2"), (kept, "1")])
                self.assertEqual(2, self.dialog(mode, record).count("returnAssignedPart("))
                self.assertTrue(self.post("/Vehicle/DeleteSupplyRecordById", {"supplyRecordId": gone})["success"])
                before = self.client_history(mode, record)
                parts = [{x: part[x] for x in ("id", "usageId", "quantity", "cost")} for part in before]
                for returned in (parts[:1], parts, parts[::-1]):
                    result = self.try_save(mode, vehicle, "Geändert", id=record, deletedRequisitionHistory=returned)
                    self.assertFalse(result["success"])
                    self.assertIn("Das Teil bleibt diesem Eintrag zugeordnet", result["message"])
                    self.assertEqual((before, (4, 40)), (self.client_history(mode, record), self.stock(vehicle, kept)))
                # the dialog does not offer it, the other part and the record itself can still be changed
                dialog = html.unescape(self.dialog(mode, record))
                self.assertEqual(1, dialog.count("returnAssignedPart("))
                self.assertIn("dieses Teil kann nicht zurückgegeben werden", dialog)
                self.save(mode, vehicle, "Geändert", id=record, deletedRequisitionHistory=parts[1:])
                self.assertEqual((before[:1], (5, 50)), (self.client_history(mode, record), self.stock(vehicle, kept)))
                # deleting the whole record is a deliberate decision
                self.assertEqual((True, 200), self.delete(mode, record, api=mode in (GAS, PLAN)))

    def test_identical_usages(self):
        vehicle = self.vehicle("SAME-1")
        for mode in KIND:
            with self.subTest(mode=mode):
                supply = self.supply(vehicle, f"SAME-{mode}", "Teil", "", "10", "100")
                record = self.save(mode, vehicle, "Doppelt", [(supply, "1"), (supply, "1")])
                first, second = self.client_history(mode, record)
                self.assertEqual({**first, "usageId": ""}, {**second, "usageId": ""})
                self.assertNotEqual(first["usageId"], second["usageId"])
                request = lambda part: self.try_save(mode, vehicle, "Doppelt", id=record, deletedRequisitionHistory=[part])["success"]
                self.assertFalse(request({**second, "usageId": ""}), "ambiguous")
                results = []
                threads = [threading.Thread(target=lambda: results.append(request(second))) for _ in range(4)]
                for thread in threads:
                    thread.start()
                for thread in threads:
                    thread.join()
                self.assertEqual([False] * 3 + [True], sorted(results))
                self.assertFalse(request(second))
                self.assertEqual(([first], (9, 90)), (self.client_history(mode, record), self.stock(vehicle, supply)))
                self.assertTrue(request(first))
                self.assertEqual(([], (10, 100)), (self.client_history(mode, record), self.stock(vehicle, supply)))
        # generated ids are not found by the search
        supply = self.supply(vehicle, "", "Teil", "", "1", "1")
        record = self.save(REPAIR, vehicle, "Suche", [(supply, "1")])
        self.assertEqual(set(), self.search(vehicle, self.client_history(REPAIR, record)[0]["usageId"]))

    def test_identical_usages_of_earlier_versions(self):
        vehicle = self.vehicle("SAME-2")
        records = {}
        for mode in KIND:
            supply = self.supply(vehicle, f"OLD-{mode}", "Teil", "", "10", "100")
            records[mode] = (supply, self.save(mode, vehicle, "Doppelt", [(supply, "1"), (supply, "1")]))
        # earlier versions did not store ids of usages
        if POSTGRES:
            sql("".join(f"""UPDATE app.{x} SET data = regexp_replace(data::text, '"UsageId": "[0-9a-f]+", ', '', 'g')::jsonb WHERE vehicleId = {vehicle};""" for x in TABLES.values()))
        else:
            self.stop()
            for path in (self.app / "data").glob("cartracker*.db"):
                path.write_bytes(path.read_bytes().replace(b"UsageId", b"UsageXX"))
            self.start()
        for mode, (supply, record) in records.items():
            with self.subTest(mode=mode):
                first, second = self.client_history(mode, record)
                self.assertEqual(first, second)
                self.assertEqual("", first["usageId"])
                # what the dialog posts after one of two parts was returned
                request = lambda retained: self.try_save(mode, vehicle, "Doppelt", id=record, requisitionHistory=retained, deletedRequisitionHistory=[first])["success"]
                self.assertTrue(request([second]))
                for _ in range(2):
                    self.assertFalse(request([second]), "repeated request")
                self.assertEqual(([second], (9, 90)), (self.client_history(mode, record), self.stock(vehicle, supply)))
                self.assertTrue(request([]))
                self.assertFalse(request([]))
                self.assertEqual(([], (10, 100)), (self.client_history(mode, record), self.stock(vehicle, supply)))

    def test_deletion_respects_permissions(self):
        secret, own = self.vehicle("DELSEC-1"), self.vehicle("DELOWN-1", user=ALICE)
        shop = self.supply(0, "SHOP-D", "Fett", "", "50", "500")
        for mode, bulk in zip(KIND, ("ServiceRecord", "RepairRecord", "UpgradeRecord", "GasRecord", None)):
            with self.subTest(mode=mode):
                private = self.supply(secret, f"SEC-{mode}", "Privat", "", "5", "50")
                stock = self.stock(0, shop)
                mixed = self.save(mode, own, "Vom Administrator", [(shop, "1"), (private, "2")])
                before = (self.client_history(mode, mixed), self.stock(0, shop), self.stock(secret, private))
                self.assertFalse(self.try_save(mode, own, "x", user=ALICE, id=mixed, deletedRequisitionHistory=[self.client_history(mode, mixed)[1]])["success"])
                self.assertEqual((False, 200), self.delete(mode, mixed, ALICE))
                self.assertEqual((False, 403), self.delete(mode, mixed, ALICE, api=True))
                if bulk:
                    mine = self.save(mode, own, "Eigen", user=ALICE)
                    result = self.post("/Vehicle/DeleteRecords", {"recordIds[0]": mixed, "recordIds[1]": mine, "importMode": bulk}, ALICE)
                    self.assertFalse(result["success"])
                self.assertEqual(before, (self.client_history(mode, mixed), self.stock(0, shop), self.stock(secret, private)))
                self.assertEqual((True, 200), self.delete(mode, mixed))
                self.assertEqual((stock, (5, 50)), (self.stock(0, shop), self.stock(secret, private)))
                # shop supplies are shared
                for api in (False, True):
                    record = self.save(mode, own, "Eigen", [(shop, "3")], user=ALICE)
                    self.assertNotEqual(stock, self.stock(0, shop))
                    self.assertEqual((True, 200), self.delete(mode, record, ALICE, api))
                    self.assertEqual(stock, self.stock(0, shop))

    def test_household_member_with_delete_permission(self):
        own, secret = self.vehicle("HOUSE-1", user=ALICE), self.vehicle("HOUSE-2")
        supply, private = self.supply(own, "H-1", "Teil", "", "5", "50"), self.supply(secret, "H-2", "Privat", "", "5", "50")
        records = [self.save(mode, own, "Eintrag", [(supply, "1")], user=ALICE) for mode in (REPAIR, GAS)]
        mixed = self.save(SERVICE, own, "Gemischt", [(private, "1")])
        self.assertTrue(self.post("/Home/AddUserToHousehold", {"username": "bob"}, ALICE)["success"])
        member = re.search(r"modifyUserHousehold\((\d+)", self.get("/Home/GetHouseholdModal", ALICE)).group(1)
        self.assertTrue(self.post("/Home/ModifyUserHouseholdPermissions", {"userId": member, "permissions[0]": "Delete"}, ALICE))
        # may delete records including their parts, but neither edit them nor change the inventory of other vehicles
        self.assertFalse(self.try_save(REPAIR, own, "x", user=BOB, id=records[0], deletedRequisitionHistory=[self.returned(REPAIR, records[0])])["success"])
        self.assertEqual((False, 200), self.delete(SERVICE, mixed, BOB))
        self.assertEqual((False, 403), self.delete(SERVICE, mixed, BOB, api=True))
        self.assertEqual(((3, 30), (4, 40)), (self.stock(own, supply), self.stock(secret, private)))
        self.assertEqual((True, 200), self.delete(REPAIR, records[0], BOB))
        self.assertEqual((True, 200), self.delete(GAS, records[1], BOB, api=True))
        self.assertEqual((5, 50), self.stock(own, supply))

    def test_legacy_deleted_and_empty(self):
        vehicle = self.vehicle("LEG-1")
        plain = self.save(REPAIR, vehicle, "Ohne Teile")
        old = next(int(x["id"]) for x in self.get("/api/vehicles") if x["licensePlate"] == "LEGACY-1")
        legacy = int(self.records(REPAIR, old)[0]["id"])
        rows = {x["Description"]: x for x in self.export_records(REPAIR, vehicle)[1] + self.export_records(REPAIR, old)[1]}
        self.assertEqual(("", "", ""), tuple(rows["Ohne Teile"][x] for x in ("Parts", "PartNumbers", "PartsCost")))
        self.assertEqual(("1x Alte Pumpe (50 Kč)", ""), (rows["Altbestand"]["Parts"].replace("\xa0", " "), rows["Altbestand"]["PartNumbers"]))
        self.assertIn('class="collapse " id="partsSectionBody-RepairRecord"', self.dialog(REPAIR, plain))
        self.assertNotIn("returnAssignedPart(", self.dialog(REPAIR, legacy))
        # saving and deleting such a record is still possible
        self.save(REPAIR, old, "Altbestand", id=legacy, mileage=0)
        row = self.export_usage(old)[0]
        self.assertEqual([""] * 7 + ["Unknown"], [row[x] for x in ("SupplyId", "PartSupplier", "PurchaseDate", "OriginalQuantity", "OriginalCost", "UsageOdometer", "DistanceSinceInstallation", "OriginalValuesBasis")])

        # the supplier snapshot survives deletion of the supply, everything else is unknown
        pump = self.supply(vehicle, "007", "Pumpe", "Hella", "1", "20")
        repair = self.save(REPAIR, vehicle, "Pumpentausch", [(pump, "1")])
        self.assertTrue(self.post("/Vehicle/DeleteSupplyRecordById", {"supplyRecordId": pump})["success"])
        row = next(x for x in self.export_usage(vehicle) if x["RecordId"] == str(repair))
        self.assertEqual(("007", "Hella", "", "", "20"), tuple(row[x] for x in ("PartNumber", "PartSupplier", "PurchaseDate", "OriginalCost", "UsedCost")))
        self.assertIn("Hella", self.dialog(REPAIR, repair))

        # depleted by hand without any log: unknown instead of zero
        empty = self.supply(vehicle, "X", "Leer", "", "0", "0")
        row = next(x for x in self.export_records(SUPPLY, vehicle)[1] if x["SupplyId"] == str(empty))
        self.assertEqual(("", "", "Unknown"), (row["OriginalQuantity"], row["OriginalCost"], row["OriginalValuesBasis"]))

    def test_duplicate_and_move(self):
        vehicle = self.vehicle("MOVE-1")
        belt = self.supply(vehicle, "B-1", "Riemen", "", "2", "20")
        repair = self.save(REPAIR, vehicle, "Riementausch", [(belt, "1")])
        self.assertTrue(self.post("/Vehicle/DuplicateRecords", {"recordIds[0]": repair, "importMode": "RepairRecord"})["success"])
        self.assertEqual(1, len(self.export_usage(vehicle)))
        fuel = self.save(GAS, vehicle, "", [(belt, "1")])
        self.assertTrue(self.post("/Vehicle/DuplicateRecords", {"recordIds[0]": fuel, "importMode": "GasRecord"})["success"])
        self.assertEqual(2, len(self.export_usage(vehicle)))
        self.assertEqual((True, 200), self.delete(GAS, fuel))
        self.post("/Vehicle/MoveRecords", {"recordIds[0]": repair, "source": "RepairRecord", "destination": "UpgradeRecord"})
        rows = self.export_usage(vehicle)
        self.assertEqual(["UpgradeRecord"], [x["RecordType"] for x in rows])
        self.assertIn(f"tab=upgrade&id={rows[0]['RecordId']}", html.unescape(self.supply_dialog(belt)))

    def test_distance(self):
        corrected = self.vehicle("ODO-1")
        part = self.supply(corrected, "P", "Teil", "", "3", "3")
        self.save(SERVICE, corrected, "Alt", [(part, "1")], date="01.01.2026", mileage=200000)
        self.save(SERVICE, corrected, "Neu", [(part, "1")], date="01.03.2026", mileage=500)
        self.save(SERVICE, corrected, "Ohne", [(part, "1")], date="01.02.2026", mileage=0)
        self.api(f"/api/vehicle/odometerrecords/add?vehicleId={corrected}", {"date": "01.04.2026", "initialOdometer": "500", "odometer": "900"})
        self.assertEqual({"Alt": "", "Neu": "400", "Ohne": ""}, {x["RecordDescription"]: x["DistanceSinceInstallation"] for x in self.export_usage(corrected)})
        self.assertNotRegex(text(self.supply_dialog(part)), r"-\d+ km")
        hours = self.vehicle("ODO-2", useEngineHours="true")
        part = self.supply(hours, "P", "Teil", "", "1", "3")
        self.save(SERVICE, hours, "Stunden", [(part, "1")])
        self.assertEqual("h", self.export_usage(hours)[0]["DistanceUnit"])

    def test_shop_supplies_do_not_leak_other_vehicles(self):
        secret, own = self.vehicle("SECRET-PLATE"), self.vehicle("ALICE-CAR", user=ALICE)
        shop = self.supply(0, "SHOP-1", "Bremsreiniger", "Würth", "10", "100")
        self.save(REPAIR, secret, "GEHEIME Reparatur", [(shop, "4")], notes="GEHEIM")
        self.save(SERVICE, own, "Alices Service", [(shop, "1")], user=ALICE)
        root_view, alice_view = self.supply_dialog(shop), self.supply_dialog(shop, ALICE)
        for value in ("GEHEIME Reparatur", "SECRET-PLATE", "Alices Service"):
            self.assertIn(value, root_view)
        overview = self.get("/Vehicle/GetSupplyRecordsByVehicleId?vehicleId=0", ALICE)
        name, _ = self.export_records(SUPPLY, 0, ALICE)
        supplies_csv = (self.app / "data" / name).read_text(encoding="utf-8-sig")
        usage = self.export_usage(0, ALICE)
        for content in (alice_view, overview, supplies_csv, json.dumps(usage, ensure_ascii=False)):
            self.assertIn("Alices Service", content)
            for value in ("GEHEIM", "SECRET"):
                self.assertNotIn(value, content)
        self.assertEqual([("10", "1", "100")], [(x["OriginalQuantity"], x["UsedQuantity"], x["OriginalCost"]) for x in usage])
        self.assertRegex(text(alice_view), r"Verwendete Menge ohne verfügbaren Eintrag: 4")
        self.assertEqual(2, len([x for x in self.export_usage(0) if x["SupplyId"] == str(shop)]))

        # alice can neither export the vehicle nor take over its supplies
        try:
            denied = self.post(f"/Vehicle/ExportPartsUsageToCsv?vehicleId={secret}", {}, ALICE)
            self.assertFalse(denied["success"])
        except urllib.error.HTTPError as error:
            self.assertEqual(403, error.code)
        private = self.supply(secret, "PRIV", "Privat", "", "5", "5")
        result = self.post("/Vehicle/SaveSupplyRecordToVehicleId", flatten({"id": private, "vehicleId": own, "date": "01.12.2026", "description": "x", "quantity": "1", "cost": "1"}, "supplyRecord"), ALICE)
        self.assertFalse(result["success"])
        self.assertEqual("Privat", self.supplies(secret)[private]["description"])
        # a usage history sent by the client is ignored
        hidden = self.supply(secret, "HID", "Versteckt", "GEHEIM GmbH", "1", "1")
        forged = self.save(REPAIR, own, "Forged", user=ALICE, requisitionHistory=[{"id": hidden, "date": "01.01.2026", "description": "x", "quantity": "1", "cost": "1"}])
        self.assertEqual([], self.client_history(REPAIR, forged))
        self.assertNotIn("GEHEIM", json.dumps(self.export_usage(own, ALICE), ensure_ascii=False))

    def test_import_is_safe(self):
        vehicle, supplies, _ = self.acceptance("IMP-1")
        filename, rows = self.export_records(SUPPLY, vehicle)
        before = self.supplies(vehicle)
        result = self.import_csv(SUPPLY, vehicle, filename)
        self.assertTrue(result["success"], result)
        self.assertEqual(5, len(result["additionalData"]))
        self.assertIn("Importiert: 0, Übersprungen: 5, Konflikte: 0", result["message"])
        self.assertEqual(before, self.supplies(vehicle))

        # same file in another vehicle (ids unknown there): everything is imported once, then reported as conflicts
        other = self.vehicle("IMP-2")
        self.assertEqual("5 Records Imported", self.import_csv(SUPPLY, other, filename)["message"])
        self.assertIn("Importiert: 0, Übersprungen: 0, Konflikte: 5", self.import_csv(SUPPLY, other, filename)["message"])
        self.assertEqual(5, len(self.supplies(other)))

        edited, collision, added = (dict(rows[0]) for _ in range(3))
        edited["Description"] = "LuK RepSet"  # same id and part number: might be the same supply
        collision.update(SupplyId=str(supplies[0]), PartNumber="ZZ-9", Description="Wischer", PartQuantity="2", Cost="5")  # id of another installation
        added.update(SupplyId="", PartQuantity="1")  # cleared on purpose
        result = self.import_csv(SUPPLY, vehicle, self.write_csv([edited, collision, added]))
        self.assertIn("Importiert: 2, Übersprungen: 0, Konflikte: 1", result["message"])
        self.assertEqual([False, True], [x["success"] for x in result["additionalData"]])
        after = self.supplies(vehicle)
        self.assertEqual(before, {key: value for key, value in after.items() if key in before})
        self.assertEqual(7, len(after))

        # files without SupplyId behave like before
        legacy = self.write_csv([{"Date": "01.12.2026", "PartNumber": "600 0006 00", "PartSupplier": "Autodoc", "PartQuantity": "1", "Description": "LuK", "Cost": "6774"}])
        self.assertEqual("1 Records Imported", self.import_csv(SUPPLY, vehicle, legacy)["message"])

        # repairs: additional columns are ignored, neither parts nor inventory are touched
        filename, _ = self.export_records(REPAIR, vehicle)
        inventory = self.supplies(vehicle)
        self.assertEqual("1 Records Imported", self.import_csv(REPAIR, other, filename)["message"])
        imported = self.export_records(REPAIR, other)[1]
        self.assertEqual([("Kupplungstausch", "", "9 297,00 Kč", "288430")], [(x["Description"], x["Parts"], x["Cost"].replace("\xa0", " "), x["Odometer"]) for x in imported])
        self.assertEqual(inventory, self.supplies(vehicle))
        self.assertEqual(5, len(self.supplies(other)))

        # the usage export is a report and is rejected as an import
        usage, _ = self.export(f"/Vehicle/ExportPartsUsageToCsv?vehicleId={vehicle}")
        for mode in (SUPPLY, REPAIR, SERVICE, UPGRADE):
            self.assertFalse(self.import_csv(mode, other, usage)["success"])
        self.assertEqual(5, len(self.supplies(other)))

    def test_repeated_import_with_reassigned_id(self):
        # the original ids belong to unrelated supplies of the target vehicle
        vehicle = self.vehicle("IMP-3")
        unrelated = [self.supply(vehicle, f"UN-{x}", f"Fremdteil {x}", "Extra", "7", "70") for x in range(2)]
        columns = self.export_records(SUPPLY, vehicle)[1]
        rows = [{**columns[index], "SupplyId": str(unrelated[index]), "PartNumber": number, "Description": description, "PartSupplier": "Autodoc",
                 "PartQuantity": "5", "Cost": "100"} for index, (number, description) in enumerate((("600 0006 00", "Kupplungssatz"), ("", "Unterlegscheibe")))]
        filename = self.write_csv(rows)
        result = self.import_csv(SUPPLY, vehicle, filename)
        self.assertIn("Importiert: 2, Übersprungen: 0, Konflikte: 0", result["message"])
        self.assertTrue(all(x["success"] and "Mit neuer ID importiert" in x["message"] for x in result["additionalData"]), result)
        added = set(self.supplies(vehicle)) - set(unrelated)
        self.assertEqual(2, len(added))

        def repeat(name):
            before = self.supplies(vehicle)
            result = self.import_csv(SUPPLY, vehicle, name)
            self.assertIn("Importiert: 0, Übersprungen: 0, Konflikte: 2", result["message"])
            self.assertEqual([False, False], [x["success"] for x in result["additionalData"]])
            self.assertTrue(all("Konflikt" in x["message"] for x in result["additionalData"]), result)
            self.assertEqual(before, self.supplies(vehicle))

        repeat(filename)
        repeat(filename)
        # using a part changes its remaining quantity and cost, it is still the same supply
        used = next(i for i, x in self.supplies(vehicle).items() if x["partNumber"] == "600 0006 00")
        self.save(REPAIR, vehicle, "Kupplung", [(used, "5")])
        self.assertEqual((0, 0), self.stock(vehicle, used))
        repeat(filename)
        # the same file uploaded again with rows in another order
        repeat(self.write_csv(rows[::-1]))
        for supply in unrelated:
            self.assertEqual((7, 70), self.stock(vehicle, supply))

    def test_failed_import_is_reported(self):
        vehicle = self.vehicle("IMP-4")
        existing = self.supply(vehicle, "UN-1", "Fremdteil", "", "1", "1")
        rows = [{"SupplyId": supply, "Date": "01.12.2026", "PartNumber": number, "PartSupplier": "", "PartQuantity": "1", "Description": f"Import {number}", "Cost": "5", "Notes": notes}
                for supply, number, notes in (("", "A-1", ""), (str(existing), "B-2", REJECTED), ("", "C-3", ""), ("", "D-4", REJECTED))]
        result = self.import_csv(SUPPLY, vehicle, self.write_csv(rows))
        self.assertFalse(result["success"], result["message"])
        self.assertEqual("Importiert: 2, Übersprungen: 0, Konflikte: 0, Fehlgeschlagen: 2", result["message"])
        self.assertEqual([(False, "Zeile 3 (Import B-2)"), (False, "Zeile 5 (Import D-4)")], [(x["success"], x["message"].split(":")[0]) for x in result["additionalData"]])
        self.assertTrue(all("konnte nicht gespeichert werden" in x["message"] for x in result["additionalData"]))
        self.assertEqual(["A-1", "C-3", "UN-1"], sorted(x["partNumber"] for x in self.supplies(vehicle).values()))
        # files without ids report failures as well
        result = self.import_csv(SUPPLY, vehicle, self.write_csv([{k: v for k, v in rows[1].items() if k != "SupplyId"}]))
        self.assertEqual((False, "Importiert: 0, Übersprungen: 0, Konflikte: 0, Fehlgeschlagen: 1"), (result["success"], result["message"]))
        self.assertEqual(3, len(self.supplies(vehicle)))

    def test_api_and_translations(self):
        vehicle, supplies, repair = self.acceptance("API-1")
        self.assertEqual({"vehicleId", "id", "date", "odometer", "description", "notes", "cost", "tags", "extraFields", "files"}, set(self.records(REPAIR, vehicle)[0]))
        self.assertEqual({"vehicleId", "id", "date", "partNumber", "partSupplier", "partQuantity", "description", "cost", "notes", "tags", "extraFields", "files"},
                         set(next(iter(self.supplies(vehicle).values()))))
        markup = html.unescape(self.dialog(REPAIR, repair))  # root uses de_DE without an installed translation
        for label in ("Ersatzteile <span", "Ersatzteilkosten", ">Menge</th>", ">Gesamtpreis</th>"):
            self.assertIn(label, markup)
        self.assertIn(">Buchungsverlauf</summary>", html.unescape(self.supply_dialog(supplies[0])))
        defaults = self.app / "wwwroot" / "defaults"
        english, german, czech = (json.loads((defaults / x).read_text(encoding="utf-8")) for x in ("en_US.json", "translations/de.json", "translations/cs.json"))
        self.assertEqual(set(german), set(czech))
        self.assertEqual(set(), set(german) - set(english))

    @unittest.skipUnless(os.environ.get("PARTS_TEST_CHROMIUM") and shutil.which("node"), "Chromium not configured")
    def test_browser(self):
        vehicle, supplies, repair = self.acceptance("WEB-1")
        extra = self.supply(vehicle, "EX-1", "Zusatz <b>Teil</b>", "Extra", "3", "100")
        plain = self.save(SERVICE, vehicle, "Inspektion", cost="0", mileage=288500)
        self.run_browser("parts_traceability_browser.mjs", vehicle, repair, supplies[0], extra, plain)

    def run_browser(self, script, *parameters):
        command = ["node", str(Path(__file__).with_name(script)), self.base, ROOT, *map(str, parameters)]
        result = subprocess.run(command, text=True, capture_output=True, timeout=90, env={**os.environ, "TMPDIR": self.temp.name})
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)

    @unittest.skipUnless(os.environ.get("PARTS_TEST_CHROMIUM") and shutil.which("node"), "Chromium not configured")
    def test_browser_drafts(self):
        vehicle = self.vehicle("DRAFT-1")
        extra = self.supply(vehicle, "EX-1", "Zusatz", "", "100", "1000")
        records, supplies = [], {}
        for index, (name, mode) in enumerate((("service", SERVICE), ("repair", REPAIR), ("upgrade", UPGRADE), ("gas", GAS), ("plan", PLAN)), 1):
            first, second = (self.supply(vehicle, f"{name}-{x}", f"{name} {x}", "", "1", str(index * 10)) for x in (1, 2))
            supplies[name] = (first, second)
            clean = self.save(mode, vehicle, f"{name} unverändert")
            record = self.save(mode, vehicle, name, [(first, "1"), (second, "1")], cost="500", mileage=2000)
            # one part is returned, the additional supply costs ten each
            records.append({"type": name, "id": record, "clean": clean, "pending": str(index), "kept": [second], "returned": [first],
                            "cost": f"{500 - index * 10 + index * 10},00", "costWithoutPending": f"{500 - index * 10},00"})
        self.run_browser("parts_drafts_browser.mjs", json.dumps({"vehicle": vehicle, "extra": extra, "records": records}))
        usage = {(x["RecordType"], int(x["SupplyId"]), x["UsedQuantity"]) for x in self.export_usage(vehicle)}
        types = {"service": "ServiceRecord", "repair": "RepairRecord", "upgrade": "UpgradeRecord", "gas": "GasRecord", "plan": "PlanRecord"}
        self.assertEqual({(types[x["type"]], supply, quantity) for x in records for supply, quantity in ((x["kept"][0], "1"), (extra, x["pending"]))}, usage)
        self.assertEqual((85, 850), self.stock(vehicle, extra))
        for name, (first, second) in supplies.items():
            self.assertEqual((1, 0), (self.stock(vehicle, first)[0], self.stock(vehicle, second)[0]), name)

    @unittest.skipUnless(os.environ.get("PARTS_TEST_CHROMIUM") and shutil.which("node"), "Chromium not configured")
    def test_browser_layout(self):
        vehicle, _, _ = self.acceptance("LAY-1")
        oil = self.supply(vehicle, "0W30-504507", "Motoröl", "Autodoc", "20", "4980")
        for number in range(1, 6):
            self.save(SERVICE, vehicle, f"Ölwechsel {number}", [(oil, "2")], date=f"{20 + number}.12.2026", mileage=288000 + number)
        self.save(UPGRADE, vehicle, "Anhängerkupplung", date="28.12.2026", mileage=288100)
        for day, mileage in (("27", 288200), ("28", 288900)):
            self.save(GAS, vehicle, "", date=f"{day}.12.2026", mileage=mileage, cost="1815", isFillToFull="true")
        self.api(f"/api/vehicle/taxrecords/add?vehicleId={vehicle}", {"date": "28.12.2026", "description": "Steuer", "cost": "100"})
        self.api(f"/api/vehicle/odometerrecords/add?vehicleId={vehicle}", {"date": "28.12.2026", "initialOdometer": "288000", "odometer": "288900"})
        exported = next(x for x in self.export_records(SUPPLY, vehicle)[1] if x["SupplyId"] == str(oil))
        self.assertEqual({f"Ölwechsel {x}" for x in range(1, 6)}, set(exported["UsageDescriptions"].split(" | ")))
        self.assertEqual(5, sum(x["SupplyId"] == str(oil) for x in self.export_usage(vehicle)))
        self.run_browser("parts_layout_browser.mjs", vehicle, oil)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        raise SystemExit("Pass the dotnet publish output directory")
    PUBLISH = sys.argv.pop(1)
    unittest.main(verbosity=2)
