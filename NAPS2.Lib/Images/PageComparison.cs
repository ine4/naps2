using System.Text;
using NAPS2.Scan;

namespace NAPS2.Images;

public sealed record ScanText(string Markdown, string? Error = null);

public readonly record struct ScanBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool Fits(ScanBounds page) => Left >= 0 && Top >= 0 && Left < Right && Top < Bottom &&
                                          Right <= page.Right && Bottom <= page.Bottom;
}

public sealed class PageComparison(ProcessedImage original, ProcessedImage processed, ScanText? text, byte[] alignedPreview,
    byte[] originalFit, byte[] processedFit) : IDisposable
{
    public ProcessedImage Original { get; } = original;
    private ProcessedImage? _cropped;
    private ScanText? _croppedText;
    public ProcessedImage FullProcessed { get; } = processed;
    public ProcessedImage Processed => _cropped ?? FullProcessed;
    public ScanBounds Frame { get; private init; }
    public ScanBounds Detected { get; private init; }
    public ScanBounds? Crop { get; private set; }
    public ScanBounds? LastCrop { get; private set; }
    internal int CropRevision { get; set; }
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

    public ScanText Text => _croppedText ?? _fullText ?? throw new InvalidOperationException("Missing page OCR");
    private ScanText? _fullText = text;
    public bool UseProcessed { get; set; }

    public void Dispose()
    {
        Original.Dispose();
        FullProcessed.Dispose();
        _cropped?.Dispose();
    }

    public static readonly string Root = Path.Combine(AppContext.BaseDirectory, "SmartScan");

    public static void RegisterPhotoDecoders() => PhotoCodec.Register();

    public static bool HasEnglish => File.Exists(Path.Combine(Root, "runtime", "eng.traineddata"));

    private static readonly ScanWorker Geometry = new("geometry");
    private static readonly ScanWorker Ocr = new("ocr");

    public static PageComparison Create(ScanningContext context, ProcessedImage source, bool autoCrop = false)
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
            var corrected = NativeScanPixels.CorrectDocument(image);
            image.Dispose();
            image = corrected;
            var frame = new ScanBounds(0, 0, image.Width, image.Height);
            var detected = NativeScanPixels.Detect(image);
            var text = autoCrop && detected != frame ? null : ReadText(image, useRawTable ? buffers[1] : alignedBytes);
            var originalFit = FitPreview(aligned);
            var processedFit = FitPreview(image);
            var data = source.PostProcessingData;
            var processed = context.CreateProcessedImage(image, lossless: true)
                .WithPostProcessingData(new PostProcessingData
                {
                    PageNumber = data.PageNumber, PageSide = data.PageSide, Barcode = data.Barcode
                }, true);
            var pair = new PageComparison(source.Clone(), processed, text, alignedBytes, originalFit, processedFit)
            {
                Frame = frame, Detected = detected
            };
            try
            {
                if (autoCrop) pair.SetCrop(detected, pair.MakeCrop(context, image, aligned, detected));
                return pair;
            }
            catch
            {
                pair.Dispose();
                throw;
            }
        }
        finally
        {
            image.Dispose();
        }
    }

    internal (ProcessedImage? Image, ScanText? Text) MakeCrop(ScanningContext context, IMemoryImage full,
        IMemoryImage aligned, ScanBounds? bounds)
    {
        if (bounds == null || bounds == Frame)
            return (null, _fullText ?? ReadText(full, AlignedPreview));
        using var cropped = NativeScanPixels.Crop(full, bounds.Value);
        using var reference = NativeScanPixels.Crop(aligned, bounds.Value);
        var recognized = ReadText(cropped, AlignedPng(reference));
        var result = context.CreateProcessedImage(cropped, lossless: true)
            .WithPostProcessingData(FullProcessed.PostProcessingData, true);
        return (result, recognized);
    }

    internal void SetCrop(ScanBounds? bounds, (ProcessedImage? Image, ScanText? Text) result)
    {
        _cropped?.Dispose();
        _cropped = result.Image;
        if (result.Image == null) _fullText = result.Text;
        _croppedText = result.Image == null ? null : result.Text;
        Crop = bounds;
        LastCrop = bounds ?? LastCrop;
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
