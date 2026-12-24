using System.Text.Json;
using System.Text.Json.Serialization;
using LyraEuropa.Installer.Product;

namespace LyraEuropa.Installer.Tests;

/// <summary>A definition written as the product.json file that <see cref="ProductDefinition.Load"/> and the tool read.</summary>
internal static class DefinitionJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Write(ProductDefinition definition, string path) => File.WriteAllText(path, JsonSerializer.Serialize(definition, Options));
}
