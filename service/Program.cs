using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using PdfConversion.Container;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<LibreOfficeConverter>();

// Single credential instance so tokens are cached across requests.
// DefaultAzureCredential resolves a managed identity in Azure (and falls back to
// developer credentials such as the Azure CLI when running locally).
builder.Services.AddSingleton<Azure.Core.TokenCredential>(_ =>
    new DefaultAzureCredential(new DefaultAzureCredentialOptions
    {
        ManagedIdentityClientId = builder.Configuration["AzureClientId"]
    }));

var app = builder.Build();

// GET /convert?sourceUrl=<blob url of source doc>&targetUrl=<blob url for pdf>
app.MapGet("/convert", async (
    string sourceUrl,
    string targetUrl,
    LibreOfficeConverter converter,
    Azure.Core.TokenCredential credential,
    ILoggerFactory loggerFactory,
    CancellationToken ct) =>
{
    ILogger log = loggerFactory.CreateLogger("Convert");

    if (string.IsNullOrWhiteSpace(sourceUrl) || string.IsNullOrWhiteSpace(targetUrl))
    {
        return Results.BadRequest("Query parameters 'sourceUrl' and 'targetUrl' are required.");
    }

    if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out Uri? sourceUri) ||
        !Uri.TryCreate(targetUrl, UriKind.Absolute, out Uri? targetUri))
    {
        return Results.BadRequest("'sourceUrl' and 'targetUrl' must be absolute blob URLs.");
    }

    string sourceFileName = Path.GetFileName(sourceUri.LocalPath);
    if (!converter.IsSupported(sourceFileName))
    {
        return Results.BadRequest($"Unsupported document type '{Path.GetExtension(sourceFileName)}'.");
    }

    string workingDir = Path.Combine(Path.GetTempPath(), "convert-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(workingDir);
    string inputPath = Path.Combine(workingDir, sourceFileName);

    try
    {
        // Download the source document from blob storage.
        var sourceBlob = new BlobClient(sourceUri, credential);
        await sourceBlob.DownloadToAsync(inputPath, ct);

        // Convert to PDF/A.
        string outputPath = await converter.ConvertToPdfAAsync(inputPath, workingDir, ct);

        // Upload the produced PDF to the target blob URL.
        var targetBlob = new BlobClient(targetUri, credential);
        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/pdf" }
        };
        await using (FileStream pdf = File.OpenRead(outputPath))
        {
            await targetBlob.UploadAsync(pdf, uploadOptions, ct);
        }

        log.LogInformation("Converted '{Source}' and uploaded PDF/A to '{Target}'.",
            sourceUri.GetLeftPart(UriPartial.Path), targetUri.GetLeftPart(UriPartial.Path));

        return Results.Ok(new { target = targetUri.GetLeftPart(UriPartial.Path) });
    }
    finally
    {
        try { Directory.Delete(workingDir, recursive: true); } catch { /* best effort */ }
    }
});

app.Run();
