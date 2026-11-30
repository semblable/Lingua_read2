using System.Text.Json;
using System.Text.Json.Serialization;

namespace LinguaReadApi.Models;

[JsonConverter(typeof(SrsExampleSentenceDisplayConverter))]
public enum SrsExampleSentenceDisplay
{
    Front = 0,
    Answer = 1,
    Hidden = 2
}

internal sealed class SrsExampleSentenceDisplayConverter()
    : JsonStringEnumConverter<SrsExampleSentenceDisplay>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);
