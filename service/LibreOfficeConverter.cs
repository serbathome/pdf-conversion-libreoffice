using System.Diagnostics;

namespace PdfConversion.Container;

/// <summary>
/// Converts Office documents to PDF/A by invoking a headless LibreOffice
/// (<c>soffice</c>) subprocess.
/// </summary>
public sealed class LibreOfficeConverter
{
    private readonly string _sofficePath;
    private readonly int _pdfAVersion;
    private readonly int _timeoutSeconds;
    private readonly ILogger<LibreOfficeConverter> _logger;

    private static readonly IReadOnlyDictionary<string, string> ExportFilters =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".doc"] = "writer_pdf_Export",
            [".docx"] = "writer_pdf_Export",
            [".rtf"] = "writer_pdf_Export",
            [".odt"] = "writer_pdf_Export",
            [".txt"] = "writer_pdf_Export",
            [".xls"] = "calc_pdf_Export",
            [".xlsx"] = "calc_pdf_Export",
            [".ods"] = "calc_pdf_Export",
            [".csv"] = "calc_pdf_Export",
            [".ppt"] = "impress_pdf_Export",
            [".pptx"] = "impress_pdf_Export",
            [".odp"] = "impress_pdf_Export",
        };

    public LibreOfficeConverter(IConfiguration config, ILogger<LibreOfficeConverter> logger)
    {
        _sofficePath = config["SofficePath"] ?? "/usr/bin/soffice";
        _pdfAVersion = int.TryParse(config["PdfAVersion"], out int v) ? v : 2;
        _timeoutSeconds = int.TryParse(config["ConversionTimeoutSeconds"], out int t) ? t : 120;
        _logger = logger;
    }

    public bool IsSupported(string fileName)
    {
        string extension = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(extension) && ExportFilters.ContainsKey(extension);
    }

    /// <summary>
    /// Converts the document at <paramref name="inputFilePath"/> to PDF/A and returns
    /// the absolute path of the produced PDF file.
    /// </summary>
    public async Task<string> ConvertToPdfAAsync(
        string inputFilePath,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        string extension = Path.GetExtension(inputFilePath);
        if (!ExportFilters.TryGetValue(extension, out string? filter))
        {
            throw new NotSupportedException($"Unsupported document type '{extension}'.");
        }

        // Each invocation gets its own LibreOffice profile to avoid lock contention.
        string profileDirectory = Path.Combine(
            Path.GetTempPath(), "lo-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);

        string convertTo =
            $"pdf:{filter}:{{\"SelectPdfVersion\":{{\"type\":\"long\",\"value\":\"{_pdfAVersion}\"}}}}";

        var startInfo = new ProcessStartInfo
        {
            FileName = _sofficePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--headless");
        startInfo.ArgumentList.Add("--norestore");
        startInfo.ArgumentList.Add("--nolockcheck");
        startInfo.ArgumentList.Add("--nodefault");
        startInfo.ArgumentList.Add($"-env:UserInstallation=file://{profileDirectory}");
        startInfo.ArgumentList.Add("--convert-to");
        startInfo.ArgumentList.Add(convertTo);
        startInfo.ArgumentList.Add("--outdir");
        startInfo.ArgumentList.Add(outputDirectory);
        startInfo.ArgumentList.Add(inputFilePath);

        _logger.LogInformation(
            "Converting '{Input}' to PDF/A-{Version}.",
            Path.GetFileName(inputFilePath), _pdfAVersion);

        try
        {
            using var process = new Process { StartInfo = startInfo };
            var stderr = new List<string>();
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.Add(e.Data); };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
                throw;
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"LibreOffice exited with code {process.ExitCode}. " +
                    $"stderr: {string.Join(Environment.NewLine, stderr)}");
            }
        }
        finally
        {
            try { Directory.Delete(profileDirectory, recursive: true); } catch { /* best effort */ }
        }

        string outputFilePath = Path.Combine(
            outputDirectory,
            Path.GetFileNameWithoutExtension(inputFilePath) + ".pdf");

        if (!File.Exists(outputFilePath))
        {
            throw new InvalidOperationException(
                $"LibreOffice did not produce an output file at '{outputFilePath}'.");
        }

        return outputFilePath;
    }
}
