"""把国服解包 CSV 或本机国际服客户端转成模拟器用的数据表。

用法: python -I tools/build_data.py <CSV 目录> [输出目录]
      python -I tools/build_data.py --local <输出目录> <游戏的 game 目录>
CSV 来源: https://github.com/thewakingsands/ffxiv-datamining-cn （目录里的 SHA 文件记录提交号和游戏版本，用空白隔开）。
平时不用直接运行：国服由 tools/update.py 下载并调用，国际服由 tools/update_gl.py 调用。
没有列名的列，含义由 raphael-rs 的同名数据逐行比对得出。
"""
import collections
import csv
import json
import os
import re
import sys

from pathlib import Path

SRC = sys.argv[1]
LOCAL = SRC == "--local"
if LOCAL:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import local_data
    game = Path(sys.argv[3])
    version = (game / "ffxivgame.ver").read_text().strip()
    tables = local_data.read_client(game)
    if version != (game / "ffxivgame.ver").read_text().strip():
        raise RuntimeError("导出时游戏版本发生变化，请在客户端更新完成后重新运行")
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "data")
JOBS = "刻木 锻铁 铸甲 雕金 制革 裁衣 炼金 烹调".split()
CRAFT, CONTROL, CP = 70, 71, 11
ACT_MIRACLE, ACT_STEADY = 41269, 46843


def load(name):
    if LOCAL:
        return tables[name]
    with open(os.path.join(SRC, name + ".csv"), encoding="utf-8-sig", newline="") as f:
        rows = list(csv.reader(f))
    return {n: i for i, n in enumerate(rows[1])}, rows[3:]


def write(name, header, rows):
    if LOCAL:
        rows = [list(row) for row in rows]
        local_data.localize(name, header, rows)
    with open(os.path.join(OUT, name), "w", encoding="utf-8", newline="\n") as f:
        f.write("\t".join(header) + "\n")
        for r in rows:
            cells = [str(int(c)) if isinstance(c, bool) else str(c) for c in r]
            assert len(cells) == len(header) and not any("\t" in c or "\n" in c for c in cells), r
            f.write("\t".join(cells) + "\n")
    print(f"{name}: {len(rows)}")


ih, items = load("Item")
item = {int(r[0]): r for r in items}
name_of = lambda i: item[i][ih["Name"]].replace("\u3000", " ")
ilvl_of = lambda i: int(item[i][ih["Level{Item}"]])

# ---- 等级表 ----
_, rl = load("RecipeLevelTable")
rl = {int(r[0]): [int(x) for x in r[1:]] for r in rl}
write("rlvl.tsv", ["rlvl", "level", "stars", "suggested_craftsmanship", "difficulty", "quality", "progress_div",
                   "quality_div", "progress_mod", "quality_mod", "durability", "conditions"], [[k, *v] for k, v in rl.items()])
_, adj = load("GathererCrafterLvAdjustTable")
write("level_adjust.tsv", ["level", "rlvl"], [[int(r[0]), int(r[1])] for r in adj])

# ---- 收藏品档位（单位：收藏价值；7 号类型是最高品质的千分比/百分比，另行换算）----
_, r_ = load("CollectablesShopRefine"); shop = {int(r[0]): [int(x) for x in r[1:4]] for r in r_}
_, r_ = load("HWDCrafterSupply"); hwd = {}
for r in r_:
    for k in range(23):
        if int(r[1 + k]):
            hwd[int(r[1 + k])] = [int(r[1 + k + 23 * b]) for b in (4, 5, 6)]
_, r_ = load("SatisfactionSupply"); sat = {}
for r in r_:
    if int(r[3]):
        sat.setdefault(int(r[3]), [int(x) for x in r[4:7]])
_, r_ = load("SharlayanCraftWorksSupply"); shar = {}
for r in r_:
    for k in range(4):
        shar[int(r[5 + k])] = [int(r[9 + k]), int(r[13 + k]), 0]
_, r_ = load("CollectablesRefine"); refine = {int(r[0]): [int(x) for x in r[1:4]] for r in r_}
_, r_ = load("BankaCraftWorksSupply"); banka = {}
for r in r_:
    for k in range(4):
        banka[int(r[5 + k])] = refine[int(r[9 + k])]
# 只拿到第二、第一档时，奖励是最高档的百分之几；查不到的记 0
_, r_ = load("CollectablesShopRewardScrip"); scrip = {int(r[0]): [int(x) for x in r[2:5]] for r in r_}
_, r_ = load("SatisfactionSupplyReward"); sat_reward = {int(r[0]): [int(x) for x in r[3:6]] for r in r_}
_, r_ = load("HWDCrafterSupplyReward"); hwd_reward = {int(r[0]): int(r[1]) for r in r_}
worth = {}
def share(kind, i, low, mid, high):
    if high:
        worth.setdefault((kind, i), (mid * 100 // high, low * 100 // high))
_, r_ = load("CollectablesShopItem")
for r in r_:
    if int(r[9]) in scrip:
        share(1, int(r[1]), *scrip[int(r[9])])
_, r_ = load("HWDCrafterSupply")
for r in r_:
    for k in range(23):
        if int(r[1 + k]):
            share(2, int(r[1 + k]), *[hwd_reward.get(int(r[1 + k + 23 * b]), 0) for b in (7, 8, 9)])
_, r_ = load("SatisfactionSupply")
for r in r_:
    if int(r[7]) in sat_reward:
        share(3, int(r[3]), *sat_reward[int(r[7])])
_, r_ = load("WKSMissionToDoEvalutionRefin"); wks = {int(r[0]): [int(x) for x in r[1:4]] for r in r_}

# ---- 宇宙探索任务：配方 -> 任务、专用技能、次数 ----
_, r_ = load("WKSMissionRecipe"); mission_recipes = {r[0]: [int(x) for x in r[1:6] if x != "0"] for r in r_}
_, r_ = load("WKSMissionToDo"); todo = {r[0]: r for r in r_}
_, units = load("WKSMissionUnit")
mission, seconds = {}, {}
for u in units:
    t = todo.get(u[14])
    for rid in mission_recipes.get(u[22], []):
        act, cnt = (int(t[1]), int(t[2])) if t else (0, 0)
        if act not in (ACT_MIRACLE, ACT_STEADY):
            act = cnt = 0
        old = mission.get(rid)
        if old and old[1:] != (act, cnt):
            print("配方被多个任务使用且技能不同:", rid, old, (int(u[0]), act, cnt))
        mission.setdefault(rid, (int(u[0]), act, cnt))
        if int(u[10]):  # 整个任务的限时（秒），一个任务可能要做好几件
            seconds[rid] = min(seconds.get(rid, 9999), int(u[10]))

info = {r[0]: r[1] for r in load("WKSItemInfo")[1]}
made_by = {r[0]: r[5] for r in load("Recipe")[1]}
out = []
for u in units:
    t = todo.get(u[14])
    if not t or not mission_recipes.get(u[22]): continue
    # 交固定件数的写明要几件；按累计得分算的没有件数，都记 0。半成品也是 0
    need = {info.get(t[k]): int(t[k + 1]) for k in (5, 7, 9) if t[k] != "0"}
    act = int(t[1]) if int(t[1]) in (ACT_MIRACLE, ACT_STEADY) else 0
    out.append([int(u[0]), u[1].strip(), act, int(t[2]) if act else 0, int(u[10]), int(u[12]), int(u[13]),
                ";".join(f"{i}:{need.get(made_by.get(str(i)), 0)}" for i in mission_recipes[u[22]])])
write("missions.tsv", "id name action charges seconds silver gold crafts".split(), out)

# ---- 配方 ----
_, recipes = load("Recipe")
out, stat = [], collections.Counter()
for r in recipes:
    result = int(r[5])
    if not result:
        continue
    rid, rlvl = int(r[0]), int(r[3])
    key, meta = int(r[45]), int(r[46])
    collectable = item[result][ih["AlwaysCollectable"]] == "True"
    tiers, percent = [0, 0, 0], False
    if collectable:
        if key == 1: tiers = shop[meta]
        elif key == 2: tiers = hwd[result]
        elif key == 3: tiers = sat[result]
        elif key == 4: tiers = shar[result]
        elif key == 6: tiers = banka[result]
        elif key == 7: tiers, percent = wks[meta], True
        assert any(tiers), (rid, key, meta)
    ing = []
    for k in range(8):
        i, n = int(r[7 + 2 * k]), int(r[8 + 2 * k])
        if i > 0 and n:
            ing.append(f"{i}:{n}:{ilvl_of(i)}:{int(item[i][ih['CanBeHq']] == 'True')}")
    m = mission.get(rid, (0, 0, 0))
    expert = r[44] == "True"
    # 客户端里有的配方标了"高难"但球色仍是普通四色，按普通处理（与 Artisan 相同）
    if expert and rl[rlvl][10] == 15:
        stat["高难标志但普通球色"] += 1
    stat["全部"] += 1; stat["高难"] += expert; stat["限定专家"] += r[43] == "True"; stat["收藏品"] += collectable
    out.append([rid, name_of(result), result, int(r[2]), int(r[1]), rlvl, int(r[4]), int(r[27]), int(r[28]), int(r[29]), int(r[26]),
                int(r[30]), int(r[31]), int(r[32]), r[38] == "True", expert, r[43] == "True", collectable, percent, *tiers, *m,
                ";".join(ing), int(r[47]), int(r[42]), int(r[41]), seconds.get(rid, 0), *worth.get((key, result), (0, 0))])
write("recipes.tsv", "id name item job number rlvl max_adjust_level difficulty_factor quality_factor durability_factor material_factor "
      "required_quality required_craftsmanship required_control can_hq expert specialist_only collectable tiers_are_percent tier1 tier2 tier3 "
      "mission mission_action mission_charges ingredients patch "
      "required_item required_status mission_seconds tier2_worth tier1_worth".split(), out)
print(dict(stat))
top = max(rl[r[5]][0] for r in out)
# 能放 HQ 的素材的名字，界面上提示该放哪几个 HQ 时用
hq_items = sorted({int(x.split(":")[0]) for r in out for x in r[25].split(";") if x and x.endswith(":1")})
write("items.tsv", ["id", "name"], [[i, name_of(i)] for i in hq_items])

# ---- 食物、药品 ----
_, ia = load("ItemAction"); ia = {int(r[0]): r for r in ia}
fh, food = load("ItemFood"); food = {int(r[0]): r for r in food}
out = []
for i, r in item.items():
    a = ia.get(int(r[ih["ItemAction"]]))
    if not a or int(a[5]) not in (844, 845, 846) or int(a[7]) not in food:
        continue
    f = food[int(a[7])]
    for hq in ([True, False] if r[ih["CanBeHq"]] == "True" else [False]):
        s = "{HQ}" if hq else ""
        v = {}
        for k in range(3):
            p = int(f[fh[f"BaseParam[{k}]"]])
            if p in (CRAFT, CONTROL, CP):
                assert f[fh[f"IsRelative[{k}]"]] == "True", i
                v[p] = (int(f[fh[f"Value{s}[{k}]"]]), int(f[fh[f"Max{s}[{k}]"]]))
        if v:
            out.append([i, name_of(i), hq, "potion" if int(a[5]) == 846 else "food", ilvl_of(i),
                        *v.get(CRAFT, (0, 0)), *v.get(CONTROL, (0, 0)), *v.get(CP, (0, 0))])
out.sort(key=lambda x: (x[3], -x[4], x[0], not x[2]))
write("consumables.tsv", "item name hq kind ilvl craft_pct craft_max control_pct control_max cp_pct cp_max".split(), out)

# ---- 装备与魔晶石 ----
ch, cats = load("ClassJobCategory"); cats = {int(r[0]): r for r in cats}
lh, il = load("ItemLevel"); il = {int(r[0]): r for r in il}
bh, bp = load("BaseParam"); bp = {int(r[0]): r for r in bp}
JOBCOL = [ch[j] for j in "CRP BSM ARM GSM LTW WVR ALC CUL".split()]
SLOT = {1: 5, 2: 6, 3: 7, 4: 8, 5: 9, 7: 11, 8: 12, 9: 13, 10: 14, 11: 15, 12: 16, 13: 17}
LVCOL = {CRAFT: lh["Craftsmanship"], CONTROL: lh["Control"], CP: lh["CP"]}
out = []
for i, r in item.items():
    slot = int(r[ih["EquipSlotCategory"]])
    if slot not in SLOT:
        continue
    jobs = sum(1 << k for k, c in enumerate(JOBCOL) if cats[int(r[ih["ClassJobCategory"]])][c] == "True")
    base = {int(r[ih[f"BaseParam[{k}]"]]): int(r[ih[f"BaseParamValue[{k}]"]]) for k in range(6)}
    if not jobs or not any(p in base for p in LVCOL):
        continue
    hq = {int(r[ih[f"BaseParam{{Special}}[{k}]"]]): int(r[ih[f"BaseParamValue{{Special}}[{k}]"]]) for k in range(6)}
    canhq = r[ih["CanBeHq"]] == "True"
    val = [base.get(p, 0) + (hq.get(p, 0) if canhq else 0) for p in (CRAFT, CONTROL, CP)]
    cap = [int(int(il[ilvl_of(i)][LVCOL[p]]) * int(bp[p][SLOT[slot]]) / 1000 + 0.5) for p in (CRAFT, CONTROL, CP)]
    out.append([i, name_of(i), slot, jobs, int(r[ih["Level{Equip}"]]), ilvl_of(i), canhq, *val, *cap,
                int(r[ih["MateriaSlotCount"]]), r[ih["IsAdvancedMeldingPermitted"]] == "True",
                ("1.75 times" if LOCAL else "1.75倍") in r[ih["Description"]]])
write("gear.tsv", "item name slot jobs level ilvl hq craft control cp craft_cap control_cap cp_cap sockets overmeld enhanced_good".split(), out)
over = [o for o in out if o[5] >= 690 and any(v > c for v, c in zip(o[7:10], o[10:13]))]
print("装备属性超过算出的上限（应为 0）:", len(over), over[:3])
_, mat = load("Materia")
out = []
for r in mat:
    if int(r[17]) in LVCOL:
        for g in range(16):
            if int(r[1 + g]):
                out.append([int(r[1 + g]), name_of(int(r[1 + g])), {CRAFT: "craft", CONTROL: "control", CP: "cp"}[int(r[17])], g + 1, int(r[18 + g])])
write("materia.tsv", "item name stat grade value".split(), out)

# ---- 技能（供核对等级与消耗）----
ah, ca = load("CraftAction"); out, seen = [], set()
for r in ca:
    if r[1] and r[1] not in seen and r[7] == "9":
        seen.add(r[1]); out.append([int(r[0]), r[1], int(r[8]), int(r[12]), r[10] == "True"])
xh, ac = load("Action")
# 增益类技能在通用技能表里：刻木匠名下的全要，新出的也会带上；任务技能不属于任何职业，按编号取
for r in ac:
    if r[1] and r[xh["ClassJob"]] == "8" or int(r[0]) in (ACT_MIRACLE, ACT_STEADY):
        out.append([int(r[0]), r[1], int(r[13]), int(r[34]) if int(r[0]) not in (ACT_MIRACLE, ACT_STEADY) else 0, False])
write("actions.tsv", "id name level cp specialist".split(), out)

blank = sum(1 for r in ca if not r[1] and r[7] == "9") + sum(1 for r in ac if not r[1] and r[xh["ClassJob"]] == "8")
if blank:
    print(f"提醒：刻木匠有 {blank} 个没有名字的技能，可能是还没公布的新技能")
names = [r[1] for r in ca if r[1] and r[7] == "9"]
for n in sorted({n for n in names if names.count(n) > 1}):
    print(f"提醒：制作技能表里有两个“{n}”，用的是编号小的那个，请确认")


# ---- 技能效果：从客户端的技能说明里读出来，供核对模拟器 ----
def plain(text, level):
    """按等级展开说明里的条件，去掉颜色标记。返回（文字，出现过的等级分界）。"""
    text, marks = re.sub(r"<(UIForeground|UIGlow)>[^<]*</\1>", "", text), set()
    inner = re.compile(r"<If\(((?:(?!<If|\)>).)*)\)>((?:(?!<If|</If>|<Else/>).)*)(?:<Else/>((?:(?!<If|</If>|<Else/>).)*))?</If>", re.S)
    while m := inner.search(text):
        job, at = re.fullmatch(r"Equal\(PlayerParameter\(68\),(\d+)\)", m[1]), re.fullmatch(r"GreaterThanOrEqualTo\(PlayerParameter\(69\),(\d+)\)", m[1])
        if not (job or at):
            sys.exit(f"技能说明里有不认识的条件：{m[1]}")
        if at:
            marks.add(int(at[1]))
        text = text[:m.start()] + (m[2] if (job and job[1] == "8") or (at and level >= int(at[1])) else m[3] or "") + text[m.end():]
    if "<" in text:
        sys.exit(f"技能说明里有不认识的标记：{text[:80]}")
    return re.sub(r"\s*[\r\n]+\s*", " / ", text.replace("\u3000", " ").replace("％", "%")).strip(), marks


def effect(name, text):
    """说明里写明的数值，没写的留空。"""
    def number(pattern):
        m = re.search(pattern, text)
        return "" if not m else "1" if m[1] == "一" else m[1]
    progress, quality = number(r"制作效率：(\d+)"), number(r"加工效率：(\d+)")
    if both := number(r"(?<!制作)(?<!加工)效率：(\d+)"):
        kinds = bool(re.search("作业进展|作业大幅进展", text)), bool(re.search("提高制品品质|提高品质", text))
        if not any(kinds):
            sys.exit(f"看不出“{name}”加的是进展还是品质：{text}")
        progress, quality = both if kinds[0] else progress, both if kinds[1] else quality
    if "可提升制品最大品质的100%" in text:
        quality = "max"
    durability = number(r"耐久消耗：(\d+)") or ("0" if "不消耗耐久" in text else "5" if "耐久度消耗量减半" in text else "10" if "消耗耐久" in text else "")
    percent = "100" if "令下一次作业不消耗耐久" in text else number(r"(?:效果提升|效率提高|消耗量减少)(\d+)%")
    restore = "max" if "恢复全部耐久" in text else number(r"恢复(\d+)点耐久")
    return [progress, quality, durability, number(r"成功率：(\d+)%"), number(r"(\d+)次作业内有效") or number(r"持续时间：(一|\d+)次作业"), number(r"持续时间：(\d+)秒"), percent,
            number(r"连击中消耗制作力：(\d+)"), number(r"最多可使用(\d+)次"), restore, number(r"恢复(\d+)点制作力"), number(r"追加效果：内静的积累档数\+(\d+)"),
            number(r"连击效果：内静的积累档数\+(\d+)"), number(r"每上升1档效率提升(\d+)"), number(r"（最大(\d+)）"), "不会消耗一次作业时间" in text]


if LOCAL:
    from english_effects import plain, effect

_, note = load("ActionTransient"); note = {int(r[0]): r[1] for r in note}
for i, text in note.items():
    if ("crafting for cosmic exploration" in text.lower() if LOCAL else "仅限在探索任务的制作中使用" in text) and i not in (ACT_MIRACLE, ACT_STEADY):
        print(f"提醒：有新的任务技能“{next((r[1] for r in ac if r[0] == str(i)), '')}”（编号 {i}），还没有导出：{plain(text, 0)[0]}")
about, effects = {int(r[0]): r[ah["Description"]] for r in ca}, []
for a in out:
    raw, start = (about if a[0] >= 100000 else note).get(a[0], ""), max(1, a[2])
    for level in [start, *sorted(m for m in plain(raw, 0)[1] if m > start)]:
        text = plain(raw, level)[0]
        effects.append([a[0], a[1], level, *effect(a[1], text), text])
write("action_effects.tsv", "id name level progress quality durability success turns seconds percent combo_cp uses restore_durability restore_cp inner_quiet combo_inner_quiet per_inner_quiet max_efficiency free text".split(), effects)

# 同一技能在八个职业下的编号，按刻木…烹调排列。制作技能表里直接列着；增益类按名称加职业对上；任务技能各职业共用
JOBS = "CRP BSM ARM GSM LTW WVR ALC CUL".split()
own = {(r[1], int(r[xh["ClassJob"]])): int(r[0]) for r in ac if r[1] and 8 <= int(r[xh["ClassJob"]]) <= 15}
craft_row, ids = {int(r[0]): r for r in ca}, []
for a in out:
    if a[0] >= 100000:
        ids.append([int(craft_row[a[0]][ah[j]]) for j in JOBS])
    elif a[0] in (ACT_MIRACLE, ACT_STEADY):
        ids.append([a[0]] * 8)
    else:
        ids.append([own[a[1], 8 + j] for j in range(8)])
assert all(a[0] == i[0] and all(i) for a, i in zip(out, ids))
write("action_ids.tsv", [j.lower() for j in JOBS], ids)

# 每个职业看到的图标编号，行和上面对齐；图从玩家自己的游戏文件里读
act_row = {int(r[0]): r for r in ac}
write("action_icons.tsv", [j.lower() for j in JOBS], [[int(craft_row[i][ah["Icon"]] if i >= 100000 else act_row[i][xh["Icon"]]) for i in row] for row in ids])

# 掌握要做职业任务才学得到。奖励那一栏没有列名，按内容认：八个职业的掌握都在里面的那一栏
_, quests = load("Quest")
learn = next(i for i in ids if i[0] == 4574)
col = next(c for c in range(len(quests[0])) if {str(a) for a in learn} <= {r[c] for r in quests})
write("manipulation_quests.tsv", [j.lower() for j in JOBS], [[next(int(r[0]) for r in quests if r[col] == str(a)) for a in learn]])

if LOCAL:
    origin = {"source": "FFXIV GL local sqpack", "language": "en", "names": "zh-CN / en"}
else:
    with open(os.path.join(SRC, "SHA")) as f:
        sha, version = (f.read().split() + [""])[:2]
    origin = {"source": "thewakingsands/ffxiv-datamining-cn", "commit": sha}
json.dump({**origin, "game_version": version,
           "top_level": top, "recipes": stat["全部"], "expert": stat["高难"], "specialist": stat["限定专家"]},
          open(os.path.join(OUT, "version.json"), "w", newline="\n"), indent=2)
