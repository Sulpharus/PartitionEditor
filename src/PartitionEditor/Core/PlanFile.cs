using System.Text.Json;
using System.Text.Json.Serialization;

namespace PartitionEditor.Core;

/// <summary>A saved queue: { "version": 1, "operations": [ { "op": "create", "DiskNumber": 2, … }, … ] }.</summary>
public sealed class PlanFile
{
    public int Version { get; set; } = 1;
    public string? Comment { get; set; }
    public List<PendingOperation> Operations { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        // Title/Detail/DestroysData are computed: written for readability, ignored when reading.
        IgnoreReadOnlyProperties = false,
    };

    public static string Serialize(IEnumerable<PendingOperation> ops, string? comment = null) =>
        JsonSerializer.Serialize(new PlanFile { Comment = comment, Operations = ops.ToList() }, Options);

    public static PlanFile Load(string path)
    {
        var plan = JsonSerializer.Deserialize<PlanFile>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("Empty plan file.");
        if (plan.Version != 1) throw new InvalidDataException($"Plan version {plan.Version} is not supported.");
        return plan;
    }
}
