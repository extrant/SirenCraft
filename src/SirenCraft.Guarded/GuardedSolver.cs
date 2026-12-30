using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>显式加载实验模型。可复用模型，每次开工前必须新建会话。</summary>
public sealed class GuardedSolver
{
    private readonly Planner grades, quality;
    private readonly HorizonModel grade, duration;
    private readonly GradeCredit credit;
    private readonly DuelModel duel;
    private readonly SetupPolicy setup;
    private readonly PolicyPortfolio policy;
    private readonly GainDistribution gain;
    private readonly AdvantageNet robust, average;
    private readonly AzModel az;

    public GuardedSolver(ValueNet net, string directory)
    {
        string FileOf(string name) => Path.Combine(directory, name);
        grades = new Planner(net) { GuardedEstimates = true };
        quality = new Planner(net) { GuardedEstimates = true, TimePrice = Planner.UsualTimePrice };
        grade = HorizonModel.Load(FileOf("grade.json"));
        credit = GradeCredit.Load(FileOf("credit.json"));
        duel = DuelModel.Load(FileOf("duel.json"));
        setup = SetupPolicy.Load(FileOf("setup.bin"));
        policy = PolicyPortfolio.Load(FileOf("portfolio.json"));
        gain = GainDistribution.Load(FileOf("gain.json"));
        az = AzModel.Load(FileOf("az.json"));
        duration = HorizonModel.Load(FileOf("duration.json"));
        robust = AdvantageNet.Load(FileOf("advantage.json"));
        average = AdvantageNet.Load(FileOf("erm.json"));
    }

    /// <summary>单件高难收藏品。仅保进展，可能低于最低兑换档。返回 null 时不要开工。</summary>
    public ThresholdSession? PrepareCollectable(Recipe recipe, CraftSpec spec)
    {
        if (!spec.Expert || !recipe.Collectable || recipe.RequiredQuality != 0 ||
            recipe.MissionSeconds > 0 || spec.Banned != 0 || spec.Ladder != null) return null;
        int[] tiers = [spec.Tiers.Low, spec.Tiers.Mid, spec.Tiers.High];
        int top = tiers.Max();
        if (top <= 0 || top > spec.MaxQuality) return null;
        var advisor = new Advisor(grades, recipe, spec, top, depth: 2, ladderBelow: .10f);
        var session = new ThresholdSession(grades, spec, 0, tiers, beforeFirstGrade: advisor, adaptive: true);
        session.EnableTree();
        session.EnableGrade(grade);
        session.EnableReverse();
        session.EnableCredit(credit, selective: true);
        session.EnableDuel(duel);
        session.EnableRolling();
        return session.RequireProgress(Simulator.Initial(spec)) ? session : null;
    }

    /// <summary>单件高难 HQ。计时任务每步需先 ObserveElapsed，结束或中止后 StopAz。</summary>
    public HqSession? PrepareHq(Recipe recipe, CraftSpec spec, bool lowLatency = false, int marginMs = 100)
    {
        if (!spec.Expert || !recipe.CanHq || recipe.Collectable || spec.Level != 100 ||
            recipe.RequiredQuality != 0 || spec.MinimumQuality != 0 || spec.InitialQuality != 0 ||
            spec.Banned != 0 || spec.Ladder != null) return null;
        var session = policy.Prepare(recipe, spec, quality, setup, out _, useMiracle: true);
        if (session == null || !session.ConfigureStopping(marginMs, gain)) return null;
        session.EnableConversion();
        session.EnableAnytime(az, duration, robust, average, fixedWork: true, uncertain: true,
            allocate: true, balanced: lowLatency);
        return session;
    }
}
