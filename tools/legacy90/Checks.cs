using SirenCraft.Core;
using SirenCraft.Solver;
using static SirenCraft.Core.CraftAction;

internal static class Checks
{
    public static void Run(GameData data, Planner planner, Recipe[] recipes)
    {
        int checks = 0, branches = 0;
        void Require(bool test, string error)
        {
            if (!test) throw new InvalidOperationException(error);
            checks++;
        }

        var r = recipes[0];
        var crafter = Crafter.FromTotal(new Stats(3910, 3830, 632), 90, false);
        var s = CraftFactory.Create(data, r, crafter);
        LegacyCollectable? Open(Recipe recipe, CraftSpec spec) => LegacyCollectable.Prepare(data, planner, recipe, spec);
        Require(Open(r with { ExpertFlag = false }, s) == null, "非高难");
        Require(Open(r with { MissionSeconds = 60 }, s) == null, "限时任务");
        Require(Open(r with { Mission = 1 }, s) == null, "任务配方");
        Require(Open(r with { RequiredQuality = 1 }, s) == null, "硬性品质要求");
        Require(Open(r with { TiersArePercent = true }, s) == null, "百分比");
        Require(Open(r with { Collectable = false }, s) == null, "非收藏品");
        Require(Open(r, s.With(banned: ulong.MaxValue)) == null, "无完工技能");
        Require(Open(r, CraftFactory.Create(data, r, Crafter.FromTotal(crafter.Total, 100, false))) == null, "高等级角色");
        var initial = Simulator.Initial(s);
        Require(Open(r, s)!.NetworkLed, "high gear must stay network-led");
        var hard = recipes.MaxBy(item => item.RecipeLevel)!;
        var cheap = Crafter.FromTotal(new Stats(3430, 3330, 515), 90, false);
        var budget = CraftFactory.Create(data, hard, cheap);
        Require(!Open(hard, budget)!.NetworkLed, "budget should protect tier one");
        var custom = new Tuning { Pace = .04f, SafeBelow = 40 };
        var specified = LegacyCollectable.Prepare(data, planner, r, s, custom)!;
        var original = new Advisor(planner, r, s, s.Goal(r), tuning: custom);
        var trial = initial;
        var trialRng = new Rng(1746819);
        while (!Simulator.IsFinished(s, trial))
        {
            var proposed = original.Decide(trial);
            int before = specified.Direct;
            int previousPrices = specified.Repriced;
            var a = specified.Next(trial);
            Require(a != None, "empty recommendation");
            if (specified.Direct > before) Require(a == proposed, "ignored requested tuning");
            if (specified.Repriced > previousPrices)
                Require(trial.Quality >= s.Tiers.Low, "high gear repriced before tier one");
            if (a != proposed && specified.Rescued == 0 && specified.Repriced == 0)
                Require(specified.Raised > 0, "unexpected change");
            trial = Simulator.Step(s, trial, a, ref trialRng);
        }
        Require(trial.Progress >= s.MaxProgress && specified.FloorMoves == 0, "high gear pricing");
        LegacyCollectable Warm() => LegacyCollectable.PrepareWarmAsync(data, planner, r, s).GetAwaiter().GetResult()!;
        var warm = Warm();
        Require(warm.Next(initial) == Open(r, s)!.Next(initial) && warm.OpeningHits == 1, "预热改变首步");
        var mismatch = Warm();
        var changed = initial with { CP = (short)(initial.CP - 1) };
        Require(mismatch.Next(changed) == Open(r, s)!.Next(changed) && mismatch.OpeningHits == 0, "误用缓存");
        var charges = Warm();
        Require(charges.Next(initial, 0) == Open(r, s)!.Next(initial, 0) && charges.OpeningHits == 0, "图纸");
        var final = initial with { Progress = s.MaxProgress, Step = 61 };
        Require(Open(r, s)!.Next(final) == None, "终局");
        Require(!Open(r, s)!.HasFallback(initial with { Durability = 0 }), "零耐久");
        var impossible = initial with { Progress = 1, Step = 42, Durability = 5, CP = 0 };
        Require(Open(r, s)!.Next(impossible) == None, "无退路不可执行");
        var almost = initial with
        {
            Progress = s.MaxProgress - 1,
            Quality = s.Tiers.High - 1,
            Durability = 5,
            CP = 32,
            Step = 55,
            InnerQuiet = 5
        };
        Require(Open(r, s)!.Next(almost) == DelicateSynthesis, "精密制作");
        int games = 0;
        foreach (var recipe in recipes)
            foreach (var test in new[] { 0, 1, 2, 3, 4 })
            {
                var weak = Crafter.FromTotal(test >= 3 ? new Stats(3910, 3830, 632) : new Stats(3488, 3422, 547), 90, test is 1 or 4);
                var spec = CraftFactory.Create(data, recipe, weak);
                var session = Open(recipe, spec)!;
                var x = Simulator.Initial(spec);
                var rng = new Rng((ulong)(232321 + recipe.Id * 37 + test));
                int steps = 0;
                while (!Simulator.IsFinished(spec, x))
                {
                    var a = test == 0 ? session.Next(x) :
                        session.NextAsync(x, 0, new CancellationToken(test == 2)).GetAwaiter().GetResult();
                    Require(a != None && ++steps <= 200 && Simulator.Check(spec, x, a) == ActionError.None, "非法动作");
                    Require(test is not (1 or 4) || !ActionInfo.Of(a).Has(ActionTraits.Specialist), "超用图纸");
                    var odds = Simulator.NextConditionOdds(spec, x, a);
                    for (int k = 0; k < odds.Length; k++)
                        if (odds[k] > 0)
                            for (int j = 0; j < (Simulator.SuccessRate(x, a) < 1 ? 2 : 1); j++)
                            {
                                Require(session.HasFallback(Simulator.Apply(spec, x, a, j == 0, (Condition)k)), "后继无退路");
                                branches++;
                            }
                    x = Simulator.Step(spec, x, a, test == 2 ? .999999 : rng.NextDouble(), rng.NextDouble(), out _);
                }
                Require(x.Progress >= spec.MaxProgress, "炸炉");
                games++;
            }
        Console.WriteLine($"{checks} checks, {games} crafts, {branches} successor states");
    }
}
