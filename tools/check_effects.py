"""Offline GL tooltip checks. Run with python -B -X utf8 -I tools/check_effects.py."""
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from english_effects import plain, effect
import update


class EnglishEffects(unittest.TestCase):
    def test_levels(self):
        raw = "Efficiency: <if([gnum68==8],<if([gnum69>=31],120,100)>,100)>%"
        self.assertEqual(plain(raw, 30), ("Efficiency: 100%", {31}))
        self.assertEqual(plain(raw, 31), ("Efficiency: 120%", {31}))
        self.assertEqual(plain("60%<if([gnum69>=96],<br>Expedience,)>", 95), ("60%", {96}))
        with self.assertRaises(ValueError):
            plain("<if([gnum70>=80],100,120)>", 80)
        with self.assertRaises(ValueError):
            effect("Basic Synthesis", "Increases progress. / Efficiency: %")

    def test_checked_in_tooltips(self):
        rows = update.rows(update.DATA, "action_effects.tsv")
        self.assertEqual({r["id"] for r in rows}, {r["id"] for r in update.rows(update.DATA, "actions.tsv")})
        for r in rows:
            with self.subTest(action=r["id"], level=r["level"]):
                fields = effect(r["name"], r["text"])
                fields[-1] = str(int(fields[-1]))
                self.assertEqual(fields, list(r.values())[3:-1])

    def test_changes_require_review(self):
        opts = SimpleNamespace(check=False, skills_checked=False, keep_net=True, dry_run=True)
        with tempfile.TemporaryDirectory() as tmp, patch.object(update, "say"), patch.object(update, "reminders"), \
                patch.object(update, "build") as build, patch.object(update, "selftest", return_value=(True, ["OK"])):
            actions = Path(tmp, "actions.tsv")
            effects = Path(tmp, "action_effects.tsv")
            for f in (actions, effects):
                f.write_bytes(Path(update.DATA, f.name).read_bytes())
            self.assertEqual(update.skill_changes(update.DATA, tmp), 0)
            effects.write_bytes(effects.read_bytes().replace(b"Increases progress.", b"Increases progress!", 1))
            with self.assertRaisesRegex(update.Stop, "skills-checked"):
                update.validate_update(opts, 0, {}, "", tmp, True, False, False)
            opts.skills_checked = True
            with patch.object(update, "selftest", return_value=(False, ["失败"])), self.assertRaises(update.Stop):
                update.validate_update(opts, 0, {}, "", tmp, True, False, False)
            opts.skills_checked = False
            build.reset_mock()
            actions.write_bytes(b"\n".join(actions.read_bytes().splitlines()[:-1]))
            with self.assertRaisesRegex(update.Stop, "没有了"):
                update.validate_update(opts, 0, {}, "", tmp, True, True, True)
            build.assert_not_called()

    def test_failed_candidate_restores_network(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            candidate = root / "candidate.net"
            candidate.write_bytes(b"invalid network")
            (root / "solver").mkdir()
            opts = SimpleNamespace(check=False, skills_checked=False, keep_net=False, dry_run=True,
                                   net=str(candidate), work=tmp, threads=1, scale="1")
            for name in ("actions.tsv", "action_effects.tsv"):
                (root / name).write_bytes(Path(update.DATA, name).read_bytes())
            checks = [(True, ["OK"]), (False, ["失败"])]
            with patch.object(update, "say"), patch.object(update, "reminders"), patch.object(update, "build"), \
                    patch.object(update, "run", return_value=(0, ["match OK"])), \
                    patch.object(update, "selftest", side_effect=checks):
                update.validate_update(opts, 0, {}, "", tmp, True, False, False)
            self.assertEqual((root / "solver/expert.net").read_bytes(), Path(update.DATA, "solver/expert.net").read_bytes())


if __name__ == "__main__":
    unittest.main()
