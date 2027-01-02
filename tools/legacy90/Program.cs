using SirenCraft.Core;
using SirenCraft.Solver;
using System.Diagnostics;

// Run from the repository root. One row per craft, including refusals and zero-reward completions.
if (args.Length != 5 && args is not ["test"]) throw new ArgumentException("<panel> <mode[,mode]> <per gear> <workers> <output.csv>");
var data = new GameData(Path.GetFullPath("data"));
var planner = new Planner(ValueNet.Load("data/solver/expert.net")) { TimePrice = Planner.UsualTimePrice };
var recipes = data.Recipes.Values.Where(r => r.Collectable && r.ExpertFlag && !r.TiersArePercent &&
    r.RequiredQuality == 0 && r.Mission == 0 && data.LevelRow(r, 90).Level == 90).OrderBy(r => r.Id).ToArray();
if (recipes.Length != 16) throw new Exception("Review recipe set before comparing samples");
if (args is ["test"]) { Checks.Run(data, planner, recipes); return; }
var levels = recipes.GroupBy(r => r.RecipeLevel).Select(g => g.ToArray()).ToArray();
string panel = args[0];
string[] modes = args[1].Split(',');
if (modes.Distinct().Count() != modes.Length)
    throw new ArgumentException("Each mode can appear only once");
int n = int.Parse(args[2]), workers = int.Parse(args[3]);
if (n is < 1 or > 1000000 || workers < 1) throw new ArgumentException();
(int craft, int control, int cp, bool specialist)[] gear = panel switch
{
    "paper" => [(3910, 3830, 632, false)],
    "hold38" => [(3426,3341,512,false),(3441,3362,518,true),(3465,3388,524,false),(3487,3401,529,false),
        (3514,3422,534,true),(3542,3451,539,false),(3567,3483,545,false),(3593,3516,550,false),
        (3657,3572,566,true),(3729,3647,590,false),(3790,3711,604,false),(3827,3756,613,true),
        (3861,3779,621,false),(3914,3834,636,false),(3983,3901,649,true),(4059,3958,660,false)],
    "author" => [(3910, 3830, 632, false)],
    "low" => [(3488, 3422, 547, false)],
    "blind" => [(3504, 3361, 536, false), (3648, 3526, 562, false), (3738, 3610, 581, true),
        (3835, 3734, 611, false), (3955, 3818, 629, true), (4078, 3920, 658, false)],
    "stress" => [(3100, 3000, 485, false), (3590, 3520, 550, false), (3910, 3830, 632, true)],
    "latency" => [(3910, 3830, 632, false), (3700, 3530, 568, false)],
    _ => throw new ArgumentException(panel)
};
ulong salt = panel switch
{
    "hold38" => 380729,
    "paper" => 95113,
    "author" => 203,
    "low" => 307,
    "stress" => 409,
    "blind" => 741,
    "latency" => 511,
    _ => throw new ArgumentException(panel)
};
using var file = new StreamWriter(args[4]);
file.WriteLine("panel,gear,craft,control,cp,specialist,recipe,rlvl,seed,mode,outcome,quality,tier,reward,steps,openUs,stepUs,actions,protected,raised,rescued,repriced,floor,direct,rich");
var timer = Stopwatch.StartNew();
var totals = modes.ToDictionary(m => m, _ => new Totals());
foreach (var (index, stats) in gear.Index())
{
    var crafter = Crafter.FromTotal(new Stats(stats.craft, stats.control, stats.cp), 90, stats.specialist);
    var rows = new string[n];
    Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
    {
        var family = levels[i % levels.Length];
        var r = family[i / levels.Length % family.Length];
        if (CraftFactory.Requirements(r, crafter).Count != 0) throw new InvalidOperationException();
        var s = CraftFactory.Create(data, r, crafter);
        ulong seed = salt * 100000000UL + (ulong)index * 1000000 + (ulong)i;
        var result = new string[modes.Length];
        for (int j = 0; j < modes.Length; j++)
        {
            string mode = modes[(i + j) % modes.Length];
            var x = Simulator.Initial(s);
            var rng = new Rng(seed);
            var times = new List<int>();
            var actions = new List<byte>();
            long start = Stopwatch.GetTimestamp();
            Func<CraftState, CraftAction>? next;
            LegacyCollectable? session = null;
            if (mode == "main")
            {
                var baseline = new Advisor(planner, r, s, s.Goal(r));
                next = st => baseline.Decide(st);
            }
            else if (mode == "blend")
            {
                session = LegacyCollectable.Prepare(data, planner, r, s);
                next = session == null ? null : st => session.Next(st);
            }
            else throw new ArgumentException(mode);
            int opening = (int)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            while (next != null && !Simulator.IsFinished(s, x))
            {
                start = Stopwatch.GetTimestamp();
                var a = next(x);
                times.Add((int)Stopwatch.GetElapsedTime(start).TotalMicroseconds);
                if (a == CraftAction.None || actions.Count >= 260 || Simulator.Check(s, x, a) != ActionError.None)
                    throw new InvalidOperationException($"{mode} {seed} {x} {a}");
                if (session != null && panel != "latency")
                {
                    var odds = Simulator.NextConditionOdds(s, x, a);
                    for (int k = 0; k < odds.Length; ++k)
                        if (odds[k] > 0)
                            for (int b = 0; b < (Simulator.SuccessRate(x, a) < 1 ? 2 : 1); ++b)
                                if (!session.HasFallback(Simulator.Apply(s, x, a, b == 0, (Condition)k)))
                                    throw new Exception($"missing witness {seed} {x} {a} {k} {b}");
                }
                actions.Add((byte)a);
                if (panel == "stress")
                {
                    double orb = (i / 2 % 4) switch { 0 => 0, 1 => .999999, 2 => rng.NextDouble(), _ => actions.Count % 2 == 0 ? 0 : .999999 };
                    x = Simulator.Step(s, x, a, .999999, orb, out _);
                }
                else x = Simulator.Step(s, x, a, ref rng);
            }
            string outcome = next == null ? "Refused" : Simulator.Outcome(s, x).ToString();
            int tier = x.Progress < s.MaxProgress ? 0 : x.Quality >= s.Tiers.High ? 3 : x.Quality >= s.Tiers.Mid ? 2 : x.Quality >= s.Tiers.Low ? 1 : 0;
            int reward = tier switch { 3 => 100, 2 => r.TierWorth.Mid, 1 => r.TierWorth.Low, _ => 0 };
            var total = totals[mode];
            lock (total)
            {
                total.Count++;
                total.Reward += reward;
                total.Steps += actions.Count;
                if (next == null) total.Refused++;
                else if (x.Progress < s.MaxProgress) total.Failed++;
                else if (tier == 0) total.Empty++;
                else if (tier == 3) total.Top++;
            }
            result[j] = $"{panel},{index},{stats.craft},{stats.control},{stats.cp},{stats.specialist},{r.Id},{r.RecipeLevel},{seed},{mode},{outcome},{x.Quality},{tier},{reward},{actions.Count},{opening},{string.Join(' ', times)},{Convert.ToHexString(actions.ToArray())},{session?.Protected},{session?.Raised},{session?.Rescued},{session?.Repriced},{session?.FloorMoves},{session?.Direct},{(session?.NetworkLed == true ? 1 : 0)}";
        }
        rows[i] = string.Join(Environment.NewLine, result);
    });
    foreach (var row in rows) file.WriteLine(row);
    file.Flush();
    Console.WriteLine($"{panel} {index} {n} x {modes.Length} {timer.Elapsed.TotalSeconds:F1}s");
}

foreach (var (name, t) in totals)
    Console.WriteLine($"{name} n={t.Count} reward={t.Reward / (double)t.Count:F4} top={t.Top} " +
        $"empty={t.Empty} failed={t.Failed} refused={t.Refused} steps={t.Steps / (double)t.Count:F2}");

sealed class Totals
{
    public long Count, Reward, Steps, Top, Empty, Failed, Refused;
}
