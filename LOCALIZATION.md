输入 `/sirencraft` 在首行切换语言，设置立即保存。也可使用 `/sirencraft lang zh-cn`、`zh-tw`、`en`、`ja`、`ko`。语言只影响游戏内插件窗口和命令帮助，安装器简介、日志、离线命令行和 IPC 仍沿用原文。

- 简体中文沿用上游名称。英文和日文通过 Lumina 按 ID 从本机客户端读取技能及配方成品名。
- 繁中和韩文词表来自 [繁体中文客户端表](https://github.com/thewakingsands/ffxiv-datamining-tc) 和 [韩国客户端表](https://github.com/Ra-Workspace/ffxiv-datamining-ko/tree/refactor/csv)，使用 Item、Action、CraftAction、Addon 和 Status。游戏数据及名称归 SQUARE ENIX 所有。
- 繁中原始表缺少 488 个成品名、Action 46843 和 Addon 14218，暂用对应简中名称转繁体。后续更新时优先用新版表覆盖。未收录的新物品在缺少区域译名时显示英文。
- 在 `plugin/SirenCraft.Plugin/Locale` 维护译文。UI.txt 每行依次为键、简中、繁中、英文、日文、韩文，以竖线分隔。Regional.tsv 的列依次为表名、行 ID、繁中、韩文。两份资源随 DLL 内嵌，修改后需重新编译。
- 运行 `python -X utf8 -I tools/check_locale.py` 检查占位符、键和词条覆盖率。合入国际服导出工具并构建 LocalExport 后可追加本地 sqpack 路径，核对日英制作状态名称。
