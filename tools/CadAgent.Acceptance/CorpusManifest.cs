using System.Text.Json.Serialization;

namespace CadAgent.Acceptance;

public sealed record CorpusManifest(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string CorpusId,
    [property: JsonRequired] int ExpectedFileCount,
    [property: JsonRequired] IReadOnlyDictionary<string, int> RoleCounts,
    [property: JsonRequired] IReadOnlyList<CorpusManifestFile> Files);

public sealed record CorpusManifestFile(
    [property: JsonRequired] string RelativePath,
    [property: JsonRequired] long Bytes,
    [property: JsonRequired] string Sha256,
    [property: JsonRequired] string Role,
    [property: JsonRequired] bool Required);
