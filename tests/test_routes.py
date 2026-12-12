"""Synthetic regression cases for the local route checks."""
import json
from pathlib import Path
import unittest

from engine import profile
from engine.calculator import calculate_analysis
from engine.parser import parse_analysis_response
from engine.elevation_table import parse_elevation_table
from engine.llm_client import build_user_prompt

TABLE = "Floor\tHeight\n10/F\t3.21\n9/F\t3.42"


def pipe(a, b, dia="80", zone="above", name="WP", material="", floor=""):
    return dict(system=name, diameter=dia, zone=zone, material=material,
                start=dict(point=a, floor=floor), end=dict(point=b, floor=""))


def evaluate(source, *segments, scope=False, warnings=None, repeat=1):
    group = dict(source_text=source, confidence="high", warnings=warnings or [], segments=segments)
    raw = parse_analysis_response(json.dumps({"groups": [group] * repeat}))
    args = (TABLE, "9F", "10F") if scope else ()
    return calculate_analysis(raw, "3", *args).groups


class RouteChecks(unittest.TestCase):
    def setUp(self):
        profile.load(Path("rules/example.json"))

    def pending(self, group):
        self.assertTrue(group.review_required)
        self.assertTrue(group.warnings)
        self.assertIn("PENDING", group.above_result + group.below_result)

    def test_single_or_truncated(self):
        single = pipe("F/A", "")
        valid = evaluate("Ø80 WP F/A", single)[0]
        self.assertFalse(valid.review_required)
        self.assertNotIn("PENDING", valid.above_result)
        for note in ("Ø80 WP F/A TO", "Ø80 WP F/A TO M/L", "Ø80 WP F/A TO ?", "Ø80 WP F/A T/B", ""):
            self.pending(evaluate(note, single)[0])
        self.pending(evaluate("Ø80 WP F/A", single, warnings=["unclear"])[0])

    def test_missing_diameter_and_reversed_transition(self):
        source = "Ø80 WP F/A ENLARGE Ø120 T/B"
        self.pending(evaluate(source, pipe("F/A", "T/B"))[0])
        self.pending(evaluate(source, pipe("F/A", "H/L", "120"), pipe("H/L", "T/B"))[0])
        good = evaluate(source, pipe("F/A", "H/L"), pipe("H/L", "T/B", "120"))[0]
        self.assertFalse(good.review_required)
        self.assertEqual(len(good.above_results), 2)
        reverse = evaluate("Ø120 WP F/B REDUCE Ø80 T/A",
                           pipe("F/B", "H/L", "120"), pipe("H/L", "T/A"))[0]
        self.assertFalse(reverse.review_required)

    def test_underground_both_directions(self):
        above = pipe("H/L", "L/L")
        below = pipe("L/L", "U/G", zone="below")
        for source in ("Ø80 WP H/L TO U/G", "Ø80 WP U/G TO H/L"):
            self.pending(evaluate(source, below)[0])
            self.pending(evaluate(source, above)[0])
            self.pending(evaluate(source, pipe("H/L", "U/G", zone="below"))[0])
            self.assertFalse(evaluate(source, above, below)[0].review_required)
        self.assertFalse(evaluate("Ø80 WP L/L TO U/G", below)[0].review_required)

    def test_prefix_and_branch(self):
        profile.rules.vp_rwp_system = "VP-TEST"
        for suffix in ("(R.W.P.)", "（RWP）"):
            note = "Ø80 V.P. L/L T/B " + suffix
            self.assertTrue(evaluate(note, pipe("L/L", "T/B", name="VP"))[0].above_result.startswith("VP-TEST(R)/"))
        self.assertTrue(evaluate("Ø80 RWP L/L T/B", pipe("L/L", "T/B", name="RWP"))[0].above_result.startswith("RWP(R)/"))
        self.pending(evaluate("Ø80 WP H/L T/B & UP AS VP T/A", pipe("H/L", "T/B"))[0])

    def test_explicit_material_mismatch(self):
        g = evaluate("Ø80 DI WP F/A T/B", pipe("F/A", "T/B", material="CI"))[0]
        self.assertTrue(g.review_required)
        self.assertIn("/DI/", g.above_result)
        g = evaluate("Ø80 DI WP U/G CHANGE TO Ø80 ECI H/L",
                     pipe("L/L", "U/G", zone="below"), pipe("H/L", "L/L"))[0]
        self.assertIn("/DI/", g.below_result)
        self.assertIn("/ECI/", g.above_result)

    def test_anchor_checks_before_fixed_lengths(self):
        self.pending(evaluate("Ø80 WP 11/F L/L TO U/G",
                              pipe("L/L", "U/G", zone="below", floor="11F"), scope=True)[0])
        self.pending(evaluate("Ø80 WP 11/F F/A", pipe("F/A", "", floor="11F"), scope=True)[0])
        self.pending(evaluate("Ø80 WP 9/F L/L T/B", pipe("L/L", "T/B"), scope=True)[0])

    def test_duplicates_and_local_only_arithmetic(self):
        groups = evaluate("Ø80 WP F/B TO L/L", pipe("F/B", "L/L"), repeat=2)
        self.assertEqual(len(groups), 2)
        self.assertEqual(groups[0].above_result, groups[1].above_result)
        scope = parse_elevation_table(TABLE).build_scope_metrics("9F", "10F", "8.012")
        prompt = build_user_prompt("rules", scope)
        self.assertIn("10/F, 9/F", prompt)
        for value in ("3.21", "3.42", "8.012"):
            self.assertNotIn(value, prompt)
