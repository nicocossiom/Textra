using System.Text.Json;
using System.Text.Json.Serialization;

namespace Textra.App;

internal static class BrowserScript
{
    // Only adapters supply function names. All arguments, including document text, are data.
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowOutOfOrderMetadataProperties = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static string Call(string function, params object?[] args) =>
        function + "(" + string.Join(",", args.Select(arg => JsonSerializer.Serialize(arg, Options))) + ")";

    internal static T Read<T>(string message) =>
        JsonSerializer.Deserialize<T>(message, Options) ?? throw new JsonException("Missing browser message.");

    internal static string Decode(string? result) =>
        result is ['"', .., '"'] ? JsonSerializer.Deserialize<string>(result)! : result ?? "";
}
