using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    /// <summary>Opt-in experiment for the preflight and a single subsequent craft.
    /// No advice changes stats. Null means do not start. Distillation is off by default.</summary>
    public static HqSession? PrepareOpportunity(Recipe recipe, CraftSpec spec, Planner planner,
        SetupPolicy policy, bool useMiracle = false, SafeStudent? distilled = null, double extraStepSeconds = 0)
    {
        if (!double.IsFinite(extraStepSeconds) || extraStepSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(extraStepSeconds));
        // Bound action count from above using the shortest animation. Reduce
        // the clock before preflight so all witnesses see the same budget.
        if (extraStepSeconds > 0 && recipe.MissionSeconds > 0)
        {
            double shortest = double.MaxValue;
            foreach (ref readonly var a in ActionInfo.All)
                if (a.Action != None) shortest = Math.Min(shortest, a.Seconds);
            int cap = (int)Math.Floor(recipe.MissionSeconds * shortest / (shortest + extraStepSeconds));
            if (cap <= 1) return null;
            recipe = recipe with { MissionSeconds = cap };
        }
        var game = PrepareAdaptive(recipe, spec, planner, policy, Scoring.Curve, useMiracle);
        if (game == null) return null;
        game.EnableAdaptiveDepth(valueReserve: true);
        game.ConfigureOpportunity(true, distilled);
        return game;
    }

    private bool economics;
    private SafeStudent? student;
    private Planner? patient;
    public int Repriced { get; private set; }
    public int Imitated { get; private set; }
    public int Deferred { get; private set; }

    /// <summary>Optional opportunity scoring. Always keeps the existing per-outcome witness.</summary>
    public void ConfigureOpportunity(bool priceQuality, SafeStudent? distilled = null, bool allowTime = true)
    {
        if (turns != 0) throw new InvalidOperationException("Configure before starting");
        if (!spec.Expert) return;
        economics = priceQuality;
        student = distilled;
        patient = allowTime ? new Planner(planner.Net)
        {
            TimePrice = 0,
            Inner = planner.Inner,
            GuardedEstimates = planner.GuardedEstimates
        } : null;
    }

    // Use animation slack only when both the resource and progress budgets allow it.
    private Planner SearchPlanner(CraftState x)
    {
        if (patient == null || pressure <= 0 || x.Quality >= spec.MaxQuality) return planner;
        double work = (spec.MaxProgress - x.Progress) / (double)spec.BaseProgress;
        double seconds = 33 + .34 * x.CP + 1.2 * x.Durability + 1.8 * work;
        return remaining > seconds ? patient : planner;
    }

    // Residual tie-break only. The network has already priced most resource effects.
    // Measure the HQ conversion of spending a touch-equivalent in this state.
    private CraftAction Reprice(CraftState x, CraftAction first, Planner search)
    {
        if (!economics || pressure <= 0 || x.Step <= 1 || x.Quality >= spec.MaxQuality ||
            first == None || x.CP < 18 || options.Count < 2) return first;
        double unit = spec.BaseQuality * (1 + .1 * x.InnerQuiet);
        double uplift = Hq(Math.Min(spec.MaxQuality, x.Quality + (int)unit)) - Hq(x.Quality);
        double price = pressure * Math.Clamp(uplift, .025, .12) / 200;
        double Credit(CraftState y)
        {
            if (y.Progress >= spec.MaxProgress) return 0;
            // Value resource changes jointly, including repair ticks, progress
            // displacement and the setup value of Inner Quiet.
            double durability = y.Durability - x.Durability + 5 * (y.Manipulation - x.Manipulation)
                + 10 * ((y.TrainedPerfectionReady || y.TrainedPerfectionActive ? 1 : 0) -
                     (x.TrainedPerfectionReady || x.TrainedPerfectionActive ? 1 : 0));
            return y.CP - x.CP + 1.75 * durability + 4.2 * (y.Progress - x.Progress) / spec.BaseProgress +
                13 * (y.Quality - x.Quality) / unit + 6 * (y.InnerQuiet - x.InnerQuiet) +
                3 * (y.Innovation - x.Innovation) + 5 * (y.GreatStrides - x.GreatStrides) +
                2 * (y.Veneration - x.Veneration) + 5 * (y.WasteNot - x.WasteNot);
        }
        double Score(Choice c)
        {
            double p = Simulator.SuccessRate(x, c.Action);
            double resource = p * Credit(Simulator.Apply(spec, x, c.Action, true, Condition.Normal));
            if (p < 1) resource += (1 - p) * Credit(Simulator.Apply(spec, x, c.Action, false, Condition.Normal));
            return c.Value - search.TimePrice * c.Seconds + price * Math.Clamp(resource, -30, 30);
        }
        int index = options.FindIndex(c => c.Action == first);
        if (index < 0) return first;
        double best = Score(options[index]) + .00035;
        var selected = first;
        foreach (var c in options)
        {
            if (c.Action == first) continue;
            double score = Score(c);
            if (score > best && Allowed(x, c.Action)) { best = score; selected = c.Action; }
        }
        if (selected != first) Repriced++;
        return selected;
    }

    private CraftAction FastPath(CraftState x)
    {
        if (student == null || x.Step == 1 || x.Quality >= spec.MaxQuality ||
            x.CP < 45 || x.Durability < 10 || x.FinalAppraisal > 0) return None;
        var a = student.Predict(spec, x);
        if (a == None || Simulator.Check(spec, x, a) != ActionError.None ||
            Simulator.ProgressGain(spec, x, a) >= spec.MaxProgress - x.Progress ||
            !Allowed(x, a)) { Deferred++; return None; }
        Imitated++;
        return a;
    }
}
