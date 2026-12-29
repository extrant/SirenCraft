"""Validate embedded translations, item coverage and local Japanese/English condition labels."""
import csv
import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / "plugin/SirenCraft.Plugin"
LOCALE = PLUGIN / "Locale"


def rows(path, sep):
    with path.open(encoding="utf-8-sig") as f:
        for line in f:
            row = line.rstrip("\r\n").split(sep)
            assert all(row), (path, row)
            yield row


ui = {}
for key, *texts in rows(LOCALE / "UI.txt", "|"):
    assert len(texts) == 5 and key not in ui, key
    assert len({tuple(sorted(re.findall(r"{[^}]+}", text))) for text in texts}) == 1, key
    ui[key] = texts
for source in PLUGIN.glob("*.cs"):
    keys = set(re.findall(r'L\.[TF]\("([^"]+)"', source.read_text(encoding="utf-8")))
    assert not keys - ui.keys(), (source, keys - ui.keys())

regional = {}
for table, ident, tc, ko in rows(LOCALE / "Regional.tsv", "\t"):
    key = table, int(ident)
    assert key not in regional, key
    regional[key] = tc, ko
for name, key in [("recipes", "item"), ("actions", "id")]:
    with (ROOT / f"data/{name}.tsv").open(encoding="utf-8-sig") as f:
        ids = {int(r[key]) for r in csv.DictReader(f, delimiter="\t")}
    for i in ids:
        table = "Item" if name == "recipes" else ("CraftAction" if i >= 100000 else "Action")
        assert (table, i) in regional, (table, i)
    print(name, len(ids))

conditions = dict(zip([226, 227, 228, 229, 239, 240, 241, 13455, 13454, 14214, 14218],
                      "通常 高品质 最高品质 低品质 安定 结实 高效 大进展 长持续 好兆头 强韧".split(), strict=True))
for i, key in conditions.items():
    assert (ui[key][1], ui[key][4]) == regional["Addon", i], key
if len(sys.argv) > 1:
    exporter = ROOT / "tools/LocalExport/bin/Release/net10.0/LocalExport.dll"
    for index, args in [(2, []), (3, ["--ja"])]:
        output = subprocess.check_output(["dotnet", exporter, sys.argv[1], *args, "Addon"])
        labels = {int(i): text for i, text in map(json.loads, output.splitlines()[1:])}
        for i, key in conditions.items():
            assert ui[key][index] == labels[i], (i, key, labels[i])
print(len(ui), "messages in 5 languages verified")
