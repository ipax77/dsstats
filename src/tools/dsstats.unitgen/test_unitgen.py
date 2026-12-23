import unittest
from unittest.mock import patch
from xml.etree import ElementTree as ET

import unitgen
from moddata import ModData


class CatalogTests(unittest.TestCase):
    def test_checked_in_output_is_current_and_order_independent(self):
        units, aliases = unitgen.catalog()
        expected = unitgen.OUTPUT.read_text(encoding="utf-8")
        self.assertEqual(expected, unitgen.generate(units, aliases))
        self.assertEqual(expected, unitgen.generate(dict(reversed(units.items())), dict(reversed(aliases.items()))))

    def test_conflicting_legacy_form_is_rejected(self):
        read = unitgen.read
        legacy = read("legacy-aliases")
        legacy["Horner/HornerDeimosVikingFighter"] = "deimos-viking/assault"
        with patch.object(unitgen, "read", lambda name: legacy if name == "legacy-aliases" else read(name)):
            with self.assertRaisesRegex(ValueError, "Conflicting alias"):
                unitgen.catalog()

    def test_conflicting_override_keys_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "Duplicate key"):
            unitgen.unique([("Horner/assault-galleon", {}), ("Horner/assault-galleon", {})])

    def test_dependency_overlay_inherits_and_overrides_indexed_fields(self):
        mod = ModData()
        mod.merge(ET.fromstring("""
            <Catalog>
              <CUnit id="Base"><LifeMax value="90"/><ShieldsMax value="10"/>
                <PlaneArray index="Air" value="1"/><Attributes index="Mechanical" value="1"/>
              </CUnit>
              <CUnit id="Child" parent="Base"><LifeMax value="110"/></CUnit>
            </Catalog>"""))
        mod.merge(ET.fromstring("""
            <Catalog>
              <CUnit id="Child">
                <PlaneArray index="Air" value="0"/><PlaneArray index="Ground" value="1"/>
                <CostResource index="Minerals" value="35"/>
              </CUnit>
              <CAbilEffectTarget id="Buy" Unit="Child" Placement="2x2">
                <Cost><Resource index="Minerals" value="70"/></Cost>
              </CAbilEffectTarget>
            </Catalog>"""))
        mod.strings["Unit/Name/Child"] = "Local name"
        data = mod.inspect("Child")
        self.assertEqual(("110", "10", "35"), (data["life"], data["shields"], data["cost"]))
        self.assertEqual({"Buy": "70"}, data["placement"])
        self.assertEqual(["Ground"], data["PlaneArray"])
        self.assertEqual(["Mechanical"], data["Attributes"])
        self.assertEqual("Local name", data["label"])

    def test_missing_and_cyclic_parents_do_not_invent_values(self):
        mod = ModData()
        mod.merge(ET.fromstring("""
            <Catalog><CUnit id="A" parent="B"/><CUnit id="B" parent="A"/>
              <CUnit id="C" parent="Missing"/></Catalog>"""))
        self.assertIsNone(mod.inspect("A")["cost"])
        self.assertIsNone(mod.inspect("C")["life"])
        self.assertEqual({"A unresolved parent A", "C unresolved parent Missing"}, mod.issues)
        self.assertEqual({}, mod.inspect("Other"))

    def test_diff_includes_new_and_removed_unmapped_definitions(self):
        changes = unitgen.changes({"Old": {}, "Unit": 1, "Same": 1}, {"New": {}, "Unit": 2, "Same": 1})
        self.assertEqual({"New", "Old", "Unit"}, changes.keys())
        self.assertIsNone(changes["New"]["before"])
        self.assertIsNone(changes["Old"]["after"])
        self.assertEqual({"before": 1, "after": 2}, changes["Unit"])


if __name__ == "__main__":
    unittest.main()
