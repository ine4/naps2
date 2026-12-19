#nullable enable
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NAPS2.Images;
using NAPS2.Images.Gdi;
using NAPS2.ImportExport;
using NAPS2.Ocr;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2;

internal static class SmartScanCli
{
    private const string Usage = """
        smartscan devices [--json]
        smartscan process INPUT [ -o OUTPUT ] [--auto-crop] [--json]
        smartscan scan --device NAME_OR_ID -o OUTPUT [--source glass|feeder|duplex] [--dpi 300] [--auto-crop] [--json]
        smartscan worker

        INPUT is a PDF or image. Omit -o to print Markdown for a file.
        OUTPUT ends in .md, .pdf (searchable) or .zip (original and processed PDFs plus Markdown).
        Existing files are never replaced. Scanning uses WIA, US Letter, color, glass and 300 dpi by default.
        Worker reads one JSON array of arguments per line and returns one JSON response per job.
        Example: ["process","page.png","-o","page.md"]
        """;

    private sealed class UsageError(string message) : Exception(message);

    public static async Task<int> Main(string[] args)
    {
        PageComparison.RegisterPhotoDecoders();
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args is [] or ["help"] or ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args is ["worker"])
        {
            while (await Console.In.ReadLineAsync() is { } line)
            {
                try
                {
                    var job = JsonSerializer.Deserialize<string[]>(line);
                    if (job == null || job.Any(a => string.IsNullOrWhiteSpace(a)))
                        throw new JsonException("Expected a JSON array of non-empty arguments.");
                    await Run(job, true);
                }
                catch (JsonException ex)
                {
                    Reply(new { ok = false, code = 2, error = ex.Message });
                }
            }
            return 0;
        }
        return await Run(args, args.Contains("--json"));
    }

    private static void Reply(object value) => Console.WriteLine(JsonSerializer.Serialize(value));

    private static async Task<int> Run(string[] args, bool json)
    {
        try
        {
            var timer = Stopwatch.StartNew();
            using var context = new ScanningContext(new GdiImageContext());
            var controller = new ScanController(context);
            if (args is ["devices"] or ["devices", "--json"])
            {
                var devices = (await controller.GetDeviceList(Driver.Wia))
                    .Select(d => new { id = d.ID, name = d.Name }).ToList();
                if (json) Reply(new { ok = true, devices });
                else foreach (var device in devices) Console.WriteLine($"{device.name}\t{device.id}");
                return 0;
            }

            bool scan = args.FirstOrDefault() == "scan";
            if (!scan && (args.Length < 2 || args[0] != "process" || args[1].StartsWith('-')))
                throw new UsageError("Expected process INPUT, scan or devices. See smartscan --help.");
            string? input = scan ? null : Path.GetFullPath(args[1]);
            string? output = null, deviceName = null;
            bool autoCrop = false;
            int dpi = 300;
            var source = PaperSource.Flatbed;
            for (int i = scan ? 1 : 2; i < args.Length; i++)
            {
                string option = args[i];
                if (option == "--json") continue;
                if (option == "--auto-crop") { autoCrop = true; continue; }
                if (++i >= args.Length) throw new UsageError($"Missing value for {option}");
                string value = args[i];
                switch (option)
                {
                    case "-o" or "--output" when output == null:
                        output = Path.GetFullPath(value);
                        break;
                    case "--device" when scan && deviceName == null:
                        deviceName = value;
                        break;
                    case "--dpi" when scan:
                        if (!int.TryParse(value, out dpi) || dpi is < 50 or > 1200)
                            throw new UsageError("DPI must be between 50 and 1200.");
                        break;
                    case "--source" when scan:
                        source = value switch
                        {
                            "glass" => PaperSource.Flatbed,
                            "feeder" => PaperSource.Feeder,
                            "duplex" => PaperSource.Duplex,
                            _ => throw new UsageError("Use glass, feeder or duplex.")
                        };
                        break;
                    default: throw new UsageError($"Unknown or repeated option {option}");
                }
            }
            if (scan && (output == null || string.IsNullOrWhiteSpace(deviceName)))
                throw new UsageError("Scanning requires --device and -o. Run smartscan devices first.");
            string format = output == null ? ".md" : Path.GetExtension(output).ToLowerInvariant();
            if (format is not (".md" or ".pdf" or ".zip"))
                throw new UsageError("Choose a .md, .pdf or .zip output.");
            if (output != null)
            {
                if (Path.Exists(output)) throw new IOException($"Output already exists: {output}");
                if (!Directory.Exists(Path.GetDirectoryName(output))) throw new DirectoryNotFoundException("Output directory does not exist.");
            }
            if (!PageComparison.HasEnglish) throw new IOException("Missing SmartScan runtime. Run setup and rebuild.");
            IAsyncEnumerable<ProcessedImage> pages;
            if (input != null)
            {
                if (!File.Exists(input)) throw new FileNotFoundException($"Input not found: {input}");
                pages = Path.GetExtension(input).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                    ? new PdfImporter(context).Import(input)
                    : new ImageImporter(context).Import(input);
            }
            else
            {
                var devices = await controller.GetDeviceList(Driver.Wia);
                var matches = devices.Where(d => d.Name.Equals(deviceName, StringComparison.OrdinalIgnoreCase)
                    || d.ID.Equals(deviceName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1) throw new UsageError("Specify a unique WIA device ID from smartscan devices.");
                pages = controller.Scan(new ScanOptions
                {
                    Device = matches[0], Driver = Driver.Wia, Dpi = dpi, PaperSource = source,
                    PageSize = PageSize.Letter, BitDepth = BitDepth.Color, UseNativeUI = false
                });
            }
            var markdown = new List<string>();
            var originals = new List<ProcessedImage>();
            var processed = new List<ProcessedImage>();
            await foreach (var page in pages)
            {
                using var owned = page;
                using var pair = PageComparison.Create(context, page, autoCrop);
                if (pair.Text.Error != null) throw new IOException(pair.Text.Error);
                markdown.Add(pair.Text.Markdown);
                if (format == ".zip") originals.Add(pair.Original.Clone());
                if (format != ".md") processed.Add(pair.Processed.Clone());
            }
            if (markdown.Count == 0) throw new IOException("No pages returned.");
            string? text = format == ".md" ? string.Join("\n\n---\n\n", markdown) : null;
            if (output != null)
            {
                string temp = Path.Combine(Path.GetDirectoryName(output)!, Path.GetRandomFileName());
                var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    await using (file)
                    {
                        if (text != null) await file.WriteAsync(Encoding.UTF8.GetBytes(text));
                        else await Export(context, file, format, originals, processed, markdown);
                    }
                    File.Move(temp, output);
                }
                catch
                {
                    File.Delete(temp);
                    throw;
                }
            }
            if (json) Reply(new { ok = true, pages = markdown.Count, output, markdown = output == null ? text : null,
                elapsedMs = timer.ElapsedMilliseconds });
            else Console.WriteLine(output ?? text);
            return 0;
        }
        catch (Exception ex)
        {
            int code = ex is UsageError ? 2 : 1;
            if (json) Reply(new { ok = false, code, error = ex.Message });
            else Console.Error.WriteLine(ex.Message);
            return code;
        }
    }

    private static async Task Export(ScanningContext context, Stream output, string format,
        List<ProcessedImage> originals, List<ProcessedImage> processed, List<string> markdown)
    {
        context.OcrEngine = TesseractOcrEngine.Bundled(Path.Combine(PageComparison.Root, "runtime"));
        var exporter = new PdfExporter(context);
        async Task Pdf(Stream stream, List<ProcessedImage> pages)
        {
            if (!await exporter.Export(stream, pages, ocrParams: new OcrParams("eng")))
                throw new IOException("PDF export failed.");
        }
        if (format == ".pdf")
        {
            await Pdf(output, processed);
            return;
        }
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, true);
        foreach (var (name, pages) in new[] { ("original.pdf", originals), ("processed.pdf", processed) })
        {
            using var pdf = new MemoryStream();
            await Pdf(pdf, pages);
            pdf.Position = 0;
            using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            await pdf.CopyToAsync(entry);
        }
        for (int i = 0; i < markdown.Count; i++)
        {
            using var entry = zip.CreateEntry($"markdown/page-{i+1:0000}.md").Open();
            await entry.WriteAsync(Encoding.UTF8.GetBytes(markdown[i]));
        }
    }
}
