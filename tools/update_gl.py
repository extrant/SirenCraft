"""国际服的版本更新流水线：从本机客户端导出 -> 列出变化 -> 自检 -> 补练 -> 新旧对局 -> 没退步才换网。

用法: python -X utf8 -I tools/update_gl.py [选项]
  --check            只看有没有新版本、有哪些变化，不补练、不改任何东西
  --minutes 20       补练多少分钟；--threads 用几个线程（默认留 4 个给别的程序）
  --force            数据没有变化也补练
  --net 文件         不补练，直接拿这张网来考
  --keep-net         只更新数据，不补练也不换网
  --skills-checked   已逐项核对技能变化并修正模拟器后继续，仍会运行自检
  --game 目录        游戏根目录或 game 目录，默认读取 XIVLauncher 配置
  --work 目录        中间文件放哪，默认 .update（可以随时删）
  --dry-run          走完全部流程，但最后不替换

数据从哪来和国服不同，其余步骤直接用 tools/update.py 里的。只读本机游戏文件，不联网取数据。
需要国际服 Dalamud 的 Lumina.dll，默认在 XIVLauncher 的目录里找，放在别处就设 DALAMUD_HOME。
"""
import argparse
import datetime
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.dont_write_bytecode = True
from update import DATA, GENERATED, ROOT, Stop, build, estimate_odds, run, save_report, say  # noqa: E402
import update as cn  # noqa: E402


def game_directory(path):
    if not path:
        config = Path(os.environ["APPDATA"]) / "XIVLauncher/launcherConfigV3.json"
        if config.exists():
            path = json.loads(config.read_text(encoding="utf-8-sig")).get("GamePath")
    if not path:
        raise Stop("请用 --game 指定国际服游戏目录")
    game = Path(path).resolve()
    if (game / "game/sqpack").is_dir():
        game /= "game"
    if not (game / "sqpack").is_dir() or not (game / "ffxivgame.ver").is_file():
        raise Stop("找不到 sqpack 或 ffxivgame.ver，请核对 --game")
    return game


def export(game, target):
    os.makedirs(os.path.join(target, "solver"))
    for name in os.listdir(DATA):
        if name not in GENERATED and os.path.isfile(os.path.join(DATA, name)):
            shutil.copy2(os.path.join(DATA, name), target)
    shutil.copy2(os.path.join(DATA, "solver/expert.net"), os.path.join(target, "solver"))
    code, out = run(sys.executable, "-B", "-X", "utf8", "-I", os.path.join(ROOT, "tools/build_data.py"), "--local", target, str(game))
    if code:
        raise Stop("导出失败，请核对本机表结构和英文技能说明：\n" + "\n".join(out[-6:]))
    for line in out:
        if line.startswith("提醒："):
            say("- **" + line + "**")


def changes(old, new):
    changed, matters = cn.changes(old, new)
    for name, label in [("action_ids.tsv", "职业技能映射"), ("missions.tsv", "宇宙任务"), ("action_icons.tsv", "技能图标"), ("manipulation_quests.tsv", "掌握职业任务")]:
        if (Path(old) / name).read_text(encoding="utf-8") != (Path(new) / name).read_text(encoding="utf-8"):
            changed = True
            say(f"- {label}：有改动")
    return changed, matters


def main():
    a = argparse.ArgumentParser(add_help=False)
    a.add_argument("--check", action="store_true"); a.add_argument("--force", action="store_true"); a.add_argument("--dry-run", action="store_true"); a.add_argument("--keep-net", action="store_true")
    a.add_argument("--skills-checked", action="store_true")
    a.add_argument("--minutes", type=float, default=20); a.add_argument("--threads", type=int, default=max(1, (os.cpu_count() or 4) - 4))
    a.add_argument("--net"); a.add_argument("--game"); a.add_argument("--work", default=os.path.join(ROOT, ".update")); a.add_argument("--scale", default="1")
    a.add_argument("-h", "--help", action="store_true")
    o = a.parse_args()
    if o.help:
        print(__doc__)
        return 0
    started = time.time()
    with open(os.path.join(DATA, "version.json"), encoding="utf-8") as f:
        current = json.load(f)
    say(f"# 国际服版本更新 {datetime.date.today()}\n")
    o.work = os.path.abspath(o.work)
    game = game_directory(o.game)
    version = (game / "ffxivgame.ver").read_text().strip()
    say(f"现在用的数据：{current['game_version']}；本机国际服：{version}")
    build("tools/LocalExport")
    os.makedirs(o.work, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=o.work) as data:
        return update(o, started, current, game, version, data)


def update(o, started, current, game, version, data):
    say("\n## 数据")
    export(game, data)
    with open(os.path.join(data, "version.json"), encoding="utf-8") as f:
        fresh = json.load(f) == current
    guessed = estimate_odds(data)
    if guessed:
        say(f"- **{len(guessed)} 种新的球色组合没有实测概率**，先用平均值估计：{guessed}。请多做几局，用实机记录修正 `condition_odds.tsv`")
    changed, matters = changes(DATA, data)
    try:
        return cn.validate_update(o, started, current, version, data, fresh, changed or bool(guessed), matters)
    finally:
        # 试运行、检查失败或不需要更新时，恢复工具内嵌的正式数据。
        if cn.trial:
            build("src/SirenCraft.Cli", "tools/train")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        result = main()
    except Stop as e:
        say(f"\n**停下，什么都没有替换。** {e}")
        result = 1
    save_report()
    sys.exit(result)
