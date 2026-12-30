using System.Text.Json;
using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

// The unit of evidence is one craft, not an action, rollout or RNG draw.
public sealed class DuelModel
{
    public sealed record Cell(int Count, double Delta, double Error);
    internal const int Groups = 16;
    private readonly Cell[] cells;
    internal DuelModel(Cell[] data)
    {
        if (data.Length != Groups || data.Any(x => x.Count < 0 || !double.IsFinite(x.Delta)
            || Math.Abs(x.Delta) > 1 || !double.IsFinite(x.Error) || x.Error < 0))
            throw new InvalidDataException("Invalid duel model");
        cells = data;
    }
    public static DuelModel Load(string file) => new(JsonSerializer.Deserialize<Cell[]>(File.ReadAllText(file)) ?? []);
    internal static int Key(CraftSpec spec, CraftState x, CraftAction resource)
    {
        int kind = resource is Observe or FinalAppraisal ? 0 :
            ActionInfo.Of(resource).Has(ActionTraits.Progress) ? 1 : resource == TricksOfTheTrade ? 2 : 3;
        return kind * 4 + (x.CP <= 200 ? 2 : 0) + (spec.MaxProgress - x.Progress > 6 * spec.BaseProgress ? 1 : 0);
    }
    internal bool PreferAdvisor(CraftSpec spec, CraftState x, CraftAction resource)
    {
        var c = cells[Key(spec, x, resource)];
        return c.Count >= 16 && c.Delta > 1.28 * c.Error + .005;
    }
}
