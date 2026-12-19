using System.Diagnostics;
using NAPS2.Scan;

namespace NAPS2.Images;

public sealed record ScanText(string Plain, string Markdown);

public sealed class PageComparison(ProcessedImage original, ProcessedImage processed, ScanText text) : IDisposable
{
    public ProcessedImage Original { get; } = original;
    public ProcessedImage Processed { get; } = processed;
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
                image = image.PerformTransform(Deskewer.GetDeskewTransform(image));
                image = image.PerformTransform(new CorrectionTransform(CorrectionMode.Document));
                var text = ReadText(image);
                var data = source.PostProcessingData;
                var processed = context.CreateProcessedImage(image, lossless: true)
                    .WithPostProcessingData(new PostProcessingData
                    {
                        PageNumber = data.PageNumber, PageSide = data.PageSide, Barcode = data.Barcode
                    }, true);
                return new PageComparison(source.Clone(), processed, text);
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

    private static ScanText ReadText(IMemoryImage image)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Paths.Temp, Path.GetRandomFileName()));
        string FileInJob(string name) => Path.Combine(folder.FullName, name);
        try
        {
            var scale = Math.Min(1, 3600d / Math.Max(image.Width, image.Height));
            using (var textImage = image.Clone().PerformTransform(new ScaleTransform(scale)))
                textImage.Save(FileInJob("page.png"), ImageFileFormat.Png);
            var exe = Path.Combine(AppContext.BaseDirectory, "_win64", "tesseract.exe");
            try
            {
                Run(Path.Combine(Root, "runtime", "python.exe"), Path.Combine(Root, "markdown_ocr.py"),
                    folder.FullName, exe);
                var plain = File.ReadAllText(FileInJob("ocr.txt")).Trim();
                var markdown = File.ReadAllText(FileInJob("ocr.md")).Trim();
                return new ScanText(plain, markdown.Length == 0 ? plain : markdown);
            }
            catch (Exception)
            {
                // Keep plain OCR usable if layout analysis is unavailable.
                Run(exe, FileInJob("page.png"), FileInJob("ocr"), "--tessdata-dir",
                    Path.Combine(Root, "runtime"), "-l", "eng");
                return new ScanText(File.ReadAllText(FileInJob("ocr.txt")).Trim(), "");
            }
        }
        catch (Exception ex)
        {
            return new ScanText("OCR unavailable. " + ex.Message, "");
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
