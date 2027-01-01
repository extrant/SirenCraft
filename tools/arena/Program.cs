using System.Diagnostics;
using System.Globalization;
using System.Text;
using SirenCraft.Arena;
using SirenCraft.ArenaTool;
using SirenCraft.Core;

Console.OutputEncoding = Encoding.UTF8;
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; // 给正在运行的游戏让路
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var solverData = Path.Combine(AppContext.BaseDirectory, "solver");
var icexiv = ""; // adapter-icexiv.exe 和模型所在目录
PolicyInfo[] policies =
[
    new("siren1", "我们·不搜索", SirenPolicy.Factory(() => solverData, 1)),
    new("siren2", "我们·搜 2 层", SirenPolicy.Factory(() => solverData, 2)),
    new("siren3", "我们·搜 3 层", SirenPolicy.Factory(() => solverData, 3)),
    new("siren2-old", "我们·搜 2 层，先定一档再冲", SirenPolicy.Factory(() => solverData, 2, ladderBelow: 0)),
    new("siren2-patient", "我们·搜 2 层，不额外看重用时", SirenPolicy.Factory(() => solverData, 2, timePrice: 0)),
    new("siren2-faster", "我们·搜 2 层，很看重用时", SirenPolicy.Factory(() => solverData, 2, timePrice: 0.0012f)),
    new("siren3-w5", "我们·搜 3 层，内层 5 个", SirenPolicy.Factory(() => solverData, 3, inner: 5)),
    new("siren2-top", "我们·搜 2 层，只冲最高目标", SirenPolicy.Factory(() => solverData, 2, topOnly: true)),
    new("siren2-blind", "我们·搜 2 层，看不见强韧", SirenPolicy.Factory(() => solverData, 2, blind: true)),
    new("ice-pure", "icexiv 不搜索", IcexivPolicy.Factory(() => icexiv, "--engine pure-rl")),
    new("ice-shdet20", "icexiv SH-Det 20ms", IcexivPolicy.Factory(() => icexiv, "--engine sh-det --budget-ms 20")),
    new("ice-shdet50", "icexiv SH-Det 50ms", IcexivPolicy.Factory(() => icexiv, "--engine sh-det --budget-ms 50")),
    new("ice-puct20", "icexiv PUCT 20ms", IcexivPolicy.Factory(() => icexiv, "--engine puct --budget-ms 20")),
    new("rules", "Artisan 规则", m => new ArtisanPolicy(m, ArtisanPolicy.Mode.RulesOnly)),
    new("artisan", "Artisan 默认", m => new ArtisanPolicy(m)),
    new("artisan-mission", "Artisan 默认+任务技能", m => new ArtisanPolicy(m, ArtisanPolicy.Mode.MissionSkills)),
];

if (args.Length == 0) { Help(); return 0; }
var data = new GameData();
var named = new Dictionary<string, string>();
var rest = new List<string>();
for (var i = 1; i < args.Length; i++)
{
    if (!args[i].StartsWith("--")) { rest.Add(args[i]); continue; }
    var name = args[i][2..];
    if (name is "specialist") { named[name] = "1"; continue; }
    if (name is not ("preset" or "games" or "seed" or "policies" or "threads" or "out" or "first" or "actions" or "odds" or "actual" or "solver" or "icexiv" or "referee" or "dataset" or "stats" or "worn" or "level" or "good") || i + 1 == args.Length) { Console.Error.WriteLine($"参数有误: {args[i]}"); return 2; }
    named[name] = args[++i];
}
string Opt(string name, string fallback) => named.GetValueOrDefault(name, fallback);
var preset = Opt("preset", "high");
var games = int.Parse(Opt("games", "200"));
var seed = ulong.Parse(Opt("seed", "1"));
var first = int.Parse(Opt("first", "0"));
if (named.TryGetValue("solver", out var custom)) solverData = custom;
if (named.TryGetValue("icexiv", out var opponent)) icexiv = opponent;
var threads = int.Parse(Opt("threads", Math.Max(1, Environment.ProcessorCount - 2).ToString()));
var chosen = Opt("policies", "rules,artisan").Split(',').Select(id => policies.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException($"没有这种打法: {id}")).ToArray();
var recipes = (rest.Count == 0 ? data.Suite.Select(x => x.Recipe) : rest.Select(int.Parse)).Select(id => data.Recipes[id]).ToArray();

switch (args[0])
{
    case "run": return RunAll();
    case "watch": return Watch();
    case "audit": return Audit();
    case "habits": return Habits();
    case "macro": return Macro();
    case "foreign": return Foreign();
    case "translate": return Translate();
    default: Help(); return 2;
}

static void Help() => Console.WriteLine("""
    用法: dotnet arena.dll <命令> [配方编号…] [参数]      不写配方就用 20 个代表配方
      run      各打法成功率        --games 200 --policies rules,artisan,artisan-mission --out 文件.tsv
      watch    逐步看一局          --policies artisan --first 局号
      habits   各种球色下爱用什么技能、每局各用几次
      audit    核对接入：Artisan 自己的预测与模拟器逐步比较
      translate 列出交给 Artisan 的配方参数
      foreign  在 craft-solver-bench 的模拟器里打，并逐步比对规则  --referee 程序 --dataset 配方文件
      macro    用固定手法核对评测场  --actions 技能,技能,…
    打法: siren1 / siren2（和插件相同）/ siren3 / siren2-patient / siren2-faster / siren2-top（只冲最高目标，不退而求其次）, rules, artisan, artisan-mission    --solver 数据目录
    icexiv-craft: ice-pure, ice-shdet20, ice-shdet50, ice-puct20    --icexiv 程序和模型所在目录
    --odds worse|better|数字|cn755   实际球色概率偏离打法以为的概率（±20%）
    --actual good-normal,clear-expedience   实际规则与打法以为的不同（两条有争议的规则）
    --worn 10 [--level 40]   练级：穿比人物低 10 级上下的装备混搭，不镶嵌不吃食药；人物等级默认等于配方等级
    --good 12/25            普通配方出高品质：真实概率 / 打法以为的概率（%）
    --stats 5700/5300/740   自定作业/加工/制作力（含食药和专家），代替配装
    共用参数: --preset high --specialist --seed 1 --threads 线程数
    """);

Match Setup(Recipe r)
{
    var gear = GearSet.Load(data, r.Job).FirstOrDefault(g => g.Id == preset) ?? throw new ArgumentException($"没有这套配装: {preset}");
    var crafter = gear.For(data, r).ToCrafter(specialist: named.ContainsKey("specialist") || r.SpecialistOnly);
    // 自定三维：已含食药和专家加成的总属性
    if (named.TryGetValue("stats", out var stats) && stats.Split('/').Select(int.Parse).ToArray() is [var craft, var control, var cp])
        crafter = new Crafter { Gear = new Stats(craft, control, cp) + (crafter.Specialist ? new(-20, -20, -15) : default), Specialist = crafter.Specialist, Level = int.Parse(Opt("level", Resources.TopLevel.ToString())) };
    // 练级：人物等级取配方等级（或 --level），穿比人物低 --worn 级上下的混搭装备
    if (named.TryGetValue("worn", out var worn))
    {
        var level = int.Parse(Opt("level", data.LevelRow(r, Resources.TopLevel).Level.ToString()));
        crafter = new Crafter { Gear = LevelGear.Mixed(data, r.Job, Math.Max(1, level - int.Parse(worn))), Level = level };
    }
    var m = Match.Create(data, r, crafter);
    // 普通配方出高品质的真实概率 / 打法以为的概率（%），最高品质按 2/12 的比例跟着变
    if (named.TryGetValue("good", out var good) && !m.Spec.Expert && good.Split('/').Select(double.Parse).ToArray() is [var truth, var belief])
    {
        double[] Odds(double g) => [1 - g / 100 * 7 / 6, g / 100, g / 600, 0, 0, 0, 0, 0, 0, 0, 0];
        return m with { Spec = m.Spec.With(Odds(belief)), Actual = m.Spec.With(Odds(truth)) };
    }
    if (!named.ContainsKey("odds") && !named.ContainsKey("actual")) return m;
    var odds = named.TryGetValue("odds", out var shift) ? Shift(m.Spec.ConditionOdds, shift) : m.Spec.ConditionOdds;
    var against = Opt("actual", "").Split(',');
    return m with { Actual = m.Spec.With(odds, m.Spec.Rules with { ExpertGoodReturnsToNormal = against.Contains("good-normal"), FreeActionsClearExpedience = against.Contains("clear-expedience") }) };
}

// 打法仍按原来的概率决策，实际开局用改过的概率。worse / better：特殊球色全部 ×0.8 / ×1.2，差额由"通常"补；数字：以它为种子，每种各自乘 0.8～1.2 再归一
static double[] Shift(double[] odds, string how)
{
    // craft-solver-bench 给水道高难配方的国服 7.55 校准值（约 720 次随机球色，与先验混合；原始记录未公开）
    if (how == "cn755") return [0.1835, 0.1331, 0, 0, 0.1341, 0.1074, 0.1458, 0.0945, 0.1092, 0, 0.0924];
    var r = (double[])odds.Clone();
    if (how is "worse" or "better")
    {
        for (var i = 1; i < r.Length; i++) r[i] *= how == "worse" ? 0.8 : 1.2;
        r[0] = 1 - r.Skip(1).Sum();
        return r;
    }
    var rng = new Rng(ulong.Parse(how));
    for (var i = 0; i < r.Length; i++) r[i] *= 0.8 + 0.4 * rng.NextDouble();
    var sum = r.Sum();
    return [.. r.Select(p => p / sum)];
}

int RunAll()
{
    var clock = Stopwatch.StartNew();
    var tsv = new StringBuilder("recipe\tname\tkind\tgoal\tpreset\tcraft\tcontrol\tcp\tspecialist\tpolicy\tsolver\tseed\tgames\tmade\tmade_low\tmade_high\tgoal_rate\tgoal_low\tgoal_high\tbelow\tbroken\tstuck\tmean_quality\thq_percent\treward\tactions\tseconds\tthink_ms\n");
    foreach (var r in recipes)
    {
        var m = Setup(r);
        var unmet = CraftFactory.Requirements(r, m.Crafter);
        Console.WriteLine($"{r.Id} {r.Name} [{r.Kind}] {m.Crafter.Total}{(m.Crafter.Specialist ? " 专家" : "")} 满分线={m.GoalName}{(m.GoalQuality > 0 ? " " + m.GoalQuality : "")}{(unmet.Count > 0 ? "  不能开工: " + string.Join("；", unmet) : "")}");
        if (unmet.Count > 0) continue;
        GameResult[]? baseline = null;
        foreach (var p in chosen)
        {
            if (p.Id == "artisan-mission" && m.Spec.MaterialMiracleCharges + m.Spec.SteadyHandCharges == 0) continue; // 没有任务技能，和默认相同
            var results = Referee.Run(m, p, games, seed, threads, first);
            var s = Summary.Of(m, results);
            var versus = baseline is null ? "" : Summary.Compare(m, baseline, results) is var (gain, err) ? $"  比{chosen[0].Name} {gain * 100:+0.0;-0.0;0.0}±{err * 100:0.0}{BothMade(baseline, results)}" : "";
            baseline ??= results;
            Console.WriteLine($"  {p.Name,-16} 做成 {Show(s.Made)}  满分 {Show(s.Goal)}  平均品质 {s.MeanQuality * 100:0.0}%  失败(未达标/耐久/卡住) {s.BelowRequirement}/{s.Broken}/{s.Stuck}  {s.Actions:0.0} 步 {s.Seconds:0}s  赌概率 {results.Average(x => x.Gambles.Used):0.0} 次（非安定 {results.Average(x => x.Gambles.Uncentered):0.0}，失败 {results.Average(x => x.Gambles.Failed):0.0}）  思考 {s.ThinkMs:0.00}ms{Slow(results)}{versus}");
            var t = m.Crafter.Total;
            tsv.Append(string.Join('\t', r.Id, r.Name, r.Kind, m.GoalName, preset, t.Craftsmanship, t.Control, t.CP, m.Crafter.Specialist ? 1 : 0, p.Id, p.Create(m).SolverName, seed, s.Games,
                F(s.Made.Value), F(s.Made.Low), F(s.Made.High), F(s.Goal.Value), F(s.Goal.Low), F(s.Goal.High), s.BelowRequirement, s.Broken, s.Stuck, F(s.MeanQuality), s.HqPercent.ToString("0.0"), F(s.Reward), s.Actions.ToString("0.00"), s.Seconds.ToString("0.0"), s.ThinkMs.ToString("0.000"))).Append('\n');
        }
    }
    if (named.TryGetValue("out", out var path)) File.WriteAllText(path, tsv.ToString());
    Console.WriteLine($"用时 {clock.Elapsed.TotalSeconds:0}s，{threads} 线程");
    return 0;
    // 每次制作里最慢的一步，取 99% 分位
    static string Slow(GameResult[] g) { var x = g.Select(r => r.SlowestThinkMs).Order().ToArray(); return $"（最慢一步 99% 在 {x[(int)(x.Length * 0.99)]:0.0}ms 内）"; }
    // 双方都做成的局里各用多少步：只比做成的局会偏向"只有运气好才做得成"的一方
    static string BothMade(GameResult[] a, GameResult[] b)
    {
        var both = a.Zip(b).Where(x => x.First.Made && x.Second.Made).ToArray();
        return both.Length == 0 ? "" : $"  都做成的 {both.Length} 局步数 {both.Average(x => x.First.Actions):0.0} 对 {both.Average(x => x.Second.Actions):0.0}";
    }
    static string F(double x) => x.ToString("0.0000");
    static string Show(Rate r) => $"{r.Value * 100,5:0.0}% [{r.Low * 100:0.0},{r.High * 100:0.0}]";
}

int Watch()
{
    var m = Setup(recipes[0]);
    var policy = chosen[0].Create(m);
    Console.WriteLine($"{recipes[0].Name} {m.Crafter.Total} 进展 {m.Spec.MaxProgress} 品质 {m.Spec.MaxQuality} 满分线 {m.GoalQuality}  {policy.SolverName}");
    var end = Referee.Play(m, policy, Referee.GameSeed(seed, recipes[0].Id, first), (a, ok, s) => Console.WriteLine($"  {ActionInfo.Of(a).Name}{(ok ? "" : "（失败）")} -> {s}"));
    Console.WriteLine(end);
    return 0;
}

int Habits()
{
    var m = Setup(recipes[0]);
    var kinds = ActionInfo.Count + 1; // 0 是"无"
    foreach (var p in chosen)
    {
        var used = new int[11, kinds];
        var (openers, made) = (new Dictionary<CraftAction, int>(), 0);
        var gate = new Lock();
        Parallel.For(0, games, new ParallelOptions { MaxDegreeOfParallelism = threads }, g =>
        {
            var log = new List<(Condition C, CraftAction A)>();
            var c = Condition.Normal;
            var end = Referee.Play(m, p.Create(m), Referee.GameSeed(seed, m.Recipe.Id, first + g), (a, _, next) => { log.Add((c, a)); c = next.Condition; });
            lock (gate)
            {
                if (end.Made) made++;
                openers[log[0].A] = openers.GetValueOrDefault(log[0].A) + 1;
                foreach (var (at, a) in log) used[(int)at, (int)a]++;
            }
        });
        string Top(Func<int, int> count, Func<int, string> show) => string.Join("，", Enumerable.Range(0, kinds).Where(a => count(a) > 0).OrderByDescending(count).Take(8).Select(a => $"{ActionInfo.Of((CraftAction)a).Name} {show(count(a))}"));
        Console.WriteLine($"{p.Name}: {games} 局做成 {made * 100.0 / games:0.0}%，开局 {string.Join("，", openers.OrderByDescending(x => x.Value).Select(x => $"{ActionInfo.Of(x.Key).Name} {x.Value * 100.0 / games:0}%"))}");
        Console.WriteLine($"  每局次数: {Top(a => Enumerable.Range(0, 11).Sum(c => used[c, a]), n => (n / (double)games).ToString("0.0"))}");
        for (var c = 0; c < 11; c++)
        {
            var total = Enumerable.Range(0, kinds).Sum(a => used[c, a]);
            if (total > 0) Console.WriteLine($"  {Text.Of((Condition)c)}: {Top(a => used[c, a], n => $"{n * 100.0 / total:0}%")}");
        }
    }
    return 0;
}

int Audit()
{
    var bad = 0;
    foreach (var r in recipes)
    {
        var m = Setup(r);
        foreach (var p in chosen)
        {
            var mode = p.Id == "rules" ? ArtisanPolicy.Mode.RulesOnly : p.Id == "artisan" ? ArtisanPolicy.Mode.Default : ArtisanPolicy.Mode.MissionSkills;
            var diffs = new Dictionary<string, (int Count, string Example)>();
            long steps = 0;
            var watched = new PolicyInfo(p.Id, p.Name, match => new ArtisanPolicy(match, mode)
            {
                Driver = p.Id.StartsWith("siren") ? p.Create(match) : null,
                OnDifference = (field, predicted, actual) =>
                {
                    lock (diffs)
                        diffs[field] = diffs.TryGetValue(field, out var d) ? (d.Count + 1, d.Example) : (1, $"预测 {predicted} | 实际 {actual}");
                }
            });
            foreach (var g in Referee.Run(m, watched, games, seed, threads, first)) steps += g.Actions;
            Console.WriteLine($"{r.Id} {r.Name} {p.Name}: {steps} 步，{(diffs.Count == 0 ? "全部一致" : string.Join("，", diffs.Select(d => $"{d.Key}×{d.Value.Count}")))}");
            foreach (var d in diffs) Console.WriteLine($"    {d.Key}: {d.Value.Example}");
            bad += diffs.Count;
        }
    }
    return bad == 0 ? 0 : 1;
}

int Translate()
{
    var fields = typeof(Artisan.CraftingLogic.CraftState).GetFields().Where(f => f.Name is not ("Recipe" or "LevelTable" or "CraftConditionProbabilities")).ToArray();
    Console.WriteLine(string.Join('\t', fields.Select(f => f.Name)));
    foreach (var r in recipes)
    {
        var craft = new ArtisanPolicy(Setup(r)).Craft;
        Console.WriteLine(string.Join('\t', fields.Select(f => f.FieldType.IsEnum ? Convert.ToInt32(f.GetValue(craft)) : f.GetValue(craft))));
    }
    return 0;
}

int Foreign()
{
    foreach (var recipe in recipes)
    foreach (var p in chosen)
    {
        var r = ForeignArena.Run(data, recipe, p.Create, named["referee"], named["dataset"], games, first, threads);
        Console.WriteLine($"{recipe.Id} {p.Name}: 在对方模拟器里 {r.Games} 局做成 {r.Made} ({r.Made * 100.0 / r.Games:0.0}%)，{r.Steps:0.0} 步，赌概率 {r.Gambles:0.0} 次，{r.Seconds:0.0} 秒；逐步比对 {r.Checked} 步，{(r.Differences.Count == 0 ? "全部一致" : string.Join("；", r.Differences.OrderByDescending(d => d.Value).Take(5).Select(d => $"{d.Key} ×{d.Value}")))}");
    }
    return 0;
}

int Macro()
{
    var list = named["actions"].Split([',', '，'], StringSplitOptions.RemoveEmptyEntries).Select(ActionInfo.Parse).ToArray();
    var m = Setup(recipes[0]);
    var s = Summary.Of(m, Referee.Run(m, new("macro", "固定手法", _ => new FixedPolicy(list)), games, seed, threads, first));
    Console.WriteLine($"{recipes[0].Name}: 做成 {s.Made.Value * 100:0.00}% 满分 {s.Goal.Value * 100:0.00}% 平均品质 {s.MeanQuality * 100:0.00}% 卡住 {s.Stuck}");
    return 0;
}
