"""Offline tests: config planning/encoding plus a full export run against a fake client.

Run:  python -m unittest test_export -v
"""

import json
import tempfile
import textwrap
import unittest
from pathlib import Path
from unittest import mock

import export_onshape as ex
from onshape_client import ElementRef

FAKE_PARAMS = [
    {"btType": "BTMConfigurationParameterEnum-105", "parameterId": "List_abc", "parameterName": "Bore",
     "options": [{"option": "Half_Hex", "optionName": "1/2 in Hex"},
                 {"option": "MAXSpline", "optionName": "MAXSpline"}]},
    {"btType": "BTMConfigurationParameterBoolean-2550", "parameterId": "Bool_x", "parameterName": "Flanged",
     "defaultValue": False},
    {"btType": "BTMConfigurationParameterQuantity-1826", "parameterId": "Len_q", "parameterName": "Length",
     "quantityType": "LENGTH",
     "rangeAndDefault": {"minValue": 1, "maxValue": 72, "defaultValue": 12, "units": "inch"}},
]
URL = ("https://cad.onshape.com/documents/" + "a" * 24 + "/v/" + "b" * 24 + "/e/" + "c" * 24)


class PlanningTests(unittest.TestCase):
    def setUp(self):
        self.params = ex.index_params(FAKE_PARAMS)

    def test_url_parse(self):
        ref = ElementRef.from_url(URL + "?configuration=foo")
        self.assertEqual((ref.wvm, ref.did[:1], ref.eid[:1]), ("v", "a", "c"))
        self.assertTrue(ref.is_immutable)
        with self.assertRaises(ValueError):
            ElementRef.from_url("https://cad.onshape.com/documents/xyz")

    def test_all_expands_enum_and_bool(self):
        v = ex.plan_variants({"configs": {"Bore": "all", "flanged": "all"}}, self.params)
        self.assertEqual(len(v), 4)
        self.assertEqual(v[0], {"Bore": "1/2 in Hex", "Flanged": True})

    def test_encoding_uses_internal_ids(self):
        cfg = ex.encode_configuration({"Bore": "1/2 in hex", "Flanged": True, "Length": 6}, self.params)
        self.assertEqual(cfg, "List_abc=Half_Hex;Bool_x=true;Len_q=6 in")
        self.assertEqual(ex.encode_configuration({"Length": "150 mm"}, self.params), "Len_q=150 mm")

    def test_explicit_variants_and_default(self):
        v = ex.plan_variants({"variants": [{"Bore": "MAXSpline"}]}, self.params)
        self.assertEqual(v, [{"Bore": "MAXSpline"}])
        self.assertEqual(ex.plan_variants({}, self.params), [{}])

    def test_bad_names_fail_before_any_export(self):
        with self.assertRaisesRegex(ValueError, "Unknown configuration parameter"):
            ex.plan_variants({"configs": {"Colour": "all"}}, self.params)
        with self.assertRaisesRegex(ValueError, "isn't an option"):
            ex.plan_variants({"configs": {"Bore": ["Square"]}}, self.params)
        with self.assertRaisesRegex(ValueError, "'all' isn't allowed"):
            ex.plan_variants({"configs": {"Length": "all"}}, self.params)

    def test_slugify(self):
        self.assertEqual(ex.slugify({"Bore": "1/2 in Hex", "Flanged": True}), "Bore-1-2-in-Hex__Flanged-True")
        self.assertEqual(ex.slugify({}), "default")
        self.assertLessEqual(len(ex.slugify({"x": "y" * 300})), 90)


class FakeClient:
    def __init__(self):
        self.calls = 0
        self.translations = []
        self.connector_configs = []

    def element_type(self, ref):
        self.calls += 1
        return "PARTSTUDIO"

    def configuration(self, ref):
        self.calls += 1
        return FAKE_PARAMS

    def start_translation(self, ref, etype, fmt, config, part_ids=None):
        self.calls += 1
        self.translations.append(config)
        return f"t{len(self.translations)}"

    def wait_translation(self, tid):
        self.calls += 1
        return [f"file-{tid}"]

    def download_external(self, did, fid):
        self.calls += 1
        return f"**PARASOLID {fid}".encode()

    def shaded_view_png(self, ref, etype, config, size=300):
        self.calls += 1
        return b"\x89PNG fake"

    def mate_connectors(self, ref, config, part_ids=None):
        self.calls += 1
        self.connector_configs.append(config)
        top = 0.0079375 if "Bool_x=true" in config else 0.00635
        return [{"name": "Center", "origin": [0, 0, 0], "x": [1, 0, 0], "z": [0, 0, 1]},
                {"name": "Top", "origin": [0, 0, top], "x": [1, 0, 0], "z": [0, 0, 1]}]


class ConnectorParsingTests(unittest.TestCase):
    def test_fs_value_converts_onshape_typed_json(self):
        from onshape_client import fs_value, normalise_connectors, connector_script

        def num(x): return {"btType": "com.belmonttech.serialize.fsvalue.BTFSValueNumber", "value": x}
        def arr(*xs): return {"btType": "com.belmonttech.serialize.fsvalue.BTFSValueArray", "value": list(xs)}
        def s(x): return {"btType": "com.belmonttech.serialize.fsvalue.BTFSValueString", "value": x}
        def entry(k, v): return {"key": s(k), "value": v}
        conn = {"btType": "com.belmonttech.serialize.fsvalue.BTFSValueMap", "value": [
            entry("name", s("Axle")), entry("origin", arr(num(0), num(0.0127), num(0))),
            entry("x", arr(num(1), num(0), num(0))), entry("z", arr(num(0), num(0), num(1)))]}
        raw = fs_value(arr(conn, conn, {"btType": "BTFSValueMap", "value": [entry("name", s("broken"))]}))
        out = normalise_connectors(raw)
        self.assertEqual([c["name"] for c in out], ["Axle", "Axle 2"])  # duplicates renamed, broken dropped
        self.assertEqual(out[0]["origin"], [0, 0.0127, 0])
        self.assertIn('qMateConnectorsOfParts(qUnion([qTransient("JHD"), qTransient("JKD")]))', connector_script("JHD, JKD"))
        self.assertIn("qEverything(EntityType.BODY)", connector_script(None))


class ExportRunTests(unittest.TestCase):
    def run_export(self, tmp, extra=()):
        spec = Path(tmp) / "spec.yaml"
        spec.write_text(textwrap.dedent(f"""
            output_dir: out
            parts:
              - id: test-bearing
                name: Test Bearing
                category: Motion/Bearings
                url: {URL}
                configs: {{ Bore: all, Flanged: all }}
        """))
        fake = FakeClient()
        with mock.patch.object(ex, "make_client", return_value=fake):
            ex.main(["export", str(spec), *extra])
        return fake, Path(tmp) / "out"

    def test_full_run_writes_files_and_catalog_then_skips(self):
        with tempfile.TemporaryDirectory() as tmp:
            fake, out = self.run_export(tmp)
            self.assertEqual(len(fake.translations), 4)
            self.assertIn("List_abc=MAXSpline;Bool_x=false", fake.translations)

            cat = json.loads((out / "catalog.json").read_text())
            part = cat["parts"][0]
            self.assertEqual(part["id"], "test-bearing")
            self.assertEqual(len(part["variants"]), 4)
            self.assertEqual(part["parameters"][0]["options"], ["1/2 in Hex", "MAXSpline"])
            v0 = part["variants"][0]
            self.assertTrue((out / v0["file"]).is_file())
            self.assertTrue((out / v0["thumbnail"]).is_file())
            self.assertEqual(len(v0["sha256"]), 64)
            # connectors fetched per configuration and stored per variant
            self.assertEqual(len(fake.connector_configs), 4)
            tops = {v["values"]["Flanged"]: v["connectors"][1]["origin"][2] for v in part["variants"]}
            self.assertEqual(tops, {True: 0.0079375, False: 0.00635})

            # second run: nothing re-exported, catalog unchanged
            fake2, _ = self.run_export(tmp)
            self.assertEqual(fake2.translations, [])
            self.assertEqual(json.loads((out / "catalog.json").read_text()), cat)

    def test_dry_run_exports_nothing(self):
        with tempfile.TemporaryDirectory() as tmp:
            fake, out = self.run_export(tmp, ["--dry-run"])
            self.assertEqual(fake.translations, [])
            self.assertFalse((out / "catalog.json").exists())


if __name__ == "__main__":
    unittest.main()
