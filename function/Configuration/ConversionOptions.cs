namespace PdfConversion.Function.Configuration;

/// <summary>
/// Configuration for delegating conversion to the Container App service.
/// </summary>
public sealed class ConversionOptions
{
    /// <summary>Blob service endpoint, e.g. https://pdfconvsa.blob.core.windows.net.</summary>
    public string BlobServiceUri { get; set; } = string.Empty;

    /// <summary>Container that the blob trigger watches for incoming documents.</summary>
    public string InputContainer { get; set; } = "input";

    /// <summary>Container where the converted PDF/A files are written.</summary>
    public string OutputContainer { get; set; } = "output";

    /// <summary>Absolute URL of the converter service endpoint, e.g. https://pdfconv.../convert.</summary>
    public string ConverterUrl { get; set; } = string.Empty;
}
