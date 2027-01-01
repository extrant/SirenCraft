// 对拍：同一状态、同一技能，分别交给本项目、Artisan、Craftimizer 执行，逐字段比较。
// 每一步都从我们的状态重新转换，差异不会累积，也就能逐条归因。
// 另把整局过程写成 jsonl，交给 teamcraft.js 用 Teamcraft 模拟器重放。
using System.Text;
using SirenCraft.Core;
using AS = Artisan.CraftingLogic.Simulator;
using AState = Artisan.CraftingLogic.StepState;
using ACraft = Artisan.CraftingLogic.CraftState;
using Skills = Artisan.GameData.Character.Skills;
using CZ = Craftimizer.Simulator;
using CZA = Craftimizer.Simulator.Actions;

Console.OutputEncoding = Encoding.UTF8;
var data = new GameData(args[0]);
var crafts = int.Parse(args[1]);
var seed = ulong.Parse(args[2]);
var tcOut = args.Length > 3 ? args[3] : null;
var tcCrafts = args.Length > 4 ? int.Parse(args[4]) : 0;

Artisan.GameData.Character.SkillStub.LevelOf = s => { foreach (var i in ActionInfo.All) if (i.GameId == (uint)s) return i.Level; return 0; };
var recipes = data.Recipes.Values.Where(r => data.RecipeLevels[r.RecipeLevel].Difficulty * r.DifficultyFactor > 0).OrderBy(r => r.Id).ToArray();
var experts = recipes.Where(r => r.ExpertFlag).ToArray();
var missions = recipes.Where(r => r.MissionAction != 0).ToArray();

var threads = Math.Max(1, Environment.ProcessorCount / 2);
var workers = Enumerable.Range(0, threads).Select(_ => new Worker(data, recipes, experts, missions)).ToArray();
var next = -1;
var lines = new string?[tcCrafts];
Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
{
    int i;
    while ((i = Interlocked.Increment(ref next)) < crafts)
    {
        var line = workers[t].Run(seed + (ulong)i * 1_000_003, i < tcCrafts);
        if (i < tcCrafts) lines[i] = line;
    }
});
if (tcOut != null) File.WriteAllLines(tcOut, lines!);

Console.WriteLine($"制作 {crafts}，作业 {workers.Sum(w => w.Steps)}，可用性判断 {workers.Sum(w => w.Checks)}");
Console.WriteLine("技能执行次数: " + string.Join(" ", Enumerable.Range(1, ActionInfo.Count).Select(a => $"{ActionInfo.Of((CraftAction)a).Name}:{workers.Sum(w => w.Uses[a])}")));
var unexplained = 0L;
foreach (var g in workers.SelectMany(w => w.Diffs).GroupBy(d => d.Key).OrderBy(g => g.Key))
{
    var count = g.Sum(x => x.Value.Count);
    if (!g.Key.StartsWith("已知")) unexplained += count;
    Console.WriteLine($"{count,9}  {g.Key}   例: {g.First().Value.Sample}");
}
unexplained += Odds(data, recipes);
Console.WriteLine($"未归因的差异: {unexplained}");
return unexplained == 0 ? 0 : 1;

// 制作状态转移：用等间隔的随机数扫一遍 Artisan 的转移函数，得到概率，和我们的概率比较
static int Odds(GameData data, Recipe[] recipes)
{
    var bad = 0; var n = 0;
    foreach (var g in recipes.GroupBy(r => (data.LevelRow(r, 100).Conditions, r.ExpertFlag)))
    {
        var r = g.First();
        var spec = CraftFactory.Create(data, r, new Crafter { Gear = new(5000, 5000, 600) });
        var ac = new ACraft { CraftExpert = spec.Expert, StatLevel = 100, CraftConditionProbabilities = [.. spec.ConditionOdds.Select(x => (float)x)] };
        for (var c = 0; c < 11; c++)
        {
            var count = new int[11];
            for (var i = 0; i < 10000; i++)
                count[(int)AS.GetNextCondition(ac, new AState { Condition = (Artisan.CraftingLogic.CraftData.Condition)c }, (i + 0.5f) / 10000)]++;
            var ours = Simulator.NextConditionOdds(spec, new CraftState { Condition = (Condition)c }, CraftAction.Observe);
            n++;
            for (var k = 0; k < 11; k++)
                if (Math.Abs(ours[k] - count[k] / 10000.0) > 0.0006) { bad++; Console.WriteLine($"转移不同 {g.Key} {(Condition)c}->{(Condition)k}: {ours[k]} / {count[k] / 10000.0}"); }
        }
    }
    Console.WriteLine($"状态转移检查 {n} 组，不一致 {bad}");
    return bad;
}

sealed class FixedSim : CZ.Simulator
{
    public bool Ok;
    public CZ.Condition Next;
    public override bool RollSuccessRaw(int rate) => Ok;
    public override CZ.Condition GetNextRandomCondition() => Next;
}

sealed class Worker(GameData data, Recipe[] recipes, Recipe[] experts, Recipe[] missions)
{
    public long Steps, Checks;
    public readonly long[] Uses = new long[64];
    public readonly Dictionary<string, (long Count, string Sample)> Diffs = [];
    private readonly FixedSim _cz = new();
    private static readonly Dictionary<CraftAction, CZA.ActionType> ToCz = Enum.GetValues<CraftAction>()
        .Where(a => Enum.TryParse<CZA.ActionType>(a.ToString(), out _)).ToDictionary(a => a, a => Enum.Parse<CZA.ActionType>(a.ToString()));

    private void Diff(string key, Func<string> sample)
    {
        Diffs[key] = Diffs.TryGetValue(key, out var v) ? (v.Count + 1, v.Sample) : (1, sample());
    }

    public string Run(ulong seed, bool trace)
    {
        var rng = new Rng(seed);
        var pool = rng.Next(4) switch { 0 => experts, 1 => missions, _ => recipes };
        var recipe = pool[rng.Next(pool.Length)];
        var lv = data.RecipeLevels[recipe.RecipeLevel];
        var level = rng.Next(3) == 0 ? 1 + rng.Next(100) : 100 - rng.Next(3) * rng.Next(8);
        var crafter = new Crafter
        {
            Gear = new(300 + rng.Next(6000), 300 + rng.Next(6000), 180 + rng.Next(550)), Level = level, Specialist = rng.Next(2) == 0,
            ManipulationUnlocked = rng.Next(5) != 0, EnhancedGood = rng.Next(2) == 0,
            Food = rng.Next(2) == 0 ? data.Consumables[rng.Next(data.Consumables.Count)] : null,
        };
        var s = CraftFactory.Create(data, recipe, crafter);
        var row = data.LevelRow(recipe, level);
        var stats = crafter.Total;

        var ac = new ACraft
        {
            StatCraftsmanship = stats.Craftsmanship, StatControl = stats.Control, StatCP = stats.CP, StatLevel = level, UnlockedManipulation = crafter.ManipulationUnlocked,
            Specialist = crafter.Specialist, SplendorCosmic = crafter.EnhancedGood, CraftExpert = recipe.ExpertFlag, CraftLevel = row.Level, CraftDurability = s.MaxDurability,
            CraftProgress = s.MaxProgress, CraftProgressDivider = row.ProgressDiv, CraftProgressModifier = row.ProgressMod, CraftQualityDivider = row.QualityDiv,
            CraftQualityModifier = row.QualityMod, CraftQualityMax = s.MaxQuality,
        };
        var input = new CZ.SimulationInput(
            new CZ.CharacterStats { Craftsmanship = stats.Craftsmanship, Control = stats.Control, CP = stats.CP, Level = level, CanUseManipulation = crafter.ManipulationUnlocked, HasSplendorousBuff = crafter.EnhancedGood, IsSpecialist = crafter.Specialist },
            new CZ.RecipeInfo { IsExpert = recipe.ExpertFlag, ClassJobLevel = row.Level, ConditionsFlag = (ushort)row.Conditions, MaxDurability = s.MaxDurability, MaxQuality = s.MaxQuality, MaxProgress = s.MaxProgress, QualityModifier = row.QualityMod, QualityDivider = row.QualityDiv, ProgressModifier = row.ProgressMod, ProgressDivider = row.ProgressDiv }, 0, 1);
        _baseDiffers = input.BaseProgressGain != s.BaseProgress || input.BaseQualityGain != s.BaseQuality;
        if (AS.BaseProgress(ac) != s.BaseProgress || AS.BaseQuality(ac) != s.BaseQuality) Diff("Artisan 基础值", () => $"{stats} {row}");
        if (_baseDiffers)
            Diff(Math.Abs(input.BaseProgressGain - s.BaseProgress) <= 1 && Math.Abs(input.BaseQualityGain - s.BaseQuality) <= 1 ? "已知 Craftimizer 用浮点算基础值，整数边界少 1" : "Craftimizer 基础值", () => $"{stats} {row.Id} 我们 {s.BaseProgress}/{s.BaseQuality} 对方 {input.BaseProgressGain}/{input.BaseQualityGain}");

        var st = Simulator.Initial(s);
        var last = CraftAction.None;
        var log = trace ? new StringBuilder() : null;
        var usable = new List<CraftAction>();
        for (var i = 0; i < 80 && !Simulator.IsFinished(s, st); i++)
        {
            var a0 = ToArtisan(st, s, last);
            var c0 = ToCraftimizer(st, input);
            usable.Clear();
            foreach (ref readonly var info in ActionInfo.All)
            {
                var a = info.Action;
                var ours = Simulator.Check(s, st, a) == ActionError.None;
                if (ours) usable.Add(a);
                Checks++;
                var theirs = AS.CanUseAction(ac, a0, (Skills)info.GameId);
                if (ours != theirs) Diff(BrokenChain(st, a, last) ? "已知 Artisan 的上级加工连击不要求中级加工也是连击" : $"Artisan 可用性 {info.Name} 我们{ours}", () => $"{st} Lv{level} {Simulator.Check(s, st, a)}");
                if (ToCz.TryGetValue(a, out var ca))
                {
                    _cz.Ok = true;
                    var r = _cz.Execute(c0, ca).Response == CZ.ActionResponse.UsedAction;
                    if (r != ours) Diff(ours && st.Condition == Condition.Pliant && Simulator.CPCost(st with { Condition = Condition.Normal }, a) > st.CP ? "已知 Craftimizer 在高效状态下仍按原价判断制作力够不够" : $"Craftimizer 可用性 {info.Name} 我们{ours}", () => $"{st} Lv{level} {Simulator.Check(s, st, a)}");
                }
            }
            if (usable.Count == 0) break;
            // 少用收尾动作，让制作走得更长
            var act = usable[rng.Next(usable.Count)];
            if (st.Durability <= Simulator.DurabilityCost(st, act) && rng.Next(4) != 0) act = usable[rng.Next(usable.Count)];
            Steps++; Uses[(int)act]++;

            var rate = Simulator.SuccessRate(st, act);
            var theirRate = Math.Min(1, AS.GetSuccessRate(a0, (Skills)ActionInfo.Of(act).GameId));
            if (Math.Abs(rate - theirRate) > 1e-6) Diff($"Artisan 成功率 {act}", () => $"{st} {rate}/{theirRate}");
            var after = Simulator.Step(s, st, act, rng.NextDouble(), rng.NextDouble(), out var ok);

            var (_, an) = AS.Execute(ac, a0, (Skills)ActionInfo.Of(act).GameId, ok ? 0f : 0.9999f, 0.5f);
            Compare("Artisan", s, st, act, last, after, FromArtisan(an, s), s.Level >= 96);
            if (ToCz.TryGetValue(act, out var cact) && st.SteadyHand == 0)
            {
                _cz.Ok = ok; _cz.Next = (CZ.Condition)after.Condition;
                var cn = _cz.ExecuteUnchecked(c0, cact);
                Compare("Craftimizer", s, st, act, last, after, FromCraftimizer(cn, s), true);
            }
            log?.Append(log.Length > 0 ? "," : "").Append($"[{ActionInfo.Of(act).GameId},{(int)st.Condition},{(ok ? 1 : 0)},{after.Progress},{after.Quality},{after.Durability},{after.CP}]");
            st = after; last = act;
        }
        return trace ? $"{{\"cms\":{stats.Craftsmanship},\"ctl\":{stats.Control},\"cp\":{stats.CP},\"level\":{level},\"spec\":{(crafter.Specialist ? "true" : "false")},\"relic\":{(crafter.EnhancedGood ? "true" : "false")},"
            + $"\"rlvl\":{row.Id},\"lvl\":{row.Level},\"dur\":{s.MaxDurability},\"q\":{s.MaxQuality},\"p\":{s.MaxProgress},\"expert\":{(recipe.ExpertFlag ? "true" : "false")},\"flags\":{row.Conditions},"
            + $"\"pd\":{row.ProgressDiv},\"qd\":{row.QualityDiv},\"pm\":{row.ProgressMod},\"qm\":{row.QualityMod},\"steps\":[{log}]}}" : "";
    }

    private bool _baseDiffers;

    private static bool BrokenChain(in CraftState before, CraftAction a, CraftAction last)
        => a == CraftAction.AdvancedTouch && last == CraftAction.StandardTouch && before.Combo == Combo.None;

    /// <summary>已经查明原因的差异。返回 null 表示没有归因，对拍算失败。</summary>
    private string? Explain(string who, string field, CraftSpec s, CraftState before, CraftAction a, CraftAction last, CraftState ours, int x, int y)
    {
        var free = ActionInfo.Of(a).Has(ActionTraits.Free);
        if (who == "Artisan")
            return field switch
            {
                "制作力" when BrokenChain(before, a, last) => "已知 Artisan 的上级加工连击不要求中级加工也是连击",
                "稳手" or "良机" when free => "已知 Artisan 让不消耗作业次数的技能也推进稳手和良机",
                "良机" when a == CraftAction.HastyTouch && before.Expedience > 0 => "已知 对方让连续仓促刷新良机，raphael 有游戏内反例",
                "品质" when Math.Abs(x - y) == 1 => "已知 品质取整：都按单精度，Artisan 先乘内静再乘球色，和游戏内实例差 1",
                "奇迹时间" when a is CraftAction.DaringTouch or CraftAction.CarefulObservation => "已知 冒进、设计变动的动作时长估计不同",
                _ => null,
            };
        return field switch
        {
            "进展" or "品质" when _baseDiffers => "已知 Craftimizer 用浮点算基础值，整数边界少 1",
            "品质" when Math.Abs(x - y) == 1 => "已知 品质取整：我们按单精度，Craftimizer 按整数",
            "耐久" when ours.Progress >= s.MaxProgress && y == Math.Min(s.MaxDurability, x + 5) => "已知 Craftimizer 在制作完成后仍触发一次掌握",
            "良机" when a == CraftAction.HastyTouch && before.Expedience > 0 => "已知 对方让连续仓促刷新良机，raphael 有游戏内反例",
            "良机" when before.Condition == Condition.Primed => "已知 Craftimizer 让长持续延长工匠的良机",
            "球色" when before.Condition == Condition.Good && !s.GoodReturnsToNormal => "已知 Craftimizer 认为高难配方的高品质之后必为通常",
            "球色" when before.MaterialMiracleMs > 0 => "已知 Craftimizer 没有奇迹之材",
            _ => null,
        };
    }

    private void Compare(string who, CraftSpec s, CraftState before, CraftAction a, CraftAction last, CraftState ours, CraftState theirs, bool expedience)
    {
        void F(string field, int x, int y)
        {
            if (x != y) Diff(Explain(who, field, s, before, a, last, ours, x, y) ?? $"{who} {field} 技能 {ActionInfo.Of(a).Name}", () => $"{before} => 我们 {x} 对方 {y} (基础 {s.BaseProgress}/{s.BaseQuality})");
        }
        F("进展", ours.Progress, theirs.Progress); F("品质", ours.Quality, theirs.Quality); F("耐久", ours.Durability, theirs.Durability); F("制作力", ours.CP, theirs.CP);
        if (Simulator.IsFinished(s, ours)) return;
        F("次数", ours.Step, theirs.Step); F("内静", ours.InnerQuiet, theirs.InnerQuiet); F("俭约", ours.WasteNot, theirs.WasteNot); F("掌握", ours.Manipulation, theirs.Manipulation);
        F("阔步", ours.GreatStrides, theirs.GreatStrides); F("改革", ours.Innovation, theirs.Innovation); F("崇敬", ours.Veneration, theirs.Veneration); F("坚信", ours.MuscleMemory, theirs.MuscleMemory);
        F("最终确认", ours.FinalAppraisal, theirs.FinalAppraisal);
        if (expedience) F("良机", ours.Expedience, theirs.Expedience);
        F("绝技", ours.TrainedPerfectionActive ? 1 : 0, theirs.TrainedPerfectionActive ? 1 : 0); F("专心", ours.HeartAndSoulActive ? 1 : 0, theirs.HeartAndSoulActive ? 1 : 0);
        F("设计变动次数", ours.CarefulObservationLeft, s.Specialist ? theirs.CarefulObservationLeft : ours.CarefulObservationLeft);
        if (who == "Artisan") { F("稳手", ours.SteadyHand, theirs.SteadyHand); F("奇迹时间", ours.MaterialMiracleMs, theirs.MaterialMiracleMs); }
        else { F("连击", ours.Combo == Combo.Observe ? (int)Combo.StandardTouch : (int)ours.Combo, (int)theirs.Combo); F("球色", (int)ours.Condition, (int)theirs.Condition); }
    }

    private static AState ToArtisan(CraftState st, CraftSpec s, CraftAction last) => new()
    {
        Index = st.Step, Progress = st.Progress, Quality = st.Quality, Durability = st.Durability, RemainingCP = st.CP, Condition = (Artisan.CraftingLogic.CraftData.Condition)st.Condition,
        IQStacks = st.InnerQuiet, WasteNotLeft = st.WasteNot, ManipulationLeft = st.Manipulation, GreatStridesLeft = st.GreatStrides, InnovationLeft = st.Innovation, VenerationLeft = st.Veneration,
        MuscleMemoryLeft = st.MuscleMemory, FinalAppraisalLeft = st.FinalAppraisal, CarefulObservationLeft = st.CarefulObservationLeft, HeartAndSoulActive = st.HeartAndSoulActive, HeartAndSoulAvailable = st.HeartAndSoulReady,
        ExpedienceLeft = st.Expedience, QuickInnoLeft = st.QuickInnovationLeft, TrainedPerfectionAvailable = st.TrainedPerfectionReady, TrainedPerfectionActive = st.TrainedPerfectionActive,
        PrevComboAction = last == CraftAction.None ? Skills.None : (Skills)ActionInfo.Of(last).GameId, MaterialMiracleCharges = st.MaterialMiracleLeft, MaterialMiracleActive = st.MaterialMiracleMs > 0,
        MaterialMiracleSecondsLeft = st.MaterialMiracleMs / 1000f, SteadyHandCharges = st.SteadyHandLeft, SteadyHandLeft = st.SteadyHand,
    };

    private static CraftState FromArtisan(AState n, CraftSpec s) => new()
    {
        Step = (short)n.Index, Progress = Math.Min(n.Progress, s.MaxProgress), Quality = Math.Min(n.Quality, s.MaxQuality), Durability = (short)Math.Max(0, n.Durability), CP = (short)n.RemainingCP,
        InnerQuiet = s.Level < 11 ? (byte)0 : (byte)n.IQStacks, WasteNot = (byte)n.WasteNotLeft, Manipulation = (byte)n.ManipulationLeft, GreatStrides = (byte)n.GreatStridesLeft, Innovation = (byte)n.InnovationLeft,
        Veneration = (byte)n.VenerationLeft, MuscleMemory = (byte)n.MuscleMemoryLeft, FinalAppraisal = (byte)n.FinalAppraisalLeft, Expedience = (byte)n.ExpedienceLeft, SteadyHand = (byte)n.SteadyHandLeft,
        TrainedPerfectionActive = n.TrainedPerfectionActive, HeartAndSoulActive = n.HeartAndSoulActive, CarefulObservationLeft = (byte)n.CarefulObservationLeft, MaterialMiracleMs = (int)Math.Round(Math.Max(0, n.MaterialMiracleSecondsLeft) * 1000),
    };

    private static CZ.SimulationState ToCraftimizer(CraftState st, CZ.SimulationInput input)
    {
        var r = new CZ.SimulationState(input) { StepCount = st.Step - 1, Progress = st.Progress, Quality = st.Quality, Durability = st.Durability, CP = st.CP, Condition = (CZ.Condition)st.Condition };
        r.ActiveEffects = new() { InnerQuiet = st.InnerQuiet, WasteNot = st.WasteNot, Veneration = st.Veneration, GreatStrides = st.GreatStrides, Innovation = st.Innovation, FinalAppraisal = st.FinalAppraisal, MuscleMemory = st.MuscleMemory, Manipulation = st.Manipulation, Expedience = st.Expedience, TrainedPerfection = st.TrainedPerfectionActive, HeartAndSoul = st.HeartAndSoulActive };
        r.ActionStates = new() { Combo = st.Combo switch { Combo.BasicTouch => CZ.ActionProc.UsedBasicTouch, Combo.None => CZ.ActionProc.None, _ => CZ.ActionProc.AdvancedTouch }, CarefulObservationCount = (byte)(3 - st.CarefulObservationLeft), UsedHeartAndSoul = !st.HeartAndSoulReady, UsedQuickInnovation = st.QuickInnovationLeft == 0, UsedTrainedPerfection = !st.TrainedPerfectionReady };
        return r;
    }

    private static CraftState FromCraftimizer(CZ.SimulationState n, CraftSpec s) => new()
    {
        Step = (short)(n.StepCount + 1), Progress = Math.Min(n.Progress, s.MaxProgress), Quality = Math.Min(n.Quality, s.MaxQuality), Durability = (short)Math.Max(0, n.Durability), CP = (short)n.CP, Condition = (Condition)n.Condition,
        InnerQuiet = n.ActiveEffects.InnerQuiet, WasteNot = Math.Max(n.ActiveEffects.WasteNot, n.ActiveEffects.WasteNot2), Manipulation = n.ActiveEffects.Manipulation, GreatStrides = n.ActiveEffects.GreatStrides, Innovation = n.ActiveEffects.Innovation,
        Veneration = n.ActiveEffects.Veneration, MuscleMemory = n.ActiveEffects.MuscleMemory, FinalAppraisal = n.ActiveEffects.FinalAppraisal, Expedience = n.ActiveEffects.Expedience, TrainedPerfectionActive = n.ActiveEffects.TrainedPerfection,
        HeartAndSoulActive = n.ActiveEffects.HeartAndSoul, CarefulObservationLeft = (byte)(3 - n.ActionStates.CarefulObservationCount),
        Combo = n.ActionStates.Combo switch { CZ.ActionProc.UsedBasicTouch => Combo.BasicTouch, CZ.ActionProc.AdvancedTouch => Combo.StandardTouch, _ => Combo.None },
    };
}
