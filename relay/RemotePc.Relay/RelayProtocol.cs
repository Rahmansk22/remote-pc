using System.Text.Json.Serialization;

namespace RemotePc.Relay;

public sealed record RelayEnvelope(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("method")] string? Method = null,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("headers")] Dictionary<string, string>? Headers = null,
    [property: JsonPropertyName("bodyBase64")] string? BodyBase64 = null,
    [property: JsonPropertyName("statusCode")] int? StatusCode = null);
