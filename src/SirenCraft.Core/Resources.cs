using System.Text.Json;

namespace SirenCraft.Core;

/// <summary>编译时打包进程序的数据：技能表和版本。随 data 一起更新，换了要重新编译。</summary>
public static class Resources
{
    private static Stream Open(string name) => typeof(Resources).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"程序里没有 {name}");

    internal static IEnumerable<Dictionary<string, string>> Table(string name)
    {
        using var reader = new StreamReader(Open(name));
        var head = reader.ReadLine()!.Split('\t');
        while (reader.ReadLine() is { } line)
            if (line.Length > 0)
                yield return head.Zip(line.Split('\t')).ToDictionary(x => x.First, x => x.Second);
    }

    /// <summary>现在的满级，取自配方表里最高的等级</summary>
    public static readonly int TopLevel = Version("top_level") ?? 100;

    private static int? Version(string key)
    {
        using var json = JsonDocument.Parse(Open("version.json"));
        return json.RootElement.TryGetProperty(key, out var v) ? v.GetInt32() : null;
    }
}
