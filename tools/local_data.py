"""国际服本地解包。只从已安装客户端读取游戏参数，上游中文名称按 ID 复用。"""
from pathlib import Path
import csv
import json
import subprocess

ROOT = Path(__file__).resolve().parents[1]
EXPORT = ROOT / "tools" / "LocalExport"
JOBS = "CRP BSM ARM GSM LTW WVR ALC CUL".split()

# 0 是行 ID，后续列按 EXH 原始顺序编号。使用前逐表核对类型及偏移。
headers = {
    "Item": {"Description": 9, "Name": 10, "Level{Item}": 12, "EquipSlotCategory": 18,
             "CanBeHq": 28, "ItemAction": 31, "AlwaysCollectable": 39, "Level{Equip}": 41,
             "ClassJobCategory": 44, "MateriaSlotCount": 87, "IsAdvancedMeldingPermitted": 88},
    "ItemLevel": {"Craftsmanship": 70, "Control": 71, "CP": 11},
    "ClassJobCategory": {job: 10 + i for i, job in enumerate(JOBS)},
    "CraftAction": {"Description": 2, "Icon": 5, **{job: 13 + i for i, job in enumerate(JOBS)}},
    "Action": {"ClassJob": 11, "Icon": 3},
    "ItemFood": {},
}
for i in range(6):
    for key, offset in [("BaseParam", 60), ("BaseParamValue", 61),
                        ("BaseParam{Special}", 74), ("BaseParamValue{Special}", 75)]:
        headers["Item"][f"{key}[{i}]"] = offset + 2 * i
for i in range(3):
    for j, key in enumerate(["BaseParam", "IsRelative", "Value", "Max", "Value{HQ}", "Max{HQ}"]):
        headers["ItemFood"][f"{key}[{i}]"] = 2 + i * 6 + j


def read_client(game):
    layout = json.loads((EXPORT / "layout.json").read_text())
    dll = EXPORT / "bin/Release/net10.0/LocalExport.dll"
    tables = {}
    with subprocess.Popen(["dotnet", dll, game / "sqpack", *layout], stdout=subprocess.PIPE) as proc:
        try:
            for line in proc.stdout:
                if line.startswith(b"["):
                    rows.append(json.loads(line))
                else:
                    name, signature = line.decode().split()
                    if layout[name] != signature:
                        raise ValueError(f"{name} 表结构已变化，需核对字段映射")
                    rows = []
                    tables[name] = headers.get(name, {}), rows
        except BaseException:
            proc.kill()
            raise
        if proc.wait() or tables.keys() != layout.keys() or not all(r for _, r in tables.values()):
            raise RuntimeError("本地数据导出不完整")
    return tables


def localize(name, header, rows):
    if "name" not in header:
        return
    if name == "action_effects.tsv":
        name = "actions.tsv"  # Stable names by action ID, independent of trait levels.
    with (ROOT / "data" / name).open(encoding="utf-8") as f:
        # 配方按成品物品号关联，避免复用配方号时显示错误名称。
        key = "item" if "item" in header else "id"
        names = {int(r[key]): r["name"] for r in csv.DictReader(f, delimiter="\t")}
    for row in rows:
        i = header.index("name")
        row[i] = names.get(row[header.index(key)], row[i])
