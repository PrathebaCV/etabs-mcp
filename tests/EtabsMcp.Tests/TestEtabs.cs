using System.Text.Json;
using ETABSv1;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.Tests;

/// <summary>Attaches the tests and the server to the same ETABS. Set ETABS_MCP_TEST_PID when several are open.</summary>
internal static class TestEtabs
{
    private static readonly string? Pid = Environment.GetEnvironmentVariable("ETABS_MCP_TEST_PID");

    public static cSapModel Attach()
    {
        const string api = "CSI.ETABS.API.ETABSObject";
        cHelper helper = new Helper();
        return (Pid is null ? helper.GetObject(api) : helper.GetObjectProcess(api, int.Parse(Pid))).SapModel;
    }

    public static Task<McpClient> StartServer(params string[] args) => McpClient.CreateAsync(new StdioClientTransport(new()
    {
        Name = "etabs",
        Command = Path.Combine(AppContext.BaseDirectory, "etabs-mcp.exe"),
        Arguments = Pid is null ? args : [.. args, "--pid", Pid],
    }));

    public static async Task<(bool Failed, string Text)> CallTool(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(tool, args);
        return (result.IsError ?? false, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }
}
