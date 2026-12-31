using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;

namespace EtabsMcp;

public record RowFilter(
    [property: Description("Column name")] string Field,
    [property: Description("One of: eq, ne, contains, gt, ge, lt, le")] string Op,
    [property: Description("Value to compare with. Numbers use '.' as the decimal point")] string Value);

public record TablePage(
    string ModelFile, string Table, IReadOnlyList<string> CasesRequested,
    IReadOnlyList<string> Columns, IReadOnlyDictionary<string, string> Units,
    int TotalRows, int MatchingRows, int Offset, int? NextOffset,
    IReadOnlyList<string?[]> Rows, string? Warning);

/// <summary>Filters, sorts, selects columns and pages. No ETABS dependency.</summary>
public static class TableQuery
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 1000;

    public static TablePage Apply(
        TableData data, IReadOnlyList<string>? fields = null, IReadOnlyList<RowFilter>? filters = null,
        string? sortBy = null, bool descending = false, bool sortByAbsolute = false,
        int offset = 0, int limit = DefaultLimit)
    {
        CheckPaging(offset, limit);

        IEnumerable<string?[]> rows = data.Rows;
        foreach (var filter in filters ?? [])
        {
            var column = Column(filter.Field);
            var matches = Matcher(filter);
            rows = rows.Where(r => matches(r[column]));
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
            data.Rows.Count, matching.Count, offset, Next(offset, page.Count, matching.Count), page, data.Warning);

        int Column(string name)
        {
            for (var i = 0; i < data.Columns.Count; i++)
                if (data.Columns[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
            throw new McpException($"'{data.Table}' has no column '{name}'. Columns: {string.Join(", ", data.Columns)}.");
        }
    }

    public static void CheckPaging(int offset, int limit)
    {
        if (offset < 0) throw new McpException("offset must be 0 or more.");
        if (limit is < 1 or > MaxLimit) throw new McpException($"limit must be between 1 and {MaxLimit}.");
    }

    public static int? Next(int offset, int returned, int total) =>
        returned > 0 && offset + returned < total ? offset + returned : null;

    private static Func<string?, bool> Matcher(RowFilter filter)
    {
        var text = filter.Value;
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
                throw new McpException($"Unknown filter op '{filter.Op}'. Use eq, ne, contains, gt, ge, lt or le.");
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
