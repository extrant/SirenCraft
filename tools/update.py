"""版本更新流水线：下载新数据 -> 导出 -> 列出变化 -> 自检 -> 补练 -> 新旧对局 -> 没退步才换网。

用法: python -X utf8 -I tools/update.py [选项]
  --check            只看有没有新版本、有哪些变化，不补练、不改任何东西
  --minutes 20       补练多少分钟；--threads 用几个线程（默认留 4 个给别的程序）
  --force            数据没有变化也补练
  --net 文件         不补练，直接拿这张网来考
  --keep-net         只更新数据，不补练也不换网
  --commit 提交号    用指定的数据版本，默认最新
  --work 目录        中间文件放哪，默认 .update（可以随时删）
  --dry-run          走完全部流程，但最后不替换

数据和网分开把关：数据是事实，自检通过就换；网要在新数据上对局，没退步才换。
换之前先备份到 backup/，换完再自检一遍，不通过就还原。每次都写一份报告到 backup/。
只用到 Python 标准库和 dotnet。只读公开的解包数据，不碰游戏。
"""
import argparse
import concurrent.futures
import csv
import datetime
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DATA = os.path.join(ROOT, "data")
REPO = "thewakingsands/ffxiv-datamining-cn"
CLI = os.path.join(ROOT, "src/SirenCraft.Cli/bin/Release/net10.0/sirencraft.dll")
TRAIN = os.path.join(ROOT, "tools/train/bin/Release/net10.0/train.dll")
# 由 build_data.py 生成的表；其余（球色概率、配装方案、代表配方）是人工整理的，照抄
GENERATED = ["rlvl.tsv", "level_adjust.tsv", "recipes.tsv", "items.tsv", "consumables.tsv", "gear.tsv", "materia.tsv", "actions.tsv", "action_effects.tsv", "action_ids.tsv", "action_icons.tsv", "missions.tsv", "manipulation_quests.tsv", "version.json"]
CONDITIONS = "Normal Good Excellent Poor Centered Sturdy Pliant Malleable Primed GoodOmen Robust".split()


class Stop(Exception):
    """要人来处理的情况：说清原因后停下，什么都不替换。"""


report = []


def say(text=""):
    print(text, flush=True)
    report.append(text)


def fetch(url):
    for attempt in range(4):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "data-updater"}), timeout=60) as r:
                return r.read()
        except OSError as e:
            if attempt == 3:
                raise Stop(f"下载失败：{url}（{e}）")
            time.sleep(2 * (attempt + 1))


def rows(directory, name):
    with open(os.path.join(directory, name), encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f, delimiter="\t"))


def run(*command, show=False):
    """运行一条命令，返回（返回值，输出）。show 时边跑边显示。"""
    p = subprocess.Popen(command, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    lines = []
    for line in p.stdout:
        lines.append(line.rstrip())
        if show and not line.startswith("    "):
            print("  " + line.rstrip()[:300], flush=True)
    return p.wait(), lines


# ---- 1. 下载 ----
def latest(commit):
    if commit:
        c = json.loads(fetch(f"https://api.github.com/repos/{REPO}/commits/{commit}"))
    else:
        c = json.loads(fetch(f"https://api.github.com/repos/{REPO}/commits?per_page=1"))[0]
    m = re.search(r"\d{4}\.\d\d\.\d\d\.\d{4}\.\d{4}", c["commit"]["message"])
    if not m:
        raise Stop(f"数据仓库最新提交没有写游戏版本：{c['commit']['message'][:80]}")
    return c["sha"], m.group()


def download(sha, version, target):
    """只下载导出用到的表，逐个核对 git 的内容校验值；已经下过且没坏的不再下。"""
    source = open(os.path.join(ROOT, "tools/build_data.py"), encoding="utf-8").read()
    names = sorted({n + ".csv" for n in re.findall(r'load\("(\w+)"\)', source)})
    tree = {x["path"]: x["sha"] for x in json.loads(fetch(f"https://api.github.com/repos/{REPO}/git/trees/{sha}"))["tree"]}
    missing = [n for n in names if n not in tree]
    if missing:
        raise Stop(f"数据仓库里少了这些表，可能改名了：{', '.join(missing)}")
    os.makedirs(target, exist_ok=True)

    def digest(body):
        return hashlib.sha1(b"blob %d\0" % len(body) + body).hexdigest()

    def one(name):
        path = os.path.join(target, name)
        if os.path.exists(path):
            with open(path, "rb") as f:
                if digest(f.read()) == tree[name]:
                    return 0
        body = fetch(f"https://raw.githubusercontent.com/{REPO}/{sha}/{name}")
        if digest(body) != tree[name]:
            raise Stop(f"{name} 下载后内容校验不对")
        with open(path, "wb") as f:
            f.write(body)
        return len(body)

    with concurrent.futures.ThreadPoolExecutor(6) as pool:
        size = sum(pool.map(one, names))
    with open(os.path.join(target, "SHA"), "w") as f:
        f.write(f"{sha}\n{version}\n")
    say(f"- 数据表 {len(names)} 张，新下载 {size / 1e6:.0f} MB，内容校验全部一致")


# ---- 2. 导出 ----
def export(source, target):
    shutil.rmtree(target, ignore_errors=True)
    os.makedirs(os.path.join(target, "solver"))
    for name in os.listdir(DATA):
        if name not in GENERATED and os.path.isfile(os.path.join(DATA, name)):
            shutil.copy2(os.path.join(DATA, name), target)
    shutil.copy2(os.path.join(DATA, "solver/expert.net"), os.path.join(target, "solver"))
    code, out = run(sys.executable, "-X", "utf8", "-I", os.path.join(ROOT, "tools/build_data.py"), source, target)
    if code:
        raise Stop("导出失败，多半是表的列变了，要改 tools/build_data.py：\n" + "\n".join(out[-6:]))
    for line in out:
        if line.startswith("提醒："):
            say("- **" + line + "**")


def estimate_odds(target):
    """高难配方出现没见过的球色组合时，客户端里没有概率，先按已有组合的平均值估一行，让求解器能用。"""
    level = {r["rlvl"]: r for r in rows(target, "rlvl.tsv")}
    used = {int(level[r["rlvl"]]["conditions"]) for r in rows(target, "recipes.tsv") if r["expert"] == "1"} - {15}
    known = {int(r["flags"]): [float(r[c]) for c in CONDITIONS] for r in rows(target, "condition_odds.tsv")}
    new = sorted(used - set(known))
    if not new:
        return []
    if max(new) >> len(CONDITIONS):
        raise Stop(f"出现了没见过的球色（组合 {new}），要先在模拟器里加上它的效果")
    path = os.path.join(target, "condition_odds.tsv")
    with open(path, encoding="utf-8") as f:
        text = f.read().rstrip("\n")
    for flags in new:
        share = [0.0] * len(CONDITIONS)
        for i in range(1, len(CONDITIONS)):
            if flags >> i & 1:
                seen = [v[i] for v in known.values() if v[i] > 0]
                share[i] = sum(seen) / len(seen) if seen else 10
        scale = min(1, 75 / max(1, sum(share)))
        cells = [round(x * scale) for x in share]
        cells[0] = 100 - sum(cells)
        text += "\n" + "\t".join(map(str, [flags, *cells]))
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text + "\n")
    return new


# ---- 3. 变化 ----
def changes(old, new):
    """列出和求解有关的变化。返回（有没有变化，要不要补练）。"""
    def index(directory, name, key):
        return {tuple(r[k] for k in key): r for r in rows(directory, name)}

    any_change = train = False
    tables = [("recipes.tsv", ["id"], "配方", True), ("rlvl.tsv", ["rlvl"], "配方等级参数", True), ("actions.tsv", ["id"], "技能", True), ("gear.tsv", ["item"], "生产装备", True),
              ("consumables.tsv", ["item", "hq"], "食物药品", False), ("materia.tsv", ["item"], "魔晶石", False), ("level_adjust.tsv", ["level"], "等级换算", True)]
    for name, key, label, matters in tables:
        a, b = index(old, name, key), index(new, name, key)
        added, gone = [k for k in b if k not in a], [k for k in a if k not in b]
        # 装备会随版本出新，列名多了少了也算变化
        changed = [k for k in b if k in a and a[k] != b[k]]
        if not (added or gone or changed):
            continue
        any_change = True
        train |= matters
        show = lambda keys, t: "、".join(dict.fromkeys((t[k].get("name") or k[0]) for k in keys[:200])).split("、")
        def names(keys, t):
            x = show(keys, t)
            return "、".join(x[:6]) + ("…" if len(x) > 6 else "")
        say(f"- {label}：新增 {len(added)}，改动 {len(changed)}，删除 {len(gone)}" + (f"。新增：{names(added, b)}" if added else "") + (f"。改动：{names(changed, b)}" if changed else ""))
    return any_change, train


def skill_changes(old, new):
    """技能的增减、等级、消耗和说明文字，有一处不同就列出来。返回列出的条数。"""
    def table(directory, name, key):
        path = os.path.join(directory, name)
        return {tuple(r[k] for k in key): r for r in rows(directory, name)} if os.path.exists(path) else None

    found = []
    a, b = table(old, "actions.tsv", ["id"]), table(new, "actions.tsv", ["id"])
    note = {}
    for r in (table(new, "action_effects.tsv", ["id", "level"]) or {}).values():
        note[r["id"]] = r["text"]
    for k in b:
        if k not in a:
            found.append(f"**新技能 {b[k]['name']}**（编号 {k[0]}，{b[k]['level']} 级，制作力 {b[k]['cp']}）：{note.get(k[0]) or '说明是空的'}")
    for k in a:
        if k not in b:
            found.append(f"**没有了 {a[k]['name']}**（编号 {k[0]}）：可能删掉了，也可能换了编号")
        else:
            for column, label in (("name", "名称"), ("level", "等级"), ("cp", "制作力"), ("specialist", "专家专用")):
                if a[k][column] != b[k][column]:
                    found.append(f"**{a[k]['name']}** {label}：{a[k][column]} → {b[k][column]}")
    x, y = table(old, "action_effects.tsv", ["id", "level"]), table(new, "action_effects.tsv", ["id", "level"])
    if not y:
        raise Stop("技能效果表为空或缺失，无法核对技能")
    if x is None:
        say("- 旧数据里没有技能说明，这次只能靠自检核对效果")
    else:
        for k in sorted(set(x) | set(y), key=lambda k: (int(k[0]), int(k[1]))):
            if (k[0],) not in a or (k[0],) not in b:
                continue
            was, now = x.get(k), y.get(k)
            if was != now and was and now and was["text"] == now["text"]:
                fields = ", ".join(c for c in now if now[c] != was[c])
                found.append(f"**{now['name']}** {k[1]} 级起的解析结果变了：{fields}")
            elif not was or not now or was["text"] != now["text"]:
                found.append(f"**{(now or was)['name']}** {k[1]} 级起的说明\n    - 旧：{was['text'] if was else '没有这一段'}\n    - 新：{(now['text'] or '空的') if now else '没有这一段'}")
    if found:
        say(f"\n### 技能变了 {len(found)} 处\n")
        for line in found:
            say("- " + line)
        say("")
    return len(found)


def reminders(target):
    """不影响继续，但要人补的资料。"""
    gear = rows(target, "gear.tsv")
    with open(os.path.join(target, "gearsets.json"), encoding="utf-8") as f:
        text = f.read()
    top = max(int(g["ilvl"]) for g in gear)
    used = max(int(x) for x in re.findall(r'\["[^"]+", (\d+),', text))
    if top > used:
        say(f"- 提醒：最好的生产装备已到品级 {top}，`gearsets.json` 里的配装方案最高 {used}，补上新方案后再练一次会更准")


# ---- 4. 替换 ----
def swap(source, names, backup):
    for name in names:
        kept = os.path.join(backup, name)
        os.makedirs(os.path.dirname(kept), exist_ok=True)
        shutil.copy2(os.path.join(DATA, name), kept)
    for name in names:
        shutil.copy2(os.path.join(source, name), os.path.join(DATA, name))


trial = False  # 编译出来的程序里打包的是不是还没换上的新数据


def build(*projects, data=None):
    """技能数值和满级打包在程序里：data 填新数据的目录，就按新数据试算。每次都从头编译，免得留着上一份数据。"""
    global trial
    trial = data is not None
    for p in projects:
        code, out = run("dotnet", "build", os.path.join(ROOT, p), "-c", "Release", "-v", "q", "--nologo", "--no-incremental", *([f"-p:SkillData={os.path.abspath(data)}"] if data else []))
        if code:
            raise Stop(f"{p} 编译失败：\n" + "\n".join(sorted({x for x in out if "error" in x})[:5]))


def selftest(directory):
    code, out = run("dotnet", CLI, "selftest", "--data", directory)
    return code == 0, out


def main():
    a = argparse.ArgumentParser(add_help=False)
    a.add_argument("--check", action="store_true"); a.add_argument("--force", action="store_true"); a.add_argument("--dry-run", action="store_true"); a.add_argument("--keep-net", action="store_true"); a.add_argument("--skills-checked", action="store_true")
    a.add_argument("--minutes", type=float, default=20); a.add_argument("--threads", type=int, default=max(1, (os.cpu_count() or 4) - 4))
    a.add_argument("--net"); a.add_argument("--commit"); a.add_argument("--work", default=os.path.join(ROOT, ".update")); a.add_argument("--scale", default="1")
    a.add_argument("-h", "--help", action="store_true")
    o = a.parse_args()
    if o.help:
        print(__doc__)
        return 0
    started = time.time()
    with open(os.path.join(DATA, "version.json"), encoding="utf-8") as f:
        current = json.load(f)
    say(f"# 版本更新 {datetime.date.today()}\n")
    sha, version = latest(o.commit)
    say(f"现在用的数据：{current['game_version']}；数据仓库：{version}")
    fresh = sha == current["commit"]
    if fresh and not (o.force or o.net):
        say("已经是最新，没有要做的。想照样补练就加 --force")
        return 0

    say("\n## 数据")
    csvs, data = os.path.join(o.work, "csv"), os.path.join(o.work, "data")
    download(sha, version, csvs)
    export(csvs, data)
    guessed = estimate_odds(data)
    if guessed:
        say(f"- **{len(guessed)} 种新的球色组合没有实测概率**，先用平均值估计：{guessed}。请多做几局，用实机记录修正 `condition_odds.tsv`")
    changed, matters = changes(DATA, data)
    return validate_update(o, started, current, version, data, fresh, changed or bool(guessed), matters)


def validate_update(o, started, current, version, data, fresh, changed, matters):
    """共用已导出数据的技能核对、试编译、验收和回滚流程。"""
    skills = skill_changes(DATA, data)
    changed |= skills > 0
    if not changed:
        say("- 和求解有关的内容没有变化")
    reminders(data)
    if o.check:
        if skills:
            say("- 技能变了，正式更新时会停下，等模拟器改好")
        return 0
    present = {x["id"] for x in rows(data, "actions.tsv")}
    lost = [r["name"] for r in rows(DATA, "actions.tsv") if r["id"] not in present]
    if lost and not o.skills_checked:
        raise Stop(f"这些技能没有了：{'、'.join(lost)}。确实删掉了就加 --skills-checked 再跑，求解器会自动不用它；只是换了编号的话，先改 ActionInfo.cs 里的编号")

    build("src/SirenCraft.Cli", "tools/train", data=data)
    ok, out = selftest(data)
    say(f"- 新数据自检：{out[-1] if out else '没有输出'}")
    for line in out:
        if line.startswith("求解器还不会用"):
            say(f"- **{line}**")
    if not ok:
        raise Stop("自检没通过，规则或技能可能改了，要先改代码：\n" + "\n".join([x for x in out if x.startswith("失败")] or out[-6:])[:2000])
    if skills and not o.skills_checked:
        raise Stop("数值会自动跟着新数据走，但上面这些变化里可能有数值以外的规则，也可能有新技能，这些要改模拟器。逐条看过、该改的改完，再加 --skills-checked 跑一遍；新技能没写进去也能更新，只是求解器不会用")

    replace = GENERATED + ["condition_odds.tsv"] if changed or not fresh else []
    passed = False
    if not o.keep_net and (o.net or o.force or matters):
        candidate = o.net
        if not candidate:
            say(f"\n## 补练\n从现在的网接着练 {o.minutes:g} 分钟，{o.threads} 个线程")
            code, out = run("dotnet", TRAIN, "run", os.path.join(o.work, "net"), "--data", data, "--from", os.path.join(DATA, "solver/expert.net"), "--minutes", str(o.minutes), "--threads", str(o.threads), show=True)
            progress = [x for x in out if "分 样本" in x]
            if code or not progress:
                raise Stop("补练失败：\n" + "\n".join(out[-6:]))
            say("```\n" + "\n".join([progress[0], progress[-1]]) + "\n```")
            candidate = os.path.join(o.work, "net", "expert.net")
        say("\n## 新旧对局")
        code, out = run("dotnet", TRAIN, "match", os.path.join(DATA, "solver/expert.net"), candidate, "--data", data, "--old-data", DATA, "--threads", str(o.threads), "--scale", o.scale, "--out", os.path.join(o.work, "match.tsv"))
        say("```\n" + "\n".join(out) + "\n```")
        if code not in (0, 3):
            raise Stop("对局程序出错")
        passed = code == 0
        if passed:
            # 换之前先用新网自检：不过就只留旧网，新数据照常更新
            shutil.copy2(candidate, os.path.join(data, "solver/expert.net"))
            passed, out = selftest(data)
            say(f"- 新网自检：{out[-1] if out else '没有输出'}")
            if passed:
                replace.append("solver/expert.net")
            else:
                shutil.copy2(os.path.join(DATA, "solver/expert.net"), os.path.join(data, "solver/expert.net"))
                say("\n".join([x for x in out if x.startswith("失败")][:5]) + f"\n- 对局没退步，但自检没过，先不换。新网留在 `{candidate}`，查清后加 --net 指定它再跑，不用重练")

    say("\n## 结果")
    say("- 数据：" + (f"更新到 {version}" if changed else "没有变化"))
    say("- 网络：" + ("没退步，自检也通过，换上新网" if passed else "保留旧网"))
    if o.dry_run:
        say("- 试运行，实际没有替换")
    elif replace:
        backup = os.path.join(ROOT, "backup", f"{current['game_version'][:10]}-{datetime.datetime.now():%Y%m%d-%H%M%S}")
        swap(data, replace, backup)
        ok, out = selftest(DATA)
        if not ok:
            swap(backup, replace, os.path.join(o.work, "rejected"))
            raise Stop("换上后自检没通过，已经还原：" + (out[-1] if out else ""))
        say(f"- 换上后自检：{out[-1]}；旧文件在 `{os.path.relpath(backup, ROOT)}`".replace("\\", "/"))
        build("src/SirenCraft.Cli", "plugin/SirenCraft.Plugin")
        say("- 插件已重新编译，在游戏里重新加载后生效")
    say(f"- 用时 {(time.time() - started) / 60:.0f} 分钟")
    return 0


def save_report():
    if len(report) < 5 or "--check" in sys.argv:
        return
    path = os.path.join(ROOT, "backup", f"更新-{datetime.datetime.now():%Y-%m-%d-%H%M}.md")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(report) + "\n")
    print("报告：" + path)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        result = main()
    except Stop as e:
        say(f"\n**停下，什么都没有替换。** {e}")
        result = 1
    finally:
        if trial:
            build("src/SirenCraft.Cli", "tools/train")
    save_report()
    sys.exit(result)
