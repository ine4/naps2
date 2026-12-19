using System.Diagnostics.CodeAnalysis;

namespace NAPS2.Images;

internal sealed class PhotoCodec : IBundledCodec
{
    private readonly ScanWorker _worker = new("photo");

    internal static void Register()
    {
        if (!File.Exists(Path.Combine(PageComparison.Root, "runtime", "PIL", "Image.py"))) return;
        var codec = new PhotoCodec();
        foreach (var format in new[] { ImageFileFormat.Heic, ImageFileFormat.Avif, ImageFileFormat.Jpeg2000 })
        {
            ImageContext.BundledDecoders.TryAdd(format, codec);
        }
    }

    public bool TryDecode(ImageContext imageContext, Stream stream, [NotNullWhen(true)] out IMemoryImage? image)
    {
        using var input = new MemoryStream();
        stream.CopyTo(input);
        using var bitmap = new MemoryStream(_worker.Run(input.ToArray())[0]);
        image = imageContext.Load(bitmap);
        return true;
    }

    public bool TryEncode(IMemoryImage image, Stream stream, ImageSaveOptions options) => false;
}
