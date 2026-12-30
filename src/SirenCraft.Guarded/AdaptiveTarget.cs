using SirenCraft.Core;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    public enum Scoring { Fixed, Pressure, Curve }
    private CraftSpec?[]? scales;
    private double pressure;
    private Scoring scoring;
    public int Adjustments { get; private set; }

    /// <summary>Call before starting. Returns null if neither the old policy nor
    /// the extended completion table has a verified opening. Only newly rescued
    /// ordinary crafts use the contingent policy. The miracle option additionally
    /// requires a certificate without any new Waste Not buff.</summary>
    public static HqSession? PrepareAdaptive(Recipe recipe, CraftSpec spec, Planner planner, SetupPolicy policy,
        Scoring scoring = Scoring.Curve, bool useMiracle = false)
    {
        if (!Enum.IsDefined(scoring)) throw new ArgumentOutOfRangeException(nameof(scoring));
        var session = Prepare(recipe, spec, planner, policy);
        if (session == null && CompletionTable.Supports(spec) && !spec.Expert)
        {
            var table = new CompletionTable(spec);
            var route = table.Opening();
            if (route == null) return null;
            session = new HqSession(recipe, spec, planner, null, 0, .5f, mode: HqSearchMode.Midgame, policy: policy);
            if (!session.Fits(route) || !session.Replay(Simulator.Initial(spec), route)) return null;
            session.contingency = new ContingentPlan(spec, table, route, recipe.MissionSeconds == 0, useMiracle);
        }
        if (session == null || !spec.Expert || scoring == Scoring.Fixed) return session;
        session.scoring = scoring;
        session.scales = new CraftSpec?[6];
        double work = 1.35 * spec.MaxProgress / spec.BaseProgress +
            (spec.MaxQuality - spec.InitialQuality) / (double)spec.BaseQuality;
        session.pressure = Math.Clamp((work / (spec.MaxCP + 2.0 * spec.MaxDurability) - .218) / .062, 0, 1);
        return session;
    }

    // The completion certificate is independent of this score. As the finish
    // gets close, release the added weight and concentrate on the HQ curve.
    private CraftSpec Target(in CraftState st)
    {
        if (scales == null || pressure <= 0) return ladder;
        double progress = (spec.MaxProgress - st.Progress) / (double)spec.MaxProgress;
        double resources = (st.CP + 2 * st.Durability) / (double)(spec.MaxCP + 2 * spec.MaxDurability);
        int band = (int)Math.Round(5 * pressure * Math.Clamp(.25 + Math.Max(progress, resources), 0, 1));
        if (band == 0) return ladder;
        Adjustments++;
        if (scales[band] != null) return scales[band]!;
        float finish = .05f + band * (scoring == Scoring.Curve ? .024f : .065f);
        var points = new List<(CraftSpec Goal, float Gain)> { (spec, finish) };
        float last = finish;
        int[] goals = scoring == Scoring.Curve ? [20, 35, 45, 55, 65, 70, 73, 76, 79, 82, 86, 90, 95, 100] :
            [45, 60, 70, 75, 80, 85, 90, 95, 100];
        foreach (int pct in goals)
        {
            int q = (int)Math.Ceiling(spec.MaxQuality * pct / 100.0);
            float value = finish + (1 - finish) * CraftFactory.HqPercent(q, spec.MaxQuality) / 100f;
            points.Add((spec.With(goal: q), value - last));
            last = value;
        }
        return scales[band] = spec.With(goal: spec.MaxQuality, ladder: points.ToArray());
    }
}
