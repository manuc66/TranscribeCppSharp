namespace TranscribeCppSharp.Server;

using System.Text.Json.Serialization;

/// <summary>
/// Source-generated JSON metadata for the server's wire records. NativeAOT has
/// no runtime reflection-based serializer, so every response type is named here
/// and serialized through its <c>JsonTypeInfo</c>.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ModelList))]
[JsonSerializable(typeof(TextResponse))]
[JsonSerializable(typeof(VerboseResponse))]
[JsonSerializable(typeof(ErrorEnvelope))]
internal partial class ServerJsonContext : JsonSerializerContext
{
}
