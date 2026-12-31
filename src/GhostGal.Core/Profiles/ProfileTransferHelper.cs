using System.Text.Json;
using System.Text.Json.Serialization;

namespace GhostGal.Core.Profiles;

/// <summary>
/// Safe keyless JSON import/export envelope for sharing or backing up GameProfiles
/// (Dual-ROI bounds, Glossary, OCR preprocessing, Engine action bindings).
/// Never includes DPAPI secrets.bin or API keys.
/// </summary>
public static class ProfileTransferHelper
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record ProfileTransferEnvelope(
        int SchemaVersion,
        DateTimeOffset ExportedAtUtc,
        List<GameProfile> Profiles);

    public static string ExportProfiles(IReadOnlyList<GameProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var normalized = new List<GameProfile>(profiles.Count);
        foreach (var p in profiles)
        {
            if (p is not null)
            {
                normalized.Add(p.Normalize());
            }
        }

        var envelope = new ProfileTransferEnvelope(
            SchemaVersion: CurrentSchemaVersion,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            Profiles: normalized);
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    public static IReadOnlyList<GameProfile> ImportProfiles(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("导入的配置档 JSON 内容为空。");
        }

        var envelope = JsonSerializer.Deserialize<ProfileTransferEnvelope>(json, JsonOptions);
        if (envelope is null || envelope.SchemaVersion <= 0 || envelope.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException($"不支持的配置档导出格式版本 (schema={envelope?.SchemaVersion})。");
        }

        if (envelope.Profiles is null)
        {
            throw new InvalidDataException("导入文件中缺少 Profiles 列表。");
        }
        if (envelope.Profiles.Count > 500)
        {
            throw new InvalidDataException($"单次最多导入 500 个配置档（当前 {envelope.Profiles.Count}）。");
        }

        var result = new List<GameProfile>(envelope.Profiles.Count);
        foreach (var item in envelope.Profiles)
        {
            if (item is not null)
            {
                result.Add(item.Normalize());
            }
        }
        return result;
    }
}
