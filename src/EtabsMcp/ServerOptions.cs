namespace EtabsMcp;

/// <summary>Startup settings. They come from the command line only, so the AI cannot change them.</summary>
/// <param name="ProcessId">The ETABS process to use. Null means the only one that is open.</param>
public sealed record ServerOptions(bool Operate, int? ProcessId, string DataFolder)
{
    public string Mode => Operate ? "operate" : "read-only";

    public static ServerOptions Parse(string[] args)
    {
        var options = new ServerOptions(false, null, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EtabsMcp"));
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");
            options = args[i] switch
            {
                "--mode" => options with
                {
                    Operate = value switch
                    {
                        "operate" => true,
                        "read-only" => false,
                        _ => throw new ArgumentException($"Unknown mode '{value}'. Use read-only or operate."),
                    },
                },
                "--pid" => options with
                {
                    ProcessId = int.TryParse(value, out var pid) ? pid : throw new ArgumentException("--pid needs a number."),
                },
                "--data" => options with { DataFolder = Path.GetFullPath(value) },
                _ => throw new ArgumentException($"Unknown option '{args[i]}'. Use --mode, --pid or --data."),
            };
        }
        return options;
    }
}
