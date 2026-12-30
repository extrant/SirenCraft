using SirenCraft.Core;
using System.Text.Json;
namespace SirenCraft.Solver;

// Each eligible episode contributes at most once per cell. IDs and
// absolute equipment tiers never enter the model.
public sealed class GradeCredit
{
    internal const int Size = 24;
    public sealed record Cell(int Episodes, double Miss, double Constraint, double Changed);
    readonly Cell[] cells;
    public static GradeCredit Load(string path) => new(JsonSerializer.Deserialize<Cell[]>(File.ReadAllText(path)) ?? []);
    internal GradeCredit(Cell[] data)
    {
        if (data.Length != Size || data.Any(x => x.Episodes < 0 || !Unit(x.Miss) || !Unit(x.Constraint) || !Unit(x.Changed)))
            throw new InvalidDataException("Invalid credit table");
        cells = data;
        static bool Unit(double x) => x >= 0 && x <= 1;
    }
    internal static int Key(CraftSpec s, CraftState x, int target)
    {
        double left = (s.MaxProgress - x.Progress) / (double)s.BaseProgress;
        double quality = (target - x.Quality) / (double)s.BaseQuality;
        double available = x.Durability + 5 * x.Manipulation + x.CP / 2.7;
        int pressure = available < left * 4 ? 2 : available < left * 7 ? 1 : 0;
        return pressure * 8 + (quality > 30 ? 4 : 0) + (x.InnerQuiet >= 8 ? 2 : 0) + (left > 9 ? 1 : 0);
    }
    internal Cell Get(CraftSpec s, CraftState x, int target) => cells[Key(s, x, target)];
}
