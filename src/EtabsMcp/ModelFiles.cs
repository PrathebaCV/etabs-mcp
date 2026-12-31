using System.Text.Json;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>File rules, backups and the audit log for tools that run or save. No ETABS dependency.</summary>
public static class ModelFiles
{
    /// <summary>After a save or a text export ETABS reports the name of a text file (.$et or .e2k) instead of the model.</summary>
    public static string Normalise(string? file) =>
        file is null ? "" : Path.GetExtension(file).ToLowerInvariant() is ".$et" or ".e2k" ? Path.ChangeExtension(file, ".EDB") : file;

    /// <summary>Refuses to act unless the caller names the model that is really open.</summary>
    public static void CheckIsOpen(string open, string expected)
    {
        if (string.IsNullOrEmpty(open) || !File.Exists(open))
            throw new McpException("The open model has not been saved to a file yet. Save it in ETABS first.");
        if (!Path.IsPathFullyQualified(expected) || !string.Equals(Path.GetFullPath(open), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
            throw new McpException($"Refused: ETABS has '{open}' open, not '{expected}'. Check with the user which model they mean.");
    }

    /// <summary>The full path to save to. Refuses anything that could overwrite an existing model or its results.</summary>
    public static string CheckNew(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new McpException("Give the full path of the new file, for example D:\\models\\option-2.EDB.");
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".edb", StringComparison.OrdinalIgnoreCase)) throw new McpException("The new file name must end in .EDB.");
        var folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) throw new McpException($"The folder '{folder}' does not exist. Create it first.");
        // ETABS writes many files beside the model with the same name, so any of them counts as taken.
        var name = Path.GetFileNameWithoutExtension(path);
        if (Directory.EnumerateFiles(folder).FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken)
            throw new McpException($"Refused: '{taken}' already exists. Choose a new name. Nothing is ever overwritten.");
        return path;
    }

    public static string BackUp(string model, string dataFolder)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dataFolder, "backups")).FullName;
        var target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(model)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.EDB");
        File.Copy(model, target, overwrite: false);
        return target;
    }

    public static void Audit(string dataFolder, string tool, object arguments, string outcome)
    {
        Directory.CreateDirectory(dataFolder);
        File.AppendAllText(Path.Combine(dataFolder, "audit.log"),
            JsonSerializer.Serialize(new { time = DateTimeOffset.Now, tool, arguments, outcome }) + Environment.NewLine);
    }
}
