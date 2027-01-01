using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Training;

/// <summary>
/// 加了新技能、续练之后的验收：同一批题、同一串随机数，许用和不许用各打一遍，看每张网能从这些技能里得到多少、多久用一次。
/// 许用还不如不许用，说明网络没学会，或者技能写错了。
/// </summary>
public static class Worth
{
    private sealed record Task(string Group, string Name, CraftSpec Spec);

    public static void Run(Curriculum c, IReadOnlyList<string> nets, CraftAction[] skills, int threads, int games)
    {
        var tasks = new List<Task>();
        foreach (var p in c.Train.Concat(c.Exam))
        {
            var fresh = c.Data.LevelRow(p.Recipe, c.Level).Level == c.Level ? "满级" : "低级";
            var kind = p.Expert ? "高难" : "普通";
            void Put(string gear, CraftSpec? s) { if (s is not null && skills.Any(s.Knows)) tasks.Add(new($"{fresh}{kind} {gear}", $"{p.Recipe.Id} {p.Recipe.Name}", s)); }
            Put("好装", c.Create(p.Recipe, c.Level, "high", false));
            Put("便宜装", c.Create(p.Recipe, c.Level, "budget", false));
            if (p.Recipe.MaxAdjustLevel == 0) Put("当级", c.AtOwnLevel(p));
        }
        var bans = new List<(string Name, ulong Mask)> { ("都许用", 0) };
        if (skills.Length > 1) foreach (var a in skills) bans.Add(($"禁{ActionInfo.Of(a).Name}", 1UL << (int)a));
        bans.Add(("全禁", skills.Aggregate(0UL, (m, a) => m | 1UL << (int)a)));
        var planners = nets.Select(n => new Planner(ValueNet.Load(n)) { TimePrice = Planner.UsualTimePrice }).ToArray();
        var work = (from n in Enumerable.Range(0, nets.Count) from b in Enumerable.Range(0, bans.Count) from t in Enumerable.Range(0, tasks.Count) select (n, b, t)).ToArray();
        var made = new int[nets.Count, bans.Count, tasks.Count];
        var used = new int[nets.Count, bans.Count, tasks.Count, skills.Length];
        var seconds = new double[nets.Count, bans.Count, tasks.Count];
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = threads }, w =>
        {
            var s = tasks[w.t].Spec.With(banned: bans[w.b].Mask);
            for (var g = 0; g < games; g++)
            {
                var rng = new Rng((ulong)(w.t * 100_003 + g) * 7919 + 1);
                var st = Simulator.Initial(s);
                var time = 0.0;
                for (var k = 0; k < 120 && !Simulator.IsFinished(s, st); k++)
                {
                    var a = planners[w.n].Search(s, st, 2).Action;
                    if (a == CraftAction.None) break;
                    var i = Array.IndexOf(skills, a);
                    if (i >= 0) used[w.n, w.b, w.t, i]++;
                    time += ActionInfo.Of(a).Seconds;
                    st = Simulator.Step(s, st, a, ref rng);
                }
                if (Simulator.Outcome(s, st) != CraftOutcome.Completed) continue;
                made[w.n, w.b, w.t]++; seconds[w.n, w.b, w.t] += time;
            }
        });
        Console.WriteLine($"{tasks.Count} 题，每种 {games} 局。达标率 / 做成的平均秒数；括号里是每局用几次 {string.Join("、", skills.Select(a => ActionInfo.Of(a).Name))}");
        foreach (var g in Enumerable.Range(0, tasks.Count).GroupBy(t => tasks[t].Group).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var ts = g.ToArray();
            Console.WriteLine($"{g.Key}（{ts.Length} 题）");
            for (var n = 0; n < nets.Count; n++)
                Console.WriteLine($"  网{n + 1}  " + string.Join("  ", bans.Select((b, i) => $"{b.Name} {ts.Sum(t => made[n, i, t]) * 100.0 / ts.Length / games:0.0}%/{ts.Sum(t => seconds[n, i, t]) / Math.Max(1, ts.Sum(t => made[n, i, t])):0.0}秒"
                    + $"({string.Join("、", skills.Select((_, k) => (ts.Sum(t => used[n, i, t, k]) / (double)ts.Length / games).ToString("0.0")))})")));
        }
    }
}
