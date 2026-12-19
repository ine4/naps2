#nullable enable
using System.Diagnostics;
using System.Reflection;
using NAPS2.Images;
using NAPS2.Images.Gdi;
using NAPS2.ImportExport;
using NAPS2.Scan;

namespace NAPS2;

internal static class ScanBenchmark
{
    public static async Task Main(string[] args)
    {
        using var context = new ScanningContext(new GdiImageContext());
        if (args[0] == "--pdf")
        {
            var timer = Stopwatch.StartNew();
            await foreach (var page in new NAPS2.Pdf.PdfImporter(context).Import(args[1]))
            {
                using var owned = page;
                using (var rendered = page.Render())
                    Console.WriteLine($"Import {rendered.Width}x{rendered.Height} {timer.Elapsed.TotalMilliseconds:F0} ms");
                for (int i = 0; i < int.Parse(args[2]); i++)
                {
                    timer.Restart();
                    using var pair = PageComparison.Create(context, page);
                    timer.Stop();
                    if (pair.Text.Error != null) throw new Exception(pair.Text.Error);
                    var md = pair.Text.Markdown;
                    Console.WriteLine($"Pipeline {timer.Elapsed.TotalMilliseconds:F0} ms, table lines {md.Split('\n').Count(l => l.StartsWith('|'))}");
                    if (args.Length > 3) File.WriteAllText(args[3], md);
                }
            }
            return;
        }
        using var source = context.ImageContext.Load(args[0]);
        Console.WriteLine($"{source.Width}x{source.Height} {source.PixelFormat}");
        var type = typeof(PageComparison);
        var native = type.Assembly.GetType("NAPS2.Images.NativeScanPixels")!;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        Environment.SetEnvironmentVariable("NAPS2_DISABLE_RUST", null);
        if (native.GetMethod("TryPng", flags)!.Invoke(null, [source, 1d]) == null)
            throw new InvalidOperationException("Native library unavailable or unsupported image layout");
        if (native.GetField("Scorer", flags)!.GetValue(null) == null)
            throw new InvalidOperationException("Missing native deskew support");
        if (native.GetField("Corrector", flags)!.GetValue(null) == null)
            throw new InvalidOperationException("Missing native correction support");
        var correct = native.GetMethod("CorrectDocument", flags)!.CreateDelegate<Func<IMemoryImage, IMemoryImage>>();
        byte[]? expected = null;
        foreach (var rust in Modes(int.Parse(args[1]) + 1))
        {
            using var input = source.Clone();
            var timer = Stopwatch.StartNew();
            using var result = correct(input);
            timer.Stop();
            using var bmp = result.SaveToMemoryStream(ImageFileFormat.Bmp);
            var bytes = bmp.ToArray();
            expected ??= bytes;
            var offset = BitConverter.ToInt32(bytes, 10);
            if (!bytes.AsSpan(offset).SequenceEqual(expected.AsSpan(offset)))
                throw new Exception("Correction pixels changed");
            Console.WriteLine($"Correction {rust} {timer.Elapsed.TotalMilliseconds:F2}");
        }
        var angle = type.GetMethod("SkewAngle", flags)!.CreateDelegate<Func<IMemoryImage, double>>();
        double? originalAngle = null;
        foreach (var rust in Modes(int.Parse(args[1]) + 1))
        {
            var timer = Stopwatch.StartNew();
            var skew = angle(source);
            timer.Stop();
            originalAngle ??= skew;
            if (originalAngle != skew) throw new Exception("Skew angle changed");
            Console.WriteLine($"Deskew {rust} {timer.Elapsed.TotalMilliseconds:F2} {skew}");
        }
        foreach (var method in new[] { "AlignedPng", "FitPreview" })
        {
            var encode = type.GetMethod(method, flags)!.CreateDelegate<Func<IMemoryImage, byte[]>>();
            byte[]? baseline = null;
            foreach (var rust in Modes(int.Parse(args[1]) + 1))
            {
                var timer = Stopwatch.StartNew();
                var png = encode(source);
                timer.Stop();
                Console.WriteLine($"{method} {rust} {timer.Elapsed.TotalMilliseconds:F2} {png.Length}");
                if (baseline == null) baseline = png;
                else if (rust && baseline.Length > 0)
                {
                    using var a = context.ImageContext.Load(new MemoryStream(baseline));
                    using var b = context.ImageContext.Load(new MemoryStream(png));
                    if (a.Width != b.Width || a.Height != b.Height) throw new Exception("Size mismatch");
                    using var x = a.SaveToMemoryStream(ImageFileFormat.Bmp);
                    using var y = b.SaveToMemoryStream(ImageFileFormat.Bmp);
                    var left = x.ToArray();
                    var right = y.ToArray();
                    if (left.Length != right.Length) throw new Exception("Pixel format mismatch");
                    long sum = 0;
                    int start = BitConverter.ToInt32(left, 10);
                    for (int i = start; i < left.Length; i++) sum += Math.Abs(left[i] - right[i]);
                    var error = (double)sum / (left.Length-start);
                    Console.WriteLine($"Mean byte difference {error:F4}");
                    if (method == "AlignedPng" && sum != 0) throw new Exception("Changed aligned pixels");
                    baseline = [];
                }
            }
        }
        if (args.Length < 3) return;
        await foreach (var image in new ImageImporter(context).Import(args[0]))
        {
            using var owned = image;
            string? markdown = null;
            foreach (var rust in Modes(int.Parse(args[2])))
            {
                var timer = Stopwatch.StartNew();
                using var pair = PageComparison.Create(context, image);
                timer.Stop();
                if (pair.Text.Error != null) throw new Exception(pair.Text.Error);
                markdown ??= pair.Text.Markdown;
                if (markdown != pair.Text.Markdown) throw new Exception("OCR changed");
                Console.WriteLine($"Pipeline {rust} {timer.Elapsed.TotalMilliseconds:F2} {markdown.Length}");
            }
        }
    }

    private static IEnumerable<bool> Modes(int pairs)
    {
        for (int i = 0; i < pairs; i++)
        foreach (var rust in new[] { i % 2 != 0, i % 2 == 0 })
        {
            Environment.SetEnvironmentVariable("NAPS2_DISABLE_RUST", rust ? null : "1");
            yield return rust;
        }
    }
}
