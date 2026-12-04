using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaFileOrganizer.Infrastructure;

internal static class TransferJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
