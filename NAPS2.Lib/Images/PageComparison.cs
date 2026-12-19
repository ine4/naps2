using System.Diagnostics;
using NAPS2.Scan;

namespace NAPS2.Images;

public sealed record ScanText(string Markdown, string? Error = null);

public sealed class PageComparison(ProcessedImage original, ProcessedImage processed, ScanText text, byte[] alignedPreview,
    byte[] originalFit, byte[] processedFit) : IDisposable
{
    public ProcessedImage Original { get; } = original;
    public ProcessedImage Processed { get; } = processed;
    public byte[] AlignedPreview { get; } = alignedPreview;
    public byte[] OriginalFit { get; } = originalFit;
    public byte[] ProcessedFit { get; } = processedFit;

    // Cache both fit views while the scans are already decoded. Keep page-list memory bounded
    // by storing compressed previews instead of two full-resolution bitmaps per page.
    private static byte[] FitPreview(IMemoryImage source)
    {
        var scale = Math.Min(1, 1440d / Math.Max(source.Width, source.Height));
        if (NativeScanPixels.TryPng(source, scale) is { } native) return native;
        using var fit = source.Clone().PerformTransform(new ScaleTransform(scale));
        using var bytes = fit.SaveToMemoryStream(ImageFileFormat.Png);
        return bytes.ToArray();
    }

    private static double SkewAngle(IMemoryImage image) =>
        Deskewer.GetSkewAngle(image, NativeScanPixels.TryScore);

    private static byte[] AlignedPng(IMemoryImage image)
    {
        if (NativeScanPixels.TryPng(image, 1) is { } native) return native;
        using var png = image.SaveToMemoryStream(ImageFileFormat.Png);
        return png.ToArray();
    }

    public ScanText Text { get; } = text;
    public bool UseProcessed { get; set; }

    public void Dispose()
    {
        Original.Dispose();
        Processed.Dispose();
    }

    public static readonly string Root = Path.Combine(AppContext.BaseDirectory, "SmartScan");

    public static bool HasEnglish => File.Exists(Path.Combine(Root, "runtime", "eng.traineddata"));

    public static PageComparison Create(ScanningContext context, ProcessedImage source)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Paths.Temp, Path.GetRandomFileName()));
        string FileInJob(string name) => Path.Combine(folder.FullName, name);
        try
        {
            float dpiX, dpiY;
            using (var input = source.Render())
            {
                dpiX = input.HorizontalResolution;
                dpiY = input.VerticalResolution;
                input.Save(FileInJob("input.bmp"), ImageFileFormat.Bmp);
            }
            Run(Path.Combine(Root, "runtime", "python.exe"), Path.Combine(Root, "process.py"), folder.FullName);
            var image = context.ImageContext.Load(FileInJob("geometry.png"));
            try
            {
                image.SetResolution(dpiX, dpiY);
                var deskew = new RotationTransform(-SkewAngle(image));
                image = image.PerformTransform(deskew);
                using var aligned = context.ImageContext.Load(FileInJob("aligned.png")).PerformTransform(deskew);
                var alignedBytes = AlignedPng(aligned);
                image = image.PerformTransform(new CorrectionTransform(CorrectionMode.Document));
                var text = ReadText(image, alignedBytes);
                var originalFit = FitPreview(aligned);
                var processedFit = FitPreview(image);
                var data = source.PostProcessingData;
                var processed = context.CreateProcessedImage(image, lossless: true)
                    .WithPostProcessingData(new PostProcessingData
                    {
                        PageNumber = data.PageNumber, PageSide = data.PageSide, Barcode = data.Barcode
                    }, true);
                return new PageComparison(source.Clone(), processed, text, alignedBytes, originalFit, processedFit);
            }
            finally
            {
                image.Dispose();
            }
        }
        finally
        {
            try { folder.Delete(true); }
            catch (IOException) { /* NAPS2 also clears the session temp folder at exit. */ }
        }
    }

    public static ScanText ReadOriginal(ProcessedImage source)
    {
        using var image = source.Render();
        return ReadText(image);
    }

    private static ScanText ReadText(IMemoryImage image, byte[]? aligned = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Paths.Temp, Path.GetRandomFileName()));
        string FileInJob(string name) => Path.Combine(folder.FullName, name);
        try
        {
            var scale = Math.Min(1, 3600d / Math.Max(image.Width, image.Height));
            using (var textImage = image.Clone().PerformTransform(new ScaleTransform(scale)))
                textImage.Save(FileInJob("page.png"), ImageFileFormat.Png);
            if (aligned != null && scale == 1)
                File.WriteAllBytes(FileInJob("aligned.png"), aligned);
            var exe = Path.Combine(AppContext.BaseDirectory, "_win64", "tesseract.exe");
            Run(Path.Combine(Root, "runtime", "python.exe"), Path.Combine(Root, "markdown_ocr.py"),
                folder.FullName, exe);
            return new ScanText(File.ReadAllText(FileInJob("ocr.md")).Trim());
        }
        catch (Exception ex)
        {
            return new ScanText("", "OCR unavailable. " + ex.Message);
        }
        finally
        {
            try { folder.Delete(true); }
            catch (IOException) { }
        }
    }

    private static void Run(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000))
        {
            process.Kill(true);
            throw new TimeoutException(Path.GetFileName(exe) + " timed out.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException(errors.GetAwaiter().GetResult().Trim());
    }
}
