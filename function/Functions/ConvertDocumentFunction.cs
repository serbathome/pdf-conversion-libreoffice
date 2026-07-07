using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PdfConversion.Function.Configuration;

namespace PdfConversion.Function.Functions;

/// <summary>
/// Queue-triggered function fed by an Event Grid subscription on the input
/// container. For each blob-created event it calls the Container App converter
/// service with the source blob URL and the target PDF URL in the output
/// container. (Event Grid -> Storage Queue is used instead of a webhook because
/// webhook validation is unreliable on the Flex Consumption plan.)
/// </summary>
public sealed class ConvertDocumentFunction
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ConversionOptions _options;
    private readonly ILogger<ConvertDocumentFunction> _logger;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".rtf", ".odt", ".txt",
        ".xls", ".xlsx", ".ods", ".csv",
        ".ppt", ".pptx", ".odp",
    };

    public ConvertDocumentFunction(
        IHttpClientFactory httpClientFactory,
        IOptions<ConversionOptions> options,
        ILogger<ConvertDocumentFunction> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    [Function(nameof(ConvertDocumentFunction))]
    public async Task RunAsync(
        [QueueTrigger("%EventsQueue%", Connection = "StorageConnection")]
        string message,
        FunctionContext context)
    {
        CancellationToken cancellationToken = context.CancellationToken;

        if (!TryParseBlobCreated(message, out string? sourceUrl) || sourceUrl is null)
        {
            _logger.LogWarning("Ignoring non-BlobCreated or unparseable message.");
            return;
        }

        var sourceUri = new Uri(sourceUrl);
        string name = Path.GetFileName(sourceUri.LocalPath);

        string extension = Path.GetExtension(name);
        if (!SupportedExtensions.Contains(extension))
        {
            _logger.LogWarning("Skipping unsupported file '{Name}'.", name);
            return;
        }

        string baseUri = _options.BlobServiceUri.TrimEnd('/');
        string targetName = Path.GetFileNameWithoutExtension(name) + ".pdf";
        string targetUrl = $"{baseUri}/{_options.OutputContainer}/{targetName}";

        string requestUri =
            $"{_options.ConverterUrl}?sourceUrl={Uri.EscapeDataString(sourceUrl)}" +
            $"&targetUrl={Uri.EscapeDataString(targetUrl)}";

        _logger.LogInformation(
            "Requesting conversion of '{Source}' to '{Target}'.", sourceUrl, targetUrl);

        HttpClient client = _httpClientFactory.CreateClient("converter");
        using HttpResponseMessage response = await client.GetAsync(requestUri, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError(
                "Converter service returned {Status} for '{Source}': {Body}",
                (int)response.StatusCode, sourceUrl, body);
            // Throw so the runtime retries / routes the message to the poison queue.
            response.EnsureSuccessStatusCode();
        }

        _logger.LogInformation("Converted '{Source}' to '{Target}'.", sourceUrl, targetUrl);
    }

    /// <summary>
    /// Parses an Event Grid message (EventGridEvent schema) delivered to the
    /// queue and extracts the blob URL for a Microsoft.Storage.BlobCreated event.
    /// </summary>
    private static bool TryParseBlobCreated(string message, out string? blobUrl)
    {
        blobUrl = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(message);
            JsonElement root = doc.RootElement;

            // Event Grid may deliver a single event or an array of events.
            JsonElement evt = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().FirstOrDefault()
                : root;

            if (evt.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (evt.TryGetProperty("eventType", out JsonElement eventType) &&
                !string.Equals(eventType.GetString(), "Microsoft.Storage.BlobCreated",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (evt.TryGetProperty("data", out JsonElement data) &&
                data.TryGetProperty("url", out JsonElement url))
            {
                blobUrl = url.GetString();
            }

            return blobUrl is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
