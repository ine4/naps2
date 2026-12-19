using System.Diagnostics;
using NAPS2.Images.Bitwise;
using NAPS2.Scan;

namespace NAPS2.Images;

public sealed class PageComparison(ProcessedImage original, ProcessedImage processed, string text) : IDisposable
{
    public ProcessedImage Original { get; } = original;
    public ProcessedImage Processed { get; } = processed;
    public string Text { get; } = text;
    public bool UseProcessed { get; set; }

    public void Dispose()
    {
        Original.Dispose();
        Processed.Dispose();
    }

    public static readonly string Root = Path.Combine(AppContext.BaseDirectory, "SmartScan");

    public static bool HasEnglish => File.Exists(Path.Combine(Root, "runtime", "eng.traineddata"));

    public static PageComparison Create(ScanningContext context, ProcessedImage source, IProgress<string> status)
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
            status.Report("Straightening edges and cleaning paper…");
            var image = context.ImageContext.Load(FileInJob("geometry.png"));
            try
            {
                image.SetResolution(dpiX, dpiY);
                image = image.PerformTransform(Deskewer.GetDeskewTransform(image));
                var edges = new EdgeDetectionImageOp();
                edges.Perform(image);
                if (edges.Left + edges.Right + edges.Top + edges.Bottom > 0)
                    image = image.PerformTransform(new CropTransform(edges.Left, edges.Right, edges.Top, edges.Bottom,
                        image.Width, image.Height));
                image = image.PerformTransform(new CorrectionTransform(CorrectionMode.Document));
                var scale = Math.Min(1, 2400d / Math.Max(image.Width, image.Height));
                using (var textImage = image.Clone().PerformTransform(new ScaleTransform(scale)))
                    textImage.Save(FileInJob("clean.png"), ImageFileFormat.Png);
                status.Report("Reading text…");
                string text;
                try
                {
                    Run(Path.Combine(AppContext.BaseDirectory, "_win64", "tesseract.exe"),
                        FileInJob("clean.png"), FileInJob("ocr"), "--tessdata-dir", Path.Combine(Root, "runtime"), "-l", "eng");
                    text = File.ReadAllText(FileInJob("ocr.txt")).Trim();
                }
                catch (Exception ex)
                {
                    text = "OCR unavailable. " + ex.Message;
                }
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
