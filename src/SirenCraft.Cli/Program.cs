using System.Diagnostics;
using System.Text;
using SirenCraft.Core;
using SirenCraft.Solver;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;
try
{
    if (args.Length == 0) { Help(); return 0; }
    var o = new Options(args.Skip(1));
    var data = new GameData(o["data"]);
    switch (args[0])
    {
        case "presets": Presets(data, o); return 0;
        case "suite": foreach (var (id, kind, note) in data.Suite) Console.WriteLine($"{Line(data, data.Recipes[id])}  {note}"); return 0;
        case "find": Find(data, o); return 0;
        case "food": foreach (var c in data.Consumables.Where(c => o.Rest.Count == 0 || c.Name.Contains(o.Rest[0]))) Console.WriteLine($"{(c.IsPotion ? "药品" : "食物")} {c.Label}  作业 {c.CraftPct}%≤{c.CraftMax}  加工 {c.ControlPct}%≤{c.ControlMax}  制作力 {c.CPPct}%≤{c.CPMax}"); return 0;
        case "info": Setup.From(data, o).Print(); return 0;
        case "run": return Run(Setup.From(data, o), o);
        case "bench": return Bench(Setup.From(data, o), o);
        case "play": return Play(Setup.From(data, o), o);
        case "solve": Console.WriteLine(SirenCraft.Solver.SolveService.Load(data.Directory).Solve(Console.In.ReadToEnd())); return 0;
        case "log": Log(data, o); return 0;
        case "selftest": return SelfTest.Run(data, args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null);
        default: Help(); return 2;
    }
}
catch (Exception e) when (e is ArgumentException or FormatException or NotSupportedException or IOException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

static void Log(GameData data, Options o)
{
    if (o.Rest.Count == 0) throw new ArgumentException("要写记录文件，例如 records\\2026-12.jsonl");
    var all = CraftLog.Read(o.Rest[0]).ToArray();
    string Head(CraftRecord x) => $"{x.Time.ToLocalTime():MM-dd HH:mm}  {(data.Recipes.TryGetValue(x.Recipe, out var r) ? r.Name : "?")}（{x.Recipe}）  {x.Craftsmanship}/{x.Control}/{x.Cp}{(x.Specialist ? " 专家" : "")}  {x.Outcome} 品质 {x.Quality}/{x.MaxQuality}  {x.Steps.Count} 步  观察 {x.Steps.Count(s => s.Action == CraftAction.Observe)}{(x.Unexplained > 0 ? $"  没认出 {x.Unexplained}" : "")}{(x.FromStart ? "" : "  中途接手")}{(x.Auto ? "  自动" : "")}";
    if (o.Rest.Count == 1) { for (var i = Math.Min(20, all.Length); i > 0; i--) Console.WriteLine($"{i,3}  {Head(all[^i])}"); return; }
    var n = int.Parse(o.Rest[1]);
    if (n < 1 || n > all.Length) throw new ArgumentException($"一共 {all.Length} 局");
    var x = all[^n];
    Console.WriteLine($"{Head(x)}\n{(x.App == null ? "旧版插件" : $"{x.App}  目标 {x.Goal}  专家技能{(x.UseSpecialist ? "可用" : "不用")}")}  图纸 {x.DelineationsBefore}→{x.DelineationsAfter}{(x.Notice == null ? "" : $"  提醒：{x.Notice}")}");
    var (seen, k) = (Condition.Normal, 0);
    foreach (var s in x.Steps)
    {
        string Name(CraftAction a) => a == CraftAction.None ? "没认出" : ActionInfo.Of(a).Name;
        Console.WriteLine($"{++k,3} [{Labels.NameOf(seen)}] {Name(s.Action)}{(s.Success || s.Action == CraftAction.None ? "" : "（失败）")}{(s.Suggested == s.Action || s.Suggested == CraftAction.None ? "" : $"（建议 {Name(s.Suggested)}）")}{(s.Chance > 0 ? $"  把握 {s.Chance:P1}" : "")}{(x.App == null ? "" : $"  → 进展 {s.Progress} 品质 {s.Quality} 耐久 {s.Durability} 制作力 {s.Cp}")}");
        seen = s.Next;
    }
}

static void Help() => Console.WriteLine("""
    用法: dotnet sirencraft.dll <命令> [参数]
      presets                       列出内置配装（装备、食药后、专家后的三维）
      suite                         列出代表配方
      find <名称> [--kind 普通|专家|高难] [--job 职业]
      food [名称]                   列出食物与药品
      info <配方>                   配方参数与当前人物属性
      run <配方> --actions a,b,c    执行一次，逐步打印
      bench <配方> --actions a,b,c  反复执行固定手法，统计成功率与品质 (-n 次数)
      play <配方>                   手动逐步制作
      log <记录文件> [倒数第几局]    看游戏里记下的制作；不写第几局就列出最近 20 局
      selftest [--data 目录]         自检；所有命令都可以用 --data 换一份数据
    人物参数:
      --preset high                 内置配装，默认 high，自带推荐食药
      --stats 5811/5461/649         自定三维（不含食药和专家），不带食药
      --level 90  --specialist      等级（默认满级）、专家身份
      --food 名称|无  --potion 名称|无   例: --food "椒麻鳗鱼 HQ"
      --enhanced 1|0                主手的高品质 1.75 倍，默认随配装
      --hq all|1,0,2                使用的 HQ 素材
      --seed 数字  --condition 状态,状态,…  （run 用：指定从首次作业起每一步的制作状态）
    配方可写编号或名称；技能可写中文名、英文名或编号。
    """);

static string Line(GameData data, Recipe r)
{
    var lv = data.LevelRow(r, Resources.TopLevel);
    return $"{r.Id} {r.Name} [{r.Kind}] {r.JobName} {lv.Level}级{new string('★', lv.Stars)} 难度{lv.Difficulty * r.DifficultyFactor / 100} 品质{(long)lv.Quality * r.QualityFactor / 100} 耐久{lv.Durability * r.DurabilityFactor / 100}";
}

static void Presets(GameData data, Options o)
{
    foreach (var g in GearSet.Load(data, 0))
    {
        Console.WriteLine($"{g.Id,-15} {g.Name}｜{g.Tier}");
        Console.WriteLine($"{"",16}装备 {g.Stats}  食药后 {g.ToCrafter().Total}  再加专家 {g.ToCrafter(specialist: true).Total}");
        Console.WriteLine($"{"",16}{g.Food.Label}{(g.Potion is null ? "" : " + " + g.Potion.Label)}{(g.EnhancedGood ? "  高品质 1.75 倍" : "")}{(g.Published is { } p ? $"  来源公布 {p}" : "  由物品数据算出，无公布值")}");
    }
}

static void Find(GameData data, Options o)
{
    var hits = data.Recipes.Values.Where(r => (o.Rest.Count == 0 || r.Name.Contains(o.Rest[0])) && (o["kind"] is not { } k || r.Kind == k) && (o["job"] is not { } j || r.JobName.StartsWith(j))).OrderByDescending(r => r.Id).ToList();
    foreach (var r in hits.Take(40)) Console.WriteLine(Line(data, r));
    Console.WriteLine($"共 {hits.Count} 个{(hits.Count > 40 ? "，只显示前 40 个" : "")}");
}

static void PrintStep(CraftSpec s, CraftAction a, bool success, CraftState st)
    => Console.WriteLine($"  {ActionInfo.Of(a).Name}{(success ? "" : "（失败）")} -> {st}");

static string Result(CraftSpec s, CraftState st) => Simulator.Outcome(s, st) switch
{
    CraftOutcome.Completed => $"制作成功，品质 {st.Quality}/{s.MaxQuality}" + (s.Tiers.Low > 0 ? $"，收藏价值 {st.Quality / 10}，第 {s.TierOf(st.Quality)} 档" : $"，HQ 概率 {CraftFactory.HqPercent(st.Quality, s.MaxQuality)}%"),
    CraftOutcome.BelowRequirement => $"未达要求，品质 {st.Quality}，需要 {s.MinimumQuality}",
    CraftOutcome.Broken => "耐久归零，制作失败",
    _ => "尚未完成",
};

static int Run(Setup x, Options o)
{
    x.Print();
    var s = x.Spec;
    var fixedConditions = o["condition"]?.Split(',', '，').Select(Text.ParseCondition).ToArray();
    var rng = new Rng(ulong.Parse(o["seed"] ?? "1"));
    var st = Simulator.Initial(s);
    if (fixedConditions?.Length > 0) st.Condition = fixedConditions[0];
    Console.WriteLine($"  开始 -> {st}");
    foreach (var a in o.Actions())
    {
        var e = Simulator.Check(s, st, a);
        if (e != ActionError.None) { Console.WriteLine($"  {ActionInfo.Of(a).Name} 无法使用：{Text.Of(e)}"); return 1; }
        st = Simulator.Step(s, st, a, rng.NextDouble(), rng.NextDouble(), out var ok);
        if (fixedConditions != null && st.Step <= fixedConditions.Length && Simulator.ChangesCondition(s, a)) st.Condition = fixedConditions[st.Step - 1];
        PrintStep(s, a, ok, st);
    }
    Console.WriteLine(Result(s, st));
    return 0;
}

static int Bench(Setup x, Options o)
{
    x.Print();
    var s = x.Spec;
    var actions = o.Actions();
    var n = int.Parse(o["n"] ?? "100000");
    var seed = ulong.Parse(o["seed"] ?? "1");
    var outcome = new long[4]; var tiers = new long[4]; long stuck = 0, quality = 0, full = 0, steps = 0;
    var gate = new object();
    var time = Stopwatch.StartNew();
    Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
        () => (O: new long[4], T: new long[4], Stuck: 0L, Q: 0L, Full: 0L, Steps: 0L),
        (i, _, t) =>
        {
            var rng = new Rng(seed + (ulong)i * 0x9E3779B1);
            var st = Simulator.Initial(s);
            foreach (var a in actions)
            {
                if (Simulator.Check(s, st, a) != ActionError.None) { if (!Simulator.IsFinished(s, st)) t.Stuck++; break; }
                st = Simulator.Step(s, st, a, ref rng);
                t.Steps++;
            }
            var r = Simulator.Outcome(s, st);
            t.O[(int)r]++;
            if (r == CraftOutcome.Completed) { t.Q += st.Quality; t.T[s.TierOf(st.Quality)]++; if (st.Quality >= s.MaxQuality) t.Full++; }
            return t;
        },
        t => { lock (gate) { for (var i = 0; i < 4; i++) { outcome[i] += t.O[i]; tiers[i] += t.T[i]; } stuck += t.Stuck; quality += t.Q; full += t.Full; steps += t.Steps; } });
    var done = outcome[(int)CraftOutcome.Completed];
    Console.WriteLine($"{n} 次，用时 {time.Elapsed.TotalSeconds:0.00} 秒（{steps / time.Elapsed.TotalSeconds / 1e6:0.0} 百万步/秒）");
    Console.WriteLine($"成功 {100.0 * done / n:0.00}%  满品质 {100.0 * full / n:0.00}%  未达要求 {100.0 * outcome[2] / n:0.00}%  破损 {100.0 * outcome[1] / n:0.00}%  没做完 {100.0 * outcome[0] / n:0.00}%（其中技能用不出来 {100.0 * stuck / n:0.00}%）");
    if (done > 0) Console.WriteLine($"成功时平均品质 {(double)quality / done:0}/{s.MaxQuality}" + (s.Tiers.Low > 0 ? $"  三档 {100.0 * tiers[1] / n:0.0}% / {100.0 * tiers[2] / n:0.0}% / {100.0 * tiers[3] / n:0.0}%" : ""));
    return 0;
}

static int Play(Setup x, Options o)
{
    x.Print();
    var s = x.Spec;
    var rng = new Rng(o["seed"] is { } v ? ulong.Parse(v) : (ulong)DateTime.Now.Ticks);
    var st = Simulator.Initial(s);
    var history = new Stack<(CraftState, Rng)>();
    Console.WriteLine("输入技能名执行；? 列出可用技能；u 撤销；q 退出");
    while (!Simulator.IsFinished(s, st))
    {
        Console.WriteLine(st);
        Console.Write("> ");
        var line = Console.ReadLine()?.Trim();
        if (line is null or "q") return 0;
        if (line == "") continue;
        if (line == "u") { if (history.TryPop(out var h)) (st, rng) = h; continue; }
        if (line == "?")
        {
            foreach (var i in ActionInfo.All)
                if (Simulator.Check(s, st, i.Action) == ActionError.None)
                    Console.WriteLine($"  {i.Name}  制作力{Simulator.CPCost(st, i.Action)} 耐久{Simulator.DurabilityCost(st, i.Action)} 进展+{Simulator.ProgressGain(s, st, i.Action)} 品质+{Simulator.QualityGain(s, st, i.Action)} 成功率{Simulator.SuccessRate(st, i.Action) * 100:0}%");
            continue;
        }
        CraftAction a;
        try { a = ActionInfo.Parse(line); } catch (FormatException e) { Console.WriteLine(e.Message); continue; }
        var err = Simulator.Check(s, st, a);
        if (err != ActionError.None) { Console.WriteLine($"  无法使用：{Text.Of(err)}"); continue; }
        history.Push((st, rng));
        st = Simulator.Step(s, st, a, rng.NextDouble(), rng.NextDouble(), out var ok);
        if (!ok) Console.WriteLine("  失败");
    }
    Console.WriteLine(st);
    Console.WriteLine(Result(s, st));
    return 0;
}

/// <summary>命令行参数：--名 值，其余为位置参数</summary>
sealed class Options
{
    private static readonly HashSet<string> Switches = ["specialist"];
    private static readonly HashSet<string> Known = ["data", "kind", "job", "actions", "n", "preset", "stats", "level", "specialist", "food", "potion", "enhanced", "hq", "seed", "condition"];
    private readonly Dictionary<string, string> _named = [];
    public List<string> Rest { get; } = [];

    public Options(IEnumerable<string> args)
    {
        using var e = args.GetEnumerator();
        while (e.MoveNext())
        {
            if (!e.Current.StartsWith('-')) { Rest.Add(e.Current); continue; }
            var name = e.Current.TrimStart('-');
            if (!Known.Contains(name)) throw new ArgumentException($"不认识的参数: {e.Current}");
            _named[name] = Switches.Contains(name) ? "1" : e.MoveNext() ? e.Current : throw new ArgumentException($"参数 --{name} 缺少值");
        }
    }

    public string? this[string name] => _named.GetValueOrDefault(name);

    public CraftAction[] Actions() => [.. (this["actions"] ?? throw new ArgumentException("缺少 --actions")).Split([',', '，', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(ActionInfo.Parse)];
}

sealed record Setup(GameData Data, Recipe Recipe, Crafter Crafter, CraftSpec Spec, string Source)
{
    public static Setup From(GameData data, Options o)
    {
        if (o.Rest.Count == 0) throw new ArgumentException("缺少配方");
        var text = string.Join(' ', o.Rest);
        var recipe = int.TryParse(text, out var id) ? data.Recipes.GetValueOrDefault(id)
            : data.Recipes.Values.Where(r => r.Name == text).OrderByDescending(r => r.Id).FirstOrDefault()
            ?? (data.Recipes.Values.Where(r => r.Name.Contains(text)).ToList() is [var only] ? only : null);
        if (recipe is null) throw new ArgumentException($"找不到唯一的配方: {text}，可先用 find 查编号");

        Crafter c;
        string source;
        if (o["stats"] is { } stats)
        {
            var p = stats.Split('/').Select(int.Parse).ToArray();
            if (p.Length != 3) throw new ArgumentException("--stats 需要三个数，例如 5811/5461/649");
            c = new Crafter { Gear = new(p[0], p[1], p[2]) };
            source = "自定";
        }
        else
        {
            var set = o["preset"] ?? "high";
            var g = GearSet.Load(data, recipe.Job).FirstOrDefault(g => g.Id == set) ?? throw new ArgumentException($"没有配装: {set}，可用 presets 查看");
            c = g.ToCrafter();
            source = g.Name;
        }
        Consumable? Pick(string key, Consumable? own) => o[key] switch { null => own, "无" or "none" => null, var v => data.FindConsumable(v, key == "potion") };
        c = c with
        {
            Level = int.Parse(o["level"] ?? Resources.TopLevel.ToString()), Specialist = o["specialist"] != null, Food = Pick("food", c.Food), Potion = Pick("potion", c.Potion),
            EnhancedGood = o["enhanced"] is { } e ? e == "1" : c.EnhancedGood,
        };
        if (c.Level < 1 || c.Level > Resources.TopLevel) throw new ArgumentException($"等级应在 1 到 {Resources.TopLevel} 之间");
        var hq = o["hq"] switch { null => null, "all" => recipe.Ingredients.Select(i => i.Amount).ToArray(), var v => v.Split(',').Select(int.Parse).ToArray() };
        return new(data, recipe, c, CraftFactory.Create(data, recipe, c, hq), source);
    }

    public void Print()
    {
        var (r, s, c) = (Recipe, Spec, Crafter);
        var lv = Data.LevelRow(r, c.Level);
        Console.WriteLine($"{r.Id} {r.Name}  [{r.Kind}] {r.JobName} {lv.Level}级{new string('★', lv.Stars)}（配方等级 {lv.Id}）");
        Console.WriteLine($"  难度 {s.MaxProgress}  品质 {s.MaxQuality}  耐久 {s.MaxDurability}" + (s.MinimumQuality > 0 ? $"  最低品质 {s.MinimumQuality}" : "") + (s.Tiers.Low > 0 ? $"  收藏档位 {s.Tiers.Low / 10}/{s.Tiers.Mid / 10}/{s.Tiers.High / 10}" : "") + (s.InitialQuality > 0 ? $"  初期品质 {s.InitialQuality}" : ""));
        Console.WriteLine($"  制作状态 {string.Join(" ", s.ConditionOdds.Select((p, i) => (p, i)).Where(x => x.p > 0).Select(x => $"{Text.Of((Condition)x.i)}{x.p * 100:0}%"))}"
            + (s.MaterialMiracleCharges > 0 ? $"  奇迹之材×{s.MaterialMiracleCharges}" : "") + (s.SteadyHandCharges > 0 ? $"  宇宙稳手×{s.SteadyHandCharges}" : ""));
        Console.WriteLine($"  人物 {c.Level}级 {Source} {c.Gear}{(c.Specialist ? " +专家" : "")}{(c.Food is { } f ? " +" + f.Label : "")}{(c.Potion is { } p ? " +" + p.Label : "")} => {c.Total}{(c.EnhancedGood ? "  高品质 1.75 倍" : "")}");
        Console.WriteLine($"  效率 100 时：进展 {s.BaseProgress}  品质 {s.BaseQuality}");
        foreach (var x in CraftFactory.Requirements(r, c)) Console.WriteLine($"  ！不满足开工条件：{x}");
    }
}
