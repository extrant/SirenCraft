using System.Runtime.CompilerServices;

namespace SirenCraft.Core;

public enum CraftOutcome : byte
{
    InProgress,
    /// <summary>耐久归零，制作失败</summary>
    Broken,
    /// <summary>进展完成，但没达到配方的必要品质或最低收藏价值</summary>
    BelowRequirement,
    /// <summary>制作成功</summary>
    Completed,
}

/// <summary>
/// 制作规则。全部是纯函数：给定状态、技能、是否成功、下一个制作状态，得到新状态。
/// 随机性只出现在 <see cref="Step(CraftSpec, in CraftState, CraftAction, ref Rng)"/>，求解器可以绕开它逐个枚举结果。
/// </summary>
public static class Simulator
{
    public const int MaxInnerQuiet = 10;
    /// <summary>奇迹之材持续时间</summary>
    public static readonly int MaterialMiracleDurationMs = ActionInfo.Of(CraftAction.MaterialMiracle).LastsMs;
    private static readonly int StridesPercent = ActionInfo.Of(CraftAction.GreatStrides).Percent, InnovationPercent = ActionInfo.Of(CraftAction.Innovation).Percent,
        VenerationPercent = ActionInfo.Of(CraftAction.Veneration).Percent, MusclePercent = ActionInfo.Of(CraftAction.MuscleMemory).Percent, WastePercent = ActionInfo.Of(CraftAction.WasteNot).Percent,
        ManipulationRestore = ActionInfo.Of(CraftAction.Manipulation).RestoreDurability, PerQuiet = ActionInfo.Of(CraftAction.ByregotsBlessing).PerInnerQuiet, BlessingMost = ActionInfo.Of(CraftAction.ByregotsBlessing).MaxEfficiency;

    public static CraftState Initial(CraftSpec s) => new()
    {
        Step = 1,
        Durability = (short)s.MaxDurability,
        CP = (short)s.MaxCP,
        Quality = Math.Min(s.InitialQuality, s.MaxQuality),
        Condition = Condition.Normal,
        TrainedPerfectionReady = s.Level >= ActionInfo.Of(CraftAction.TrainedPerfection).Level && !s.IsBanned(CraftAction.TrainedPerfection),
        HeartAndSoulReady = s.Specialist && s.Level >= ActionInfo.Of(CraftAction.HeartAndSoul).Level && !s.IsBanned(CraftAction.HeartAndSoul),
        QuickInnovationLeft = (byte)(s.Specialist && s.Level >= ActionInfo.Of(CraftAction.QuickInnovation).Level && !s.IsBanned(CraftAction.QuickInnovation) ? ActionInfo.Of(CraftAction.QuickInnovation).Uses : 0),
        CarefulObservationLeft = (byte)(s.Specialist && s.Level >= ActionInfo.Of(CraftAction.CarefulObservation).Level && !s.IsBanned(CraftAction.CarefulObservation) ? ActionInfo.Of(CraftAction.CarefulObservation).Uses : 0),
        MaterialMiracleLeft = (byte)(s.IsBanned(CraftAction.MaterialMiracle) ? 0 : s.MaterialMiracleCharges),
        SteadyHandLeft = (byte)(s.IsBanned(CraftAction.SteadyHand) ? 0 : s.SteadyHandCharges),
    };

    public static CraftOutcome Outcome(CraftSpec s, in CraftState st)
    {
        if (st.Progress >= s.MaxProgress)
            return st.Quality >= s.MinimumQuality ? CraftOutcome.Completed : CraftOutcome.BelowRequirement;
        return st.Durability <= 0 ? CraftOutcome.Broken : CraftOutcome.InProgress;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFinished(CraftSpec s, in CraftState st) => st.Progress >= s.MaxProgress || st.Durability <= 0;

    public static ActionError Check(CraftSpec s, in CraftState st, CraftAction a)
    {
        if (IsFinished(s, st))
            return ActionError.CraftFinished;
        if (s.Level < ActionInfo.Of(a).Level)
            return ActionError.LevelTooLow;
        if (s.IsBanned(a))
            return ActionError.Banned;

        var error = a switch
        {
            CraftAction.None => ActionError.NotAvailable,
            CraftAction.IntensiveSynthesis or CraftAction.PreciseTouch or CraftAction.TricksOfTheTrade
                => IsGood(st.Condition) || st.HeartAndSoulActive ? ActionError.None : ActionError.NeedsGood,
            CraftAction.PrudentSynthesis or CraftAction.PrudentTouch => st.WasteNot == 0 ? ActionError.None : ActionError.WasteNotActive,
            CraftAction.MuscleMemory or CraftAction.Reflect => st.Step == 1 ? ActionError.None : ActionError.FirstStepOnly,
            CraftAction.TrainedEye => st.Step != 1 ? ActionError.FirstStepOnly : s.TrainedEyeAllowed ? ActionError.None : ActionError.RecipeNotEligible,
            CraftAction.TrainedFinesse => st.InnerQuiet == MaxInnerQuiet ? ActionError.None : ActionError.NeedsInnerQuiet,
            CraftAction.ByregotsBlessing => st.InnerQuiet > 0 ? ActionError.None : ActionError.NeedsInnerQuiet,
            CraftAction.DaringTouch => st.Expedience > 0 ? ActionError.None : ActionError.NeedsExpedience,
            CraftAction.Manipulation => s.ManipulationUnlocked ? ActionError.None : ActionError.NotAvailable,
            CraftAction.TrainedPerfection => st.TrainedPerfectionReady ? ActionError.None : ActionError.NoChargesLeft,
            CraftAction.CarefulObservation => !s.Specialist ? ActionError.NotAvailable : st.CarefulObservationLeft > 0 ? ActionError.None : ActionError.NoChargesLeft,
            CraftAction.HeartAndSoul => !s.Specialist ? ActionError.NotAvailable : st.HeartAndSoulReady ? ActionError.None : ActionError.NoChargesLeft,
            CraftAction.QuickInnovation => !s.Specialist ? ActionError.NotAvailable : st.QuickInnovationLeft == 0 ? ActionError.NoChargesLeft
                : st.Innovation > 0 ? ActionError.InnovationActive : ActionError.None,
            CraftAction.MaterialMiracle => s.MaterialMiracleCharges == 0 ? ActionError.NotAvailable
                : st.MaterialMiracleLeft > 0 && st.MaterialMiracleMs <= 0 ? ActionError.None : ActionError.NoChargesLeft,
            CraftAction.SteadyHand => s.SteadyHandCharges == 0 ? ActionError.NotAvailable : st.SteadyHandLeft > 0 ? ActionError.None : ActionError.NoChargesLeft,
            _ => ActionError.None,
        };
        if (error != ActionError.None)
            return error;
        return st.CP >= CPCost(st, a) ? ActionError.None : ActionError.NotEnoughCP;
    }

    private static bool IsGood(Condition c) => c is Condition.Good or Condition.Excellent;

    public static int CPCost(in CraftState st, CraftAction a)
    {
        int cost = a switch
        {
            CraftAction.StandardTouch when st.Combo == Combo.BasicTouch => ActionInfo.Of(a).ComboCP,
            CraftAction.AdvancedTouch when st.Combo is Combo.StandardTouch or Combo.Observe => ActionInfo.Of(a).ComboCP,
            _ => ActionInfo.Of(a).CP,
        };
        return st.Condition == Condition.Pliant ? (cost + 1) / 2 : cost;
    }

    /// <summary>俭约时实际消耗的耐久，向上取整</summary>
    public static int Wasted(int durability) => (durability * (100 - WastePercent) + 99) / 100;

    public static int DurabilityCost(in CraftState st, CraftAction a)
    {
        int cost = ActionInfo.Of(a).Durability;
        if (cost == 0 || st.TrainedPerfectionActive)
            return 0;
        if (st.WasteNot > 0)
            cost = Wasted(cost);
        if (st.Condition is Condition.Sturdy or Condition.Robust)
            cost = (cost + 1) / 2;
        return cost;
    }

    /// <summary>成功率，0 到 1。</summary>
    public static double SuccessRate(in CraftState st, CraftAction a)
    {
        int p = ActionInfo.Of(a).SuccessPercent;
        if (p == 100 || st.SteadyHand > 0)
            return 1;
        return (st.Condition == Condition.Centered ? p + 25 : p) / 100.0;
    }

    /// <summary>技能成功时增加的进展（未按难度截断）。</summary>
    public static int ProgressGain(CraftSpec s, in CraftState st, CraftAction a)
    {
        var efficiency = ActionInfo.ProgressAt(s.Level, a);
        if (efficiency == 0)
            return 0;
        if (a == CraftAction.Groundwork && st.Durability < DurabilityCost(st, a))
            efficiency /= 2;
        // 全程整数，最后才向下取整。增益相加，制作状态相乘。
        var buff = 100 + (st.MuscleMemory > 0 ? MusclePercent : 0) + (st.Veneration > 0 ? VenerationPercent : 0);
        var condition = st.Condition == Condition.Malleable ? 3 : 2;
        return (int)((long)s.BaseProgress * efficiency * buff * condition / 20000);
    }

    /// <summary>技能成功时增加的品质（未按上限截断）。</summary>
    public static int QualityGain(CraftSpec s, in CraftState st, CraftAction a)
    {
        var efficiency = ActionInfo.QualityAt(s.Level, a);
        if (efficiency == 0)
            return 0;
        if (efficiency == ActionInfo.Full)
            return s.MaxQuality;
        if (a == CraftAction.ByregotsBlessing)
            efficiency = Math.Min(BlessingMost, efficiency + PerQuiet * st.InnerQuiet);

        // 按单精度、固定顺序计算，不要改成整数或双精度，也不要调换顺序：结果会在整数边界差 1。游戏内的例子，都是坯料加工：
        // 基础 430、内静 3、改革，得 1676，精确值是 1677（Artisan 作者核对）；
        // 基础 300、内静 3、阔步加改革、高品质，得 2925；球色放在内静后面乘会得 2924（issue #5）。
        var buff = 1f + (st.GreatStrides > 0 ? StridesPercent / 100f : 0f) + (st.Innovation > 0 ? InnovationPercent / 100f : 0f);
        var innerQuiet = 1f + st.InnerQuiet / 10f;
        var condition = st.Condition switch
        {
            Condition.Good => s.GoodMultiplier,
            Condition.Excellent => 4f,
            Condition.Poor => 0.5f,
            _ => 1f,
        };
        if (!s.Rules.SinglePrecisionQuality)
            return (int)((long)s.BaseQuality * efficiency * (int)(buff * 2) * (10 + st.InnerQuiet) * (int)(condition * 4) / 8000);
        var q = s.BaseQuality * (float)efficiency / 100f;
        q *= buff;
        q *= condition;
        q *= innerQuiet;
        return (int)q;
    }

    /// <summary>这个技能之后，制作状态是否重新变化。</summary>
    public static bool ChangesCondition(CraftSpec s, CraftAction a) => !ActionInfo.Of(a).Has(ActionTraits.Free) || a == CraftAction.CarefulObservation
        || a == CraftAction.MaterialMiracle && s.Rules.MiracleChangesConditionAtOnce;

    /// <summary>技能之后各个制作状态出现的概率，下标是 <see cref="Condition"/>。</summary>
    public static ReadOnlySpan<double> NextConditionOdds(CraftSpec s, in CraftState st, CraftAction a)
    {
        if (!ChangesCondition(s, a))
            return s.Certain(st.Condition);
        return MiracleActiveAfter(st, a) ? s.MiracleOdds : s.OddsAfter(st.Condition);
    }

    // 动作耗时决定奇迹之材（45 秒）能覆盖几次作业
    private static int DurationMs(CraftAction a) => (int)(ActionInfo.Of(a).Seconds * 1000);

    private static bool MiracleActiveAfter(in CraftState st, CraftAction a) => a == CraftAction.MaterialMiracle || st.MaterialMiracleMs > DurationMs(a);

    /// <summary>
    /// 执行一个技能。调用前应先用 <see cref="Check"/> 确认可用；<paramref name="next"/> 只在制作状态会变化时采用。
    /// </summary>
    public static CraftState Apply(CraftSpec s, in CraftState st, CraftAction a, bool success, Condition next)
    {
        ref readonly var info = ref ActionInfo.Of(a);
        var free = info.Has(ActionTraits.Free);
        var n = st;

        // 消耗
        n.CP = (short)(st.CP - CPCost(st, a));
        n.Durability = (short)Math.Max(0, st.Durability - DurabilityCost(st, a));
        if (info.Durability > 0)
            n.TrainedPerfectionActive = false;

        // 进展与品质
        if (success)
        {
            var progress = ProgressGain(s, st, a);
            if (progress > 0)
            {
                n.MuscleMemory = 0;
                n.Progress = Math.Min(st.Progress + progress, s.MaxProgress);
                if (n.Progress >= s.MaxProgress && st.FinalAppraisal > 0)
                {
                    n.Progress = s.MaxProgress - 1;
                    n.FinalAppraisal = 0;
                }
            }
            if (info.Has(ActionTraits.Quality))
            {
                n.Quality = Math.Min(st.Quality + QualityGain(s, st, a), s.MaxQuality);
                n.GreatStrides = 0;
                n.InnerQuiet = (byte)InnerQuietAfter(s, st, a);
            }
        }

        // 只有借助专心致志时才消耗它；本来就是高品质时保留
        if (st.HeartAndSoulActive && !IsGood(st.Condition) && a is CraftAction.IntensiveSynthesis or CraftAction.PreciseTouch or CraftAction.TricksOfTheTrade)
            n.HeartAndSoulActive = false;

        if (IsFinished(s, n))
        {
            if (!free) n.Step++;
            n.Combo = Combo.None;
            return n;
        }

        // 作业结束：掌握恢复耐久，增益减一次
        if (!free)
        {
            n.Step++;
            if (st.Manipulation > 0 && a != CraftAction.Manipulation)
                n.Durability = (short)Math.Min(s.MaxDurability, n.Durability + ManipulationRestore);
            Tick(ref n.WasteNot); Tick(ref n.Manipulation); Tick(ref n.GreatStrides); Tick(ref n.Innovation); Tick(ref n.Veneration);
            Tick(ref n.MuscleMemory); Tick(ref n.FinalAppraisal); Tick(ref n.SteadyHand); Tick(ref n.Expedience);
        }

        else if (s.Rules.FreeActionsClearExpedience) n.Expedience = 0;

        // 新效果
        var extra = st.Condition == Condition.Primed ? 2 : 0;
        var turns = ActionInfo.TurnsAt(s.Level, a);
        switch (a)
        {
            case CraftAction.WasteNot or CraftAction.WasteNot2: n.WasteNot = (byte)(turns + extra); break;
            case CraftAction.Manipulation: n.Manipulation = (byte)(turns + extra); break;
            case CraftAction.GreatStrides: n.GreatStrides = (byte)(turns + extra); break;
            case CraftAction.Innovation: n.Innovation = (byte)(turns + extra); break;
            case CraftAction.Veneration: n.Veneration = (byte)(turns + extra); break;
            case CraftAction.MuscleMemory: n.MuscleMemory = (byte)(turns + extra); break;
            case CraftAction.FinalAppraisal: n.FinalAppraisal = (byte)(turns + extra); break;
            case CraftAction.QuickInnovation: n.Innovation = (byte)(turns + extra); n.QuickInnovationLeft--; break;
            case CraftAction.HeartAndSoul: n.HeartAndSoulActive = true; n.HeartAndSoulReady = false; break;
            case CraftAction.CarefulObservation: n.CarefulObservationLeft--; break;
            case CraftAction.TrainedPerfection: n.TrainedPerfectionActive = true; n.TrainedPerfectionReady = false; break;
            case CraftAction.SteadyHand: n.SteadyHand = (byte)(turns + (s.Rules.PrimedExtendsSteadyHand ? extra : 0)); n.SteadyHandLeft--; break;
            case CraftAction.MastersMend or CraftAction.ImmaculateMend: n.Durability = (short)Math.Min(s.MaxDurability, n.Durability + info.RestoreDurability); break;
            case CraftAction.TricksOfTheTrade: n.CP = (short)Math.Min(s.MaxCP, n.CP + info.RestoreCP); break;
            // 良机状态下再用仓促不会刷新良机（raphael-rs #357 的游戏内测试）；低等级时没有这个效果，turns 是 0
            case CraftAction.HastyTouch when success && st.Expedience == 0: n.Expedience = turns; break;
        }

        n.MaterialMiracleMs = Math.Max(0, st.MaterialMiracleMs - DurationMs(a));
        if (a == CraftAction.MaterialMiracle)
        {
            n.MaterialMiracleMs = MaterialMiracleDurationMs;
            n.MaterialMiracleLeft--;
        }

        if (!free || s.Rules.FreeActionsBreakCombo)
            n.Combo = ComboAfter(s, st, a);
        if (ChangesCondition(s, a))
            n.Condition = next;
        return n;
    }

    private static int InnerQuietAfter(CraftSpec s, in CraftState st, CraftAction a)
    {
        if (a == CraftAction.ByregotsBlessing || s.Level < 11)
            return 0;
        ref readonly var info = ref ActionInfo.Of(a);
        var gain = 1 + info.InnerQuiet + (st.Combo == Combo.BasicTouch ? info.ComboInnerQuiet : 0);
        return Math.Min(MaxInnerQuiet, st.InnerQuiet + gain);
    }

    private static Combo ComboAfter(CraftSpec s, in CraftState st, CraftAction a) => a switch
    {
        CraftAction.BasicTouch => Combo.BasicTouch,
        // 上级加工的连击要求中级加工本身也是连击打出来的
        CraftAction.StandardTouch when st.Combo == Combo.BasicTouch || s.Rules.LooseAdvancedTouchCombo => Combo.StandardTouch,
        CraftAction.Observe => Combo.Observe,
        _ => Combo.None,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Tick(ref byte turns)
    {
        if (turns > 0) turns--;
    }

    /// <summary>按真实概率掷一次成功与否、掷一次下一个制作状态，然后执行。每次都固定消耗两个随机数，便于用同一批随机数对比不同打法。</summary>
    public static CraftState Step(CraftSpec s, in CraftState st, CraftAction a, ref Rng rng)
        => Step(s, st, a, rng.NextDouble(), rng.NextDouble(), out _);

    public static CraftState Step(CraftSpec s, in CraftState st, CraftAction a, double successRoll, double conditionRoll, out bool success)
    {
        success = successRoll < SuccessRate(st, a);
        return Apply(s, st, a, success, Pick(NextConditionOdds(s, st, a), conditionRoll));
    }

    private static Condition Pick(ReadOnlySpan<double> odds, double roll)
    {
        var last = Condition.Normal;
        for (var i = 0; i < odds.Length; i++)
        {
            if (odds[i] <= 0) continue;
            last = (Condition)i;
            roll -= odds[i];
            if (roll < 0) break;
        }
        return last;
    }
}
