using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;

namespace EtabsMcp;

public record RowFilter(
    [property: Description("Column name")] string Field,
    [property: Description("One of: eq, ne, contains, gt, ge, lt, le, in")] string Op,
    [property: Description("Value to compare with. Numbers use '.' as the decimal point. Not used by in")] string? Value = null,
    [property: Description("Only for in: a row matches when the cell equals any of these")] string[]? Values = null);

/// <param name="CasesUsed">Cases and combinations the rows are for. Empty for tables that do not depend on them.</param>
public record TablePage(
    string ModelFile, string Table, IReadOnlyList<string> CasesUsed,
    IReadOnlyList<string> Columns, IReadOnlyDictionary<string, string> Units,
    int TotalRows, int MatchingRows, int Offset, int? NextOffset,
    IReadOnlyList<string?[]> Rows, string? Warning);

/// <summary>Filters, groups, sorts, selects columns and pages. No ETABS dependency.</summary>
public static class TableQuery
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 1000;

    public static TablePage Apply(
        TableData data, IReadOnlyList<string>? fields = null, IReadOnlyList<RowFilter>? filters = null,
        string? sortBy = null, bool descending = false, bool sortByAbsolute = false,
        int offset = 0, int limit = DefaultLimit,
        IReadOnlyList<string>? groupBy = null, IReadOnlyList<string>? summarize = null)
    {
        CheckPaging(offset, limit);
        var grouped = groupBy is { Count: > 0 };
        if (grouped && fields is { Count: > 0 }) throw new McpException("Use fields or groupBy, not both.");
        if (!grouped && summarize is { Count: > 0 }) throw new McpException("summarize needs groupBy.");
        var totalRows = data.Rows.Count;

        IEnumerable<string?[]> rows = data.Rows;
        foreach (var filter in filters ?? [])
        {
            var column = Column(filter.Field);
            var matches = Matcher(filter);
            rows = rows.Where(r => matches(r[column]));
        }

        if (grouped)
        {
            data = Group(data, rows.ToList(), groupBy!.Select(Column).Distinct().ToArray(),
                (summarize ?? []).Select(Column).Distinct().ToArray());
            rows = data.Rows;
        }

        if (!string.IsNullOrEmpty(sortBy))
        {
            var column = Column(sortBy);
            // Blank and non-numeric cells always go last. Text order only decides between them.
            var keyed = rows.Select(r => (Row: r, Number: Number(r[column]))).ToList();
            double Key(double? n) => sortByAbsolute ? Math.Abs(n ?? 0) : n ?? 0;
            var ordered = keyed.OrderBy(k => k.Number is null);
            ordered = descending
                ? ordered.ThenByDescending(k => Key(k.Number)).ThenByDescending(k => k.Row[column], StringComparer.OrdinalIgnoreCase)
                : ordered.ThenBy(k => Key(k.Number)).ThenBy(k => k.Row[column], StringComparer.OrdinalIgnoreCase);
            rows = ordered.Select(k => k.Row);
        }

        var matching = rows.ToList();
        var selected = fields is { Count: > 0 }
            ? fields.Select(Column).ToArray()
            : Enumerable.Range(0, data.Columns.Count).ToArray();
        var page = matching.Skip(offset).Take(limit).Select(r => selected.Select(c => r[c]).ToArray()).ToList();

        return new TablePage(
            data.ModelFile, data.Table, data.Cases,
            selected.Select(c => data.Columns[c]).ToList(),
            selected.Distinct().Where(c => data.Units[c] != "").ToDictionary(c => data.Columns[c], c => data.Units[c]),
            totalRows, matching.Count, offset, Next(offset, page.Count, matching.Count), page, data.Warning);

        int Column(string name)
        {
            for (var i = 0; i < data.Columns.Count; i++)
                if (data.Columns[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
            throw new McpException($"'{data.Table}' has no column '{name}'. Columns: {string.Join(", ", data.Columns)}.");
        }
    }

    /// <summary>
    /// Columns a query touches, so that ETABS need not send the rest. Null means all of them. The Count, Min
    /// and Max columns that groupBy adds are not ETABS columns, so sortBy is left out of grouped queries.
    /// </summary>
    public static IReadOnlyList<string>? ColumnsNeeded(
        IReadOnlyList<string>? fields, IReadOnlyList<RowFilter>? filters, string? sortBy,
        IReadOnlyList<string>? groupBy, IReadOnlyList<string>? summarize)
    {
        var grouped = groupBy is { Count: > 0 };
        if (!grouped && fields is not { Count: > 0 }) return null;
        IEnumerable<string> needed =
            [.. fields ?? [], .. groupBy ?? [], .. summarize ?? [], .. (filters ?? []).Select(f => f.Field)];
        if (!grouped && !string.IsNullOrEmpty(sortBy)) needed = needed.Append(sortBy);
        return needed.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Shows forces in kN, moments in kN-m and line loads in kN/m. Lengths, areas and stresses stay as ETABS
    /// gives them. Applied before filtering, so filter values are in the new units too.
    /// </summary>
    public static TableData InKilonewtons(TableData data)
    {
        var changes = data.Units.Select(Kilonewtons).ToArray();
        if (changes.All(c => c is null)) return data;
        return data with
        {
            Units = data.Units.Select((u, i) => changes[i]?.Units ?? u).ToList(),
            Rows = data.Rows.Select(r => r.Select((cell, i) => changes[i] is { } c && Number(cell) is { } n
                ? (n * c.Factor).ToString("G10", CultureInfo.InvariantCulture)
                : cell).ToArray()).ToList(),
        };
    }

    /// <summary>The kN based unit and factor for a metric force, moment or line load. Null when it should not change.</summary>
    public static (string Units, double Factor)? Kilonewtons(string units)
    {
        var parts = units.Split('-', '/');
        if (parts.Length > 2 || Force(parts[0]) is not { } force) return null;
        if (parts.Length == 1) return ("kN", force);
        if (Metres(parts[1]) is not { } length) return null;
        return units.Contains('/') ? ("kN/m", force / length) : ("kN-m", force * length);

        static double? Force(string u) => u.Trim() switch { "N" => 0.001, "kN" => 1, _ => null };
        static double? Metres(string u) => u.Trim() switch { "mm" => 0.001, "cm" => 0.01, "m" => 1, _ => null };
    }

    public static void CheckPaging(int offset, int limit)
    {
        if (offset < 0) throw new McpException("offset must be 0 or more.");
        if (limit is < 1 or > MaxLimit) throw new McpException($"limit must be between 1 and {MaxLimit}.");
    }

    public static int? Next(int offset, int returned, int total) =>
        returned > 0 && offset + returned < total ? offset + returned : null;

    private static TableData Group(TableData data, IReadOnlyList<string?[]> rows, int[] keys, int[] values)
    {
        var groups = rows.GroupBy(r => string.Join('\u001f', keys.Select(k => r[k]?.ToUpperInvariant()))).Select(g =>
        {
            var first = g.First();
            List<string?> row = [.. keys.Select(k => first[k]), g.Count().ToString(CultureInfo.InvariantCulture)];
            foreach (var v in values)
            {
                // Keeps ETABS's own text, so grouping never changes how a number is written.
                var cells = g.Where(r => Number(r[v]) is not null).Select(r => r[v]).ToList();
                row.Add(cells.MinBy(Number));
                row.Add(cells.MaxBy(Number));
            }
            return row.ToArray();
        }).ToList();
        return data with
        {
            Columns = [.. keys.Select(k => data.Columns[k]), "Count",
                .. values.SelectMany(v => new[] { "Min " + data.Columns[v], "Max " + data.Columns[v] })],
            Units = [.. keys.Select(k => data.Units[k]), "", .. values.SelectMany(v => new[] { data.Units[v], data.Units[v] })],
            Rows = groups,
        };
    }

    private static Func<string?, bool> Matcher(RowFilter filter)
    {
        if (filter.Op.Equals("in", StringComparison.OrdinalIgnoreCase))
        {
            if (filter.Values is not { Length: > 0 }) throw new McpException($"Filter '{filter.Field} in' needs values.");
            var options = filter.Values.Select(v => Matcher(new RowFilter(filter.Field, "eq", v))).ToList();
            return cell => options.Any(matches => matches(cell));
        }

        var text = filter.Value ?? throw new McpException($"Filter '{filter.Field} {filter.Op}' needs a value.");
        var number = Number(text);
        switch (filter.Op.ToLowerInvariant())
        {
            case "eq": return Same;
            case "ne": return cell => !Same(cell);
            case "contains": return cell => (cell ?? "").Contains(text, StringComparison.OrdinalIgnoreCase);
            case "gt": return Compare((a, b) => a > b);
            case "ge": return Compare((a, b) => a >= b);
            case "lt": return Compare((a, b) => a < b);
            case "le": return Compare((a, b) => a <= b);
            default:
                throw new McpException($"Unknown filter op '{filter.Op}'. Use eq, ne, contains, gt, ge, lt, le or in.");
        }

        bool Same(string? cell) =>
            string.Equals(cell ?? "", text, StringComparison.OrdinalIgnoreCase)
            || (number is { } n && Number(cell) == n);

        Func<string?, bool> Compare(Func<double, double, bool> test)
        {
            if (number is not { } limit)
                throw new McpException($"Filter '{filter.Field} {filter.Op}' needs a number, not '{text}'.");
            return cell => Number(cell) is { } value && test(value, limit);
        }
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;
}
