using System.Diagnostics;
using System.Globalization;
using System.Text;
using SirenCraft.Core;
using SirenCraft.Solver;
using SirenCraft.Training;

// 用法: dotnet train.dll list                    列出全部题目
//       dotnet train.dll stats                   列出各等级出题用的三维
//       dotnet train.dll match <旧.net> <新.net> [--out 结果.tsv] [--old-data 更新前的数据目录] [--scale 1]   新旧网络同题对局，新网退步时返回 3
//       各命令都可以加 --data 目录，换一份数据
//       dotnet train.dll bans <网.net> [--games 40] [--every 16] [--from-task 0]   逐个禁用技能，看开局说的把握和实打差多少
//       dotnet train.dll worth <网.net[,网.net]> <技能[,技能]> [--games 20]   许用和不许用这些技能各打一遍，看值多少；加了新技能后验收用
//       dotnet train.dll check                   核对梯度
//       dotnet train.dll run <输出目录> --minutes 5 [--threads 10] [--from 已有.net] [--holdout 1011,1363] [--step 0.999] [--gamble 0.01] [--rate 0.001] [--end-rate 0.0001] [--seed 1] [--only expert] [--expert-share 0.5] [--ban-share 0.3]
Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

var o = new Dictionary<string, string>();
for (var i = Math.Max(0, Array.FindIndex(args, a => a.StartsWith("--"))); i + 1 < args.Length; i += 2) o[args[i].TrimStart('-')] = args[i + 1];
string Opt(string k, string d) => o.GetValueOrDefault(k, d);
var threads = int.Parse(Opt("threads", "10"));
var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads };
var data = new GameData(o.GetValueOrDefault("data"));
var Level = data.RecipeLevels.Max(r => r.Level); // 当前版本的满级
var curriculum = new Curriculum(data, Level, Opt("holdout", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet(), Opt("only", "") != "expert") { ExpertShare = double.Parse(Opt("expert-share", "0.5")), BanShare = double.Parse(Opt("ban-share", "0.3")) };

if (args[0] == "list")
{
    foreach (var p in curriculum.Train) Console.WriteLine($"{(p.Expert ? "高难" : "普通")} {p.Name}  球色组合 {p.Flags}  {p.Count} 个配方");
    Console.WriteLine($"{curriculum.Train.Length} 题，{curriculum.Train.Sum(p => p.Count)} 个配方；网络输入 {SirenCraft.Solver.Encoder.Size}，参数 {ValueNet.Count}");
    return 0;
}
if (args[0] == "stats")
{
    foreach (var l in Enumerable.Range(1, Level / 5).Select(i => i * 5).Where(l => l % 10 == 0 || l == 15))
        if (curriculum.StatsAt(0, l) is var x) Console.WriteLine($"{l} 级: 最差 {x.Low}  练级考试 {x.Normal}  高难考试 {x.Expert}  最好 {x.High}  学会的技能 {ActionInfo.All.ToArray().Count(a => a.Level <= l)} 个");
    return 0;
}
if (args[0] == "check") { Checks.Gradient(curriculum.Train[0].Reference); Checks.Gradient(curriculum.Train[^1].Reference); Checks.SaveLoad(Path.GetTempFileName()); Checks.Time(curriculum.Train[^1].Reference); Checks.Bans(curriculum.Create(curriculum.Train[0].Recipe, Level, "high", true)); return 0; }

if (args[0] == "match") return Regression.Run(curriculum, args[1], args[2], threads, double.Parse(Opt("scale", "1")), o.GetValueOrDefault("out"), o.TryGetValue("old-data", out var before) ? new GameData(before) : null);

if (args[0] == "worth") { Worth.Run(curriculum, args[1].Split(','), [.. args[2].Split(',').Select(ActionInfo.Parse)], threads, int.Parse(Opt("games", "20"))); return 0; }
if (args[0] == "bans") { Calibration.Run(curriculum, args[1], threads, int.Parse(Opt("games", "40")), int.Parse(Opt("every", "16")), int.Parse(Opt("from-task", "0"))); return 0; }

var dir = args[1];
Directory.CreateDirectory(dir);
var net = new ValueNet();
if (o.TryGetValue("from", out var start)) net = ValueNet.Load(start); else net.Randomize(int.Parse(Opt("seed", "1")));
net.TimeFactor = float.Parse(Opt("step", "0.999"));
net.GambleCost = float.Parse(Opt("gamble", "0.01"));
var minutes = double.Parse(Opt("minutes", "1"));
float rate0 = float.Parse(Opt("rate", "0.001")), rate1 = float.Parse(Opt("end-rate", "0.0001"));
var lambda = double.Parse(Opt("lambda", "0.7"));
var explorer = new Explorer(curriculum) { RandomStarts = double.Parse(Opt("random", "0.3")), Contested = double.Parse(Opt("contested", "0.6")) };
var learner = new Learner(net, threads);
// 考试用的题：高档配装，另抽便宜配装
var tests = curriculum.Train.Select(p => (Problem: p, Held: false)).Concat(curriculum.Exam.Select(p => (Problem: p, Held: true)))
    .Select(x => (x.Problem, x.Held, High: x.Problem.Reference, Cheap: curriculum.Create(x.Problem.Recipe, Level, "budget", false), Young: curriculum.AtOwnLevel(x.Problem))).ToArray();
// 每题固定禁几个技能，看打得怎样、把握准不准
var limited = tests.Select((t, i) => { var rng = new Rng((ulong)i + 1); return t.Cheap.With(banned: curriculum.Ban(t.Cheap, ref rng)); }).ToArray();

const int PerThread = 12_000, Capacity = 3_000_000, Batch = 4096;
var buffer = new Sample[Capacity];
int stored = 0, at = 0;
long total = 0, games = 0;
var shuffle = new Random(1);
var clock = Stopwatch.StartNew();
double loss = 0, playing = 0, learning = 0, nextReport = 0;

for (var round = 0; ; round++)
{
    var progress = Math.Min(1, clock.Elapsed.TotalMinutes / minutes);
    var frozen = new Planner(new ValueNet(net));
    if (clock.Elapsed.TotalMinutes >= nextReport || progress >= 1)
    {
        Report(frozen, progress >= 1 ? 4 : 1, progress >= 1);
        net.Save(Path.Combine(dir, "expert.net"));
        nextReport += minutes / 10;
        if (progress >= 1) break;
    }
    explorer.Lambda = (float)Math.Max(lambda, 0.95 - 0.5 * progress);
    var mark = clock.Elapsed.TotalSeconds;
    var parts = new List<Sample>[threads];
    Parallel.For(0, threads, parallel, t =>
    {
        var (list, g) = explorer.Generate(frozen, PerThread, (ulong)(round * 1000L + t) * 7919 + ulong.Parse(Opt("seed", "1")));
        parts[t] = list;
        Interlocked.Add(ref games, g);
    });
    foreach (var p in parts)
        foreach (var x in p) { buffer[at] = x; at = (at + 1) % Capacity; stored = Math.Min(Capacity, stored + 1); total++; }

    for (var i = 1; i < curriculum.Usage.Length && explorer.Used[0] > 1000; i++) curriculum.Usage[i] = (double)explorer.Used[i] / explorer.Used[0];
    playing += clock.Elapsed.TotalSeconds - mark; mark = clock.Elapsed.TotalSeconds;
    var rate = rate0 * MathF.Pow(rate1 / rate0, (float)progress);
    var batches = Math.Min(4 * threads * PerThread, stored * 2) / Batch;
    var batch = new Sample[Batch];
    loss = 0;
    for (var b = 0; b < batches; b++)
    {
        for (var i = 0; i < Batch; i++) batch[i] = buffer[shuffle.Next(stored)];
        loss += learner.Step(batch, 0, Batch, rate) / batches;
    }
    learning += clock.Elapsed.TotalSeconds - mark;
}
return 0;

void Report(Planner p, int times, bool all)
{
    // 普通配方题多，每题少打几局
    int Games(int i) => times * (tests[i].Problem.Expert ? 200 : 60);
    var high = tests.Select((t, i) => Play(p, t.High, Games(i))).ToArray();
    var cheap = tests.Select((t, i) => Play(p, t.Cheap, Games(i) / 4)).ToArray();
    var young = tests.Select((t, i) => t.Young is null ? default : Play(p, t.Young, Games(i) / 2)).ToArray();
    var banned = limited.Select((s, i) => Play(p, s, Games(i) / 4)).ToArray();
    // 没练好的多练。普通配方在低等级时可能本来就够不到满品质，所以别压得太重
    for (var i = 0; i < curriculum.Weights.Length; i++)
        curriculum.Weights[i] = tests[i].Problem.Expert ? 0.35 + 1.5 * (1 - (tests[i].Young is null ? high[i].Made : (high[i].Made + young[i].Made) / 2))
            : 0.5 + (tests[i].Young is null ? 4 * cheap[i].Made * (1 - cheap[i].Made) : 4 * young[i].Made * (1 - young[i].Made));
    string Of((double Made, double Seconds, double Said)[] r, Func<int, bool> which)
    {
        var x = r.Where((_, i) => which(i)).ToArray();
        return x.Length == 0 ? "-" : $"{x.Average(v => v.Made) * 100:0.0}%/{x.Where(v => v.Made > 0).Select(v => v.Seconds).DefaultIfEmpty(0).Average():0.0}秒";
    }
    bool Top(int i) => tests[i].Young is null;
    Console.WriteLine($"{clock.Elapsed.TotalMinutes,5:0.0} 分 样本 {total / 1e6:0.0}M 局 {games / 1000}k 损失 {loss:0.00000} 对局{playing:0}s/学习{learning:0}s"
        + $" | 高难 {Of(high, i => tests[i].Problem.Expert && !tests[i].Held)} 便宜装 {Of(cheap, i => tests[i].Problem.Expert && !tests[i].Held)} 没练过 {Of(high, i => tests[i].Held)} 当年等级 {Of(young, i => tests[i].Problem.Expert && !Top(i))}"
        + $" | 普通满级 {Of(high, i => !tests[i].Problem.Expert && Top(i))} 便宜装 {Of(cheap, i => !tests[i].Problem.Expert && Top(i))} 练级 {Of(young, i => !tests[i].Problem.Expert && !Top(i))}"
        + $" | 禁技能 {Of(banned, _ => true)} 把握多说 {banned.Average(b => b.Said - b.Made) * 100:0.0} 平均差 {banned.Average(b => Math.Abs(b.Said - b.Made)) * 100:0.0}");
    if (!all) return;
    Console.WriteLine("    常用的技能：" + string.Join(" ", ActionInfo.All.ToArray().Skip(1).OrderByDescending(a => curriculum.Usage[(int)a.Action]).Take(16).Select(a => $"{a.Name}{curriculum.Usage[(int)a.Action]:P0}")));
    foreach (var i in Enumerable.Range(0, tests.Length).OrderBy(i => high[i].Made))
        Console.WriteLine($"    {(tests[i].Held ? "没练过 " : "")}{(tests[i].Problem.Expert ? "高难" : "普通")} {tests[i].Problem.Name} 组合{tests[i].Problem.Flags}: {high[i].Made * 100:0.0}% 估 {high[i].Said * 100:0.0}% {high[i].Seconds:0}秒  便宜装 {cheap[i].Made * 100:0}%{(tests[i].Young is { } y ? $"  当年 {y.Level} 级 {y.MaxProgress}/{y.MinimumQuality}/{y.MaxDurability} 基础{y.BaseProgress}/{y.BaseQuality} 制作力{y.MaxCP}: {young[i].Made * 100:0}%" : "")}");
}

(double Made, double Seconds, double Said) Play(Planner p, CraftSpec s, int n)
{
    int wins = 0; long time = 0;
    Parallel.For(0, n, parallel, g =>
    {
        var rng = new Rng((ulong)g * 104729 + 5);
        var st = Simulator.Initial(s);
        var (count, ms) = (0, 0L);
        while (!Simulator.IsFinished(s, st) && count++ < 200) 
        {
            var a = p.Best(s, st).Action;
            ms += (long)(ActionInfo.Of(a).Seconds * 1000);
            st = Simulator.Step(s, st, a, ref rng);
        }
        if (Simulator.Outcome(s, st) == CraftOutcome.Completed) { Interlocked.Increment(ref wins); Interlocked.Add(ref time, ms); }
    });
    return ((double)wins / n, time / 1000.0 / Math.Max(1, wins), p.Best(s, Simulator.Initial(s)).Value);
}
