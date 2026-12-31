using EtabsMcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// The empty builder does not read settings files from whatever folder the client starts us in.
var builder = Host.CreateEmptyApplicationBuilder(null);

// stdout carries the MCP protocol, so logs must go to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(_ => new EtabsGateway(EtabsSession.Connect, TimeSpan.FromSeconds(60)));
builder.Services
    .AddMcpServer(o => o.ServerInstructions =
        "Reads the model open in ETABS on this PC. Read-only: it cannot edit, analyse or save. " +
        "Call etabs_status first. Always quote units, load case or combination, and source table with results. " +
        "For a design or earthquake review start with design_summary and seismic_check. Before explaining a failing member, " +
        "look at it with get_member_info. " +
        "To find an extreme value, sort on the server (sortBy, sortByAbsolute), and use groupBy to count similar rows, " +
        "instead of paging through rows.")
    .WithStdioServerTransport()
    .WithTools<EtabsTools>();

await builder.Build().RunAsync();
