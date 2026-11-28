using System.Text;

namespace StudySender.Core;

public sealed record CsvError(int Line, string Message);

public sealed record CsvParseResult(IReadOnlyList<ParticipantInput> Items, IReadOnlyList<CsvError> Errors, int Duplicates);

/// <summary>
/// CSV import/export účastníkov. Predvolený formát: AE;Názov;Mesto;Host;Port;Aktívny;Poznámka.
/// Ak má súbor hlavičku (napr. mDEX štýl "Názov;AE;IP"), stĺpce sa priradia podľa názvov.
/// Oddeľovač: bodkočiarka, čiarka alebo tabulátor (zistí sa z prvého riadku).
/// </summary>
public static class ParticipantCsv
{
    public const string Header = "AE;Názov;Mesto;Host;Port;Aktívny;Poznámka";

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["ae"] = "ae", ["aet"] = "ae", ["aetitle"] = "ae", ["ae title"] = "ae", ["called ae"] = "ae",
        ["nazov"] = "name", ["nazov ucastnika"] = "name", ["name"] = "name", ["ucastnik"] = "name",
        ["mesto"] = "city", ["city"] = "city",
        ["host"] = "host", ["ip"] = "host", ["ip adresa"] = "host", ["adresa"] = "host", ["address"] = "host",
        ["port"] = "port",
        ["aktivny"] = "active", ["active"] = "active",
        ["poznamka"] = "note", ["note"] = "note",
    };

    private static readonly string[] Positional = ["ae", "name", "city", "host", "port", "active", "note"];

    public static CsvParseResult Parse(string text)
    {
        var errors = new List<CsvError>();
        var items = new List<ParticipantInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int duplicates = 0;

        text = text.TrimStart('﻿');
        var rows = ReadRows(text);
        if (rows.Count == 0) return new CsvParseResult(items, errors, 0);

        var map = DetectHeader(rows[0].Cells, out var hasHeader);
        int start = hasHeader ? 1 : 0;
        if (!hasHeader) map = Positional.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);

        if (!map.ContainsKey("ae"))
        {
            errors.Add(new CsvError(rows[0].Line, "V hlavičke chýba stĺpec AE."));
            return new CsvParseResult(items, errors, 0);
        }

        for (int r = start; r < rows.Count; r++)
        {
            var (line, cells) = rows[r];
            string Cell(string key) => map.TryGetValue(key, out var i) && i < cells.Count ? cells[i].Trim() : "";

            var ae = Cell("ae");
            if (!AeRules.IsValid(ae)) { errors.Add(new CsvError(line, $"Riadok {line}: neplatný AE Title „{ae}“ (1–16 znakov ASCII, bez \\).")); continue; }

            int? port = null;
            var portText = Cell("port");
            if (portText.Length > 0)
            {
                if (!int.TryParse(portText, out var p) || !AeRules.IsValidPort(p))
                { errors.Add(new CsvError(line, $"Riadok {line}: neplatný port „{portText}“ (1–65535).")); continue; }
                port = p;
            }

            if (!seen.Add(ae)) { duplicates++; continue; }

            var host = Cell("host");
            var name = Cell("name");
            items.Add(new ParticipantInput(ae, name.Length > 0 ? name : ae, Cell("city"), host.Length > 0 ? host : null, port, ParseActive(Cell("active")), Cell("note")));
        }

        return new CsvParseResult(items, errors, duplicates);
    }

    public static string Export(IEnumerable<Participant> participants)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append("\r\n");
        foreach (var p in participants)
        {
            sb.Append(Esc(p.Ae)).Append(';').Append(Esc(p.Name)).Append(';').Append(Esc(p.City)).Append(';')
              .Append(Esc(p.Host ?? "")).Append(';').Append(p.Port?.ToString() ?? "").Append(';')
              .Append(p.Active ? "1" : "0").Append(';').Append(Esc(p.Note)).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Esc(string s) =>
        s.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static bool ParseActive(string v) => Text.Normalize(v) switch
    {
        "0" or "nie" or "no" or "false" or "n" or "neaktivny" => false,
        _ => true,
    };

    private static Dictionary<string, int> DetectHeader(List<string> cells, out bool hasHeader)
    {
        var map = new Dictionary<string, int>();
        for (int i = 0; i < cells.Count; i++)
            if (Aliases.TryGetValue(Text.Normalize(cells[i]).Trim(), out var key) && !map.ContainsKey(key))
                map[key] = i;
        hasHeader = map.ContainsKey("ae") || map.Count >= 2;
        return map;
    }

    private sealed record Row(int Line, List<string> Cells)
    {
        public void Deconstruct(out int line, out List<string> cells) { line = Line; cells = Cells; }
    }

    private static List<Row> ReadRows(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        char delim = firstLine.Contains(';') ? ';' : firstLine.Contains('\t') ? '\t' : firstLine.Contains(',') ? ',' : ';';

        var rows = new List<Row>();
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false, any = false;
        int line = 1, rowLine = 1;

        void EndCell() { cells.Add(sb.ToString()); sb.Clear(); }
        void EndRow()
        {
            EndCell();
            if (any && cells.Any(c => c.Trim().Length > 0)) rows.Add(new Row(rowLine, cells));
            cells = [];
            any = false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else { if (c == '\n') line++; sb.Append(c); }
                continue;
            }
            if (c == '"') { inQuotes = true; any = true; }
            else if (c == delim) { EndCell(); any = true; }
            else if (c == '\r') { }
            else if (c == '\n') { EndRow(); line++; rowLine = line; }
            else { sb.Append(c); any = true; }
        }
        if (any || sb.Length > 0) EndRow();
        return rows;
    }
}
