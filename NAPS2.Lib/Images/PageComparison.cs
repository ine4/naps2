using System.Text;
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

    private static readonly ScanWorker Geometry = new("geometry");
    private static readonly ScanWorker Ocr = new("ocr");

    public static PageComparison Create(ScanningContext context, ProcessedImage source)
    {
        float dpiX, dpiY;
        byte[][] buffers;
        using (var input = source.Render())
        using (var bmp = input.SaveToMemoryStream(ImageFileFormat.Bmp))
        {
            dpiX = input.HorizontalResolution;
            dpiY = input.VerticalResolution;
            buffers = Geometry.Run(bmp.ToArray());
        }
        var image = context.ImageContext.Load(new MemoryStream(buffers[0]));
        try
        {
            image.SetResolution(dpiX, dpiY);
            var skew = SkewAngle(image);
            var deskew = new RotationTransform(-skew);
            image = image.PerformTransform(deskew);
            // Tiny rotations resample fine punctuation. Let header detection and
            // table OCR use the unresampled scan while both previews stay aligned.
            var raw = context.ImageContext.Load(new MemoryStream(buffers[1]));
            bool useRawTable = Math.Abs(skew) < 0.2 && Math.Max(raw.Width, raw.Height) <= 3600;
            using var aligned = raw.PerformTransform(deskew);
            var alignedBytes = AlignedPng(aligned);
            if (NativeScanPixels.TryCorrect(image) is { } corrected)
            {
                image.Dispose();
                image = corrected;
            }
            else image = image.PerformTransform(new CorrectionTransform(CorrectionMode.Document));
            var text = ReadText(image, useRawTable ? buffers[1] : alignedBytes);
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

    public static ScanText ReadOriginal(ProcessedImage source)
    {
        using var image = source.Render();
        return ReadText(image);
    }

    private static ScanText ReadText(IMemoryImage image, byte[]? aligned = null)
    {
        try
        {
            var scale = Math.Min(1, 3600d / Math.Max(image.Width, image.Height));
            using var scaled = scale < 1 ? image.Clone().PerformTransform(new ScaleTransform(scale)) : null;
            using var page = (scaled ?? image).SaveToMemoryStream(ImageFileFormat.Bmp);
            var result = Ocr.Run(page.ToArray(), scale == 1 ? aligned ?? [] : []);
            return new ScanText(Encoding.UTF8.GetString(result[0]).Trim());
        }
        catch (Exception ex)
        {
            return new ScanText("", "OCR unavailable. " + ex.Message);
        }
    }
}
