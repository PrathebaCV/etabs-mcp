using ModelContextProtocol;

namespace EtabsMcp.Tests;

public class TableQueryTests
{
    private static readonly TableData Drifts = new("m.EDB", "Story Drifts",
        ["Story", "Case", "Drift"], ["", "", "rad"],
        [["3", "EX", "0.001"], ["2", "EX", "-0.004"], ["1", "EY", "0.0025"], ["G", "EY", null], ["10", "Dead", "1E-05"]],
        ["EX", "EY", "Dead"], null);

    [Fact]
    public void Pages_cover_every_row_once()
    {
        var seen = new List<string?>();
        int? offset = 0;
        while (offset is { } o)
        {
            var page = TableQuery.Apply(Drifts, offset: o, limit: 2);
            Assert.Equal(5, page.TotalRows);
            seen.AddRange(page.Rows.Select(r => r[0]));
            offset = page.NextOffset;
        }
        Assert.Equal(["3", "2", "1", "G", "10"], seen);
    }

    [Fact]
    public void Offset_past_the_end_is_empty_and_final()
    {
        var page = TableQuery.Apply(Drifts, offset: 99);
        Assert.Empty(page.Rows);
        Assert.Null(page.NextOffset);
    }

    [Fact]
    public void Absolute_sort_finds_the_governing_value() =>
        Assert.Equal("-0.004", TableQuery.Apply(Drifts, sortBy: "drift", descending: true, sortByAbsolute: true, limit: 1).Rows[0][2]);

    [Theory]
    [InlineData(true, new[] { "0.0025", "0.001", "1E-05", "-0.004", null })]
    [InlineData(false, new[] { "-0.004", "1E-05", "0.001", "0.0025", null })]
    public void Sort_is_numeric_with_blanks_last(bool descending, string?[] expected) =>
        Assert.Equal(expected, TableQuery.Apply(Drifts, sortBy: "Drift", descending: descending).Rows.Select(r => r[2]).ToList());

    [Theory]
    [InlineData("Case", "eq", "ex", 2)]
    [InlineData("Case", "ne", "EX", 3)]
    [InlineData("Case", "contains", "e", 5)]
    [InlineData("Drift", "eq", "0.00001", 1)]
    [InlineData("Drift", "gt", "0.001", 1)]
    [InlineData("Drift", "ge", "0.001", 2)]
    [InlineData("Drift", "lt", "0", 1)]
    [InlineData("Drift", "le", "1e-5", 2)]
    public void Filters(string field, string op, string value, int expected) =>
        Assert.Equal(expected, TableQuery.Apply(Drifts, filters: [new(field, op, value)]).MatchingRows);

    [Fact]
    public void Selected_columns_keep_order_and_units()
    {
        var page = TableQuery.Apply(Drifts, fields: ["drift", "Story"], limit: 1);
        Assert.Equal(["Drift", "Story"], page.Columns);
        Assert.Equal(new List<string?> { "0.001", "3" }, page.Rows[0].ToList());
        Assert.Equal("rad", page.Units["Drift"]);
    }

    [Fact]
    public void Bad_requests_are_explained()
    {
        Assert.Contains("Columns: Story", Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, sortBy: "x")).Message);
        Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, filters: [new("Drift", "gt", "big")]));
        Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, filters: [new("Drift", "like", "1")]));
        Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, limit: 0));
        Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, limit: 1001));
        Assert.Throws<McpException>(() => TableQuery.Apply(Drifts, offset: -1));
    }
}

public class GatewayTests
{
    private static EtabsGateway Gateway(double seconds = 10, string? lockName = null) =>
        new(() => null!, TimeSpan.FromSeconds(seconds), lockName ?? Guid.NewGuid().ToString());

    [Fact]
    public async Task Calls_never_overlap_and_use_one_sta_thread()
    {
        using var gateway = Gateway();
        int active = 0, overlaps = 0;
        var threads = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => gateway.RunAsync(_ =>
        {
            if (Interlocked.Increment(ref active) > 1) Interlocked.Increment(ref overlaps);
            Thread.Sleep(5);
            Interlocked.Decrement(ref active);
            return (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState());
        })));
        Assert.Equal(0, overlaps);
        Assert.Equal(ApartmentState.STA, Assert.Single(threads.Distinct()).Item2);
    }

    [Fact]
    public async Task Separate_servers_do_not_overlap()
    {
        var name = Guid.NewGuid().ToString();
        using var first = Gateway(lockName: name);
        using var second = Gateway(lockName: name);
        int active = 0, overlaps = 0;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? first : second).RunAsync(_ =>
        {
            if (Interlocked.Increment(ref active) > 1) Interlocked.Increment(ref overlaps);
            Thread.Sleep(5);
            return Interlocked.Decrement(ref active);
        })));
        Assert.Equal(0, overlaps);
    }

    [Fact]
    public async Task Timeout_is_explained_and_the_next_call_recovers()
    {
        using var gateway = Gateway(0.3);
        using var dialogClosed = new ManualResetEventSlim();
        var error = await Assert.ThrowsAsync<McpException>(() => gateway.RunAsync(_ => { dialogClosed.Wait(); return 1; }));
        Assert.Contains("dialog", error.Message);

        var ran = false;
        await Assert.ThrowsAsync<McpException>(() => gateway.RunAsync(_ => ran = true));
        dialogClosed.Set();
        Assert.Equal(2, await gateway.RunAsync(_ => 2));
        Assert.False(ran, "a call that already timed out must not run later");
    }

    [Fact]
    public async Task Failures_become_mcp_errors_and_do_not_stop_the_thread()
    {
        using var gateway = Gateway();
        var error = await Assert.ThrowsAsync<McpException>(
            () => gateway.RunAsync<int>(_ => throw new InvalidOperationException("server unavailable")));
        Assert.Contains("server unavailable", error.Message);
        Assert.Equal(1, await gateway.RunAsync(_ => 1));
    }
}
