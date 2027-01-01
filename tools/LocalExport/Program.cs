using Lumina;
using Lumina.Excel;
using Lumina.Data;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

// Read the native EXH column order used by build_data.py, including all subrows.
using var game = new GameData(args[0]);
var japanese = args.Length > 1 && args[1] == "--ja";
var language = japanese ? Language.Japanese : Language.English;
foreach (var name in args.Skip(japanese ? 2 : 1))
{
    var sheet = game.Excel.GetRawSheet(name, language);
    var layout = string.Join(",", sheet.Columns.Select(c => $"{(int)c.Type}:{c.Offset}"));
    var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(layout)));
    Console.WriteLine($"{name} {signature}");
    void Emit(uint id, Func<int, object> read)
    {
        var cells = new string?[sheet.Columns.Count + 1];
        cells[0] = id.ToString();
        for (int i = 0; i < sheet.Columns.Count; i++)
        {
            var value = read(i);
            // ToString drops conditional efficiencies and trait upgrades.
            cells[i + 1] = (name, i) is ("CraftAction", 1) or ("ActionTransient", 0)
                ? ((Lumina.Text.ReadOnly.ReadOnlySeString)value).ToMacroString()
                : value.ToString();
        }
        Console.WriteLine(JsonSerializer.Serialize(cells));
    }

    if (sheet is RawSubrowExcelSheet)
    {
        foreach (var group in game.Excel.GetSubrowSheet<RawSubrow>(language, name))
            foreach (var row in group)
                Emit(row.RowId, row.ReadColumn);
    }
    else
    {
        foreach (var row in game.Excel.GetSheet<RawRow>(language, name))
            Emit(row.RowId, row.ReadColumn);
    }
}
