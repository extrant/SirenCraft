using System.Text.Json;
using Dalamud.Plugin.Services;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>
/// 把每次制作记到本机文件，一行一局，用来核对球色概率、技能耗时和模拟器规则。
/// 不联网，不记角色名、服务器或任何能认出人的内容。
/// </summary>
public sealed class Recorder(string directory, IPluginLog log)
{
    internal sealed record Line(DateTime Time, int Recipe, int Level, int Craftsmanship, int Control, int Cp, bool Specialist, bool FromStart, CraftOutcome Outcome, int Quality, int MaxQuality, int Unexplained, int DelineationsBefore, int DelineationsAfter, bool Auto, IReadOnlyList<LiveStep> Steps);

    private readonly Lock _gate = new();
    private readonly List<Line> _history = [];
    private int _pending;
    public bool Saving => Volatile.Read(ref _pending) != 0;
    public string Directory { get; } = directory;
    /// <summary>普通配方里随机抽出的球色：总数和高品质次数，90 级以上配方单独算</summary>
    public (int Total, int Good) High { get; private set; }
    public (int Total, int Good) Low { get; private set; }
    public int Crafts { get; private set; }

    // Only the monthly files written by this recorder belong to the archive.
    private IEnumerable<string> Months()
    {
        if (!System.IO.Directory.Exists(Directory)) yield break;
        if (File.GetAttributes(Directory).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unexpected records directory link");
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "????-??.jsonl"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)
                && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                yield return path;
    }

    internal Line[] Snapshot()
    {
        lock (_gate) return _history.OrderByDescending(x => x.Time).ToArray();
    }

    public void Load(GameData data)
    {
        lock (_gate)
        {
            Reset();
            try
            {
                foreach (var file in Months())
                    foreach (var text in File.ReadLines(file))
                        try
                        {
                            if (JsonSerializer.Deserialize<Line>(text, SolveService.Json) is { Steps: not null } x
                                && x.Steps.All(s => s != null)) Count(data, x);
                        }
                        catch (JsonException) { } // Ignore incomplete lines.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Warning(e, "读取制作记录失败");
            }
        }
    }

    private void Reset()
    {
        _history.Clear();
        Crafts = 0;
        High = Low = default;
    }

    // Serialize with the writer. Never let an unconfirmed new craft disappear.
    internal bool Clear(GameData data, int confirmedCount)
    {
        lock (_gate)
        {
            if (Saving || Crafts != confirmedCount || confirmedCount <= 0) return false;
            try
            {
                foreach (var path in Months().ToArray()) File.Delete(path);
                Reset();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Warning(e, "清空制作记录失败");
                Load(data);
                return false;
            }
        }
    }

    public void Save(GameData data, LiveCraft live, CraftOutcome outcome, bool auto)
    {
        if (live.Who is not { } who || live.Steps.Count == 0) return;
        var line = new Line(DateTime.UtcNow, who.Recipe, who.Level, who.Craftsmanship, who.Control, who.Cp, who.Specialist, live.FromStart, outcome, live.State.Quality, live.Spec!.MaxQuality, live.Unexplained, live.Delineations.Start, live.Delineations.Now, auto, [.. live.Steps]);
        var text = JsonSerializer.Serialize(line, SolveService.Json) + "\n";
        Interlocked.Increment(ref _pending);
        Task.Run(() =>
        {
            try
            {
                lock (_gate)
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    File.AppendAllText(Path.Combine(Directory, $"{line.Time:yyyy-MM}.jsonl"), text);
                    Count(data, line);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Warning(e, "制作记录没有写成"); }
            finally { Interlocked.Decrement(ref _pending); }
        });
    }

    private void Count(GameData data, Line x)
    {
        lock (_gate)
        {
            _history.Add(x);
            Crafts++;
            if (!data.Recipes.TryGetValue(x.Recipe, out var r) || r.ExpertFlag) return;
            // 高品质、最高品质之后的球色是固定的，只数真正抽出来的
            var drawn = x.Steps.Where(s => s.Drawn && s.Action != CraftAction.None).ToArray();
            var good = drawn.Count(s => s.Next == Core.Condition.Good);
            if (data.RecipeLevels[r.RecipeLevel].Level >= 90) High = (High.Total + drawn.Length, High.Good + good);
            else Low = (Low.Total + drawn.Length, Low.Good + good);
        }
    }
}
