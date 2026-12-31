using EtabsMcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

ServerOptions options;
try { options = ServerOptions.Parse(args); }
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

// The empty builder does not read settings files from whatever folder the client starts us in.
var builder = Host.CreateEmptyApplicationBuilder(null);

// stdout carries the MCP protocol, so logs must go to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(_ => new EtabsGateway(() => EtabsSession.Connect(options), TimeSpan.FromSeconds(60)));
builder.Services.AddSingleton(options);
var mcp = builder.Services
    .AddMcpServer(o => o.ServerInstructions =
        "Reads the model open in ETABS on this PC. " +
        options.Level switch
        {
            ServerLevel.Operate => "It can also try changes on separate copies, run the analysis and save to a new file. Do these only when the user asks. It cannot edit the user's model. ",
            ServerLevel.Study => "It can also try changes on separate copies with study_options. Do this only when the user asks. It cannot edit, analyse or save the user's own model. ",
            _ => "Read-only: it cannot edit, analyse or save. ",
        } +
        "Call etabs_status first. Always quote units, load case or combination, and source table with results. " +
        "For a design or earthquake review start with design_summary and seismic_check. For twisting or slow modal mass, use torsion_diagnosis. Before explaining a failing member, " +
        "look at it with get_member_info. " +
        "To find an extreme value, sort on the server (sortBy, sortByAbsolute), and use groupBy to count similar rows, " +
        "instead of paging through rows.")
    .WithStdioServerTransport()
    .WithTools<EtabsTools>();
if (options.Level >= ServerLevel.Study) mcp.WithTools<StudyTools>();
if (options.Level >= ServerLevel.Operate) mcp.WithTools<OperateTools>();

await builder.Build().RunAsync();
return 0;
