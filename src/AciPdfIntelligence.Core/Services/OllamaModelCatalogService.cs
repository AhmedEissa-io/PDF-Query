using System.Text.Json;

namespace AciPdfIntelligence.Core.Services;

public sealed class OllamaModelCatalogService
{
    private readonly HttpClient _httpClient;

    public OllamaModelCatalogService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(string baseUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return [];
        }

        var requestUri = BuildTagsEndpoint(baseUrl);
        using var response = await _httpClient.GetAsync(requestUri, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("models", out var modelsElement) || modelsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var models = new List<string>();
        foreach (var modelElement in modelsElement.EnumerateArray())
        {
            if (TryReadModelName(modelElement, out var modelName))
            {
                models.Add(modelName);
            }
        }

        return models
            .Where(model => !string.IsNullOrWhiteSpace(model))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(model => model, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string BuildTagsEndpoint(string baseUrl)
    {
        return $"{baseUrl.TrimEnd('/')}/api/tags";
    }

    private static bool TryReadModelName(JsonElement modelElement, out string modelName)
    {
        if (modelElement.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
        {
            modelName = nameElement.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(modelName);
        }

        if (modelElement.TryGetProperty("model", out var modelNameElement) && modelNameElement.ValueKind == JsonValueKind.String)
        {
            modelName = modelNameElement.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(modelName);
        }

        modelName = string.Empty;
        return false;
    }
}