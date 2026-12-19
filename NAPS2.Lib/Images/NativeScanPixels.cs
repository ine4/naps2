using NAPS2.Images.Bitwise;
using System.Runtime.InteropServices;

namespace NAPS2.Images;

// Only the Windows x64 build ships this optional helper. Resolve from the application
// directory exclusively; never probe the working directory of a document.
internal static class NativeScanPixels
{
    private delegate int DetectCrop(IntPtr src, int stride, int w, int h, int c, [Out] int[] bounds);
    private delegate int CopyCrop(IntPtr src, int stride, int w, int h, int c, IntPtr dst, int dstStride,
        int x, int y, int width, int height);
    private static readonly DetectCrop? Detector;
    private static readonly CopyCrop? Copier;
    private delegate IntPtr Encode(IntPtr pixels, int stride, int width, int height, int channels,
        int targetWidth, int targetHeight, out nuint length);
    private delegate int Correct(IntPtr src, IntPtr dst, int stride, int width, int height, int channels,
        byte[] curves, int[]? scales);
    private static readonly Correct? Corrector;
    private delegate void Free(IntPtr data, nuint length);
    private delegate int Score(IntPtr pixels, int stride, int width, int height, int channels,
        int margin, IntPtr angles, int count, IntPtr output, int length);
    private static readonly Score? Scorer;
    private static readonly Encode? Encoder;
    private static readonly Free? Release;

    static NativeScanPixels()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var file = Path.Combine(PageComparison.Root, "scan_pixels.dll");
        if (!NativeLibrary.TryLoad(file, out var library)) return;
        if (NativeLibrary.TryGetExport(library, "scan_png", out var encode) &&
            NativeLibrary.TryGetExport(library, "scan_free", out var free))
        {
            if (NativeLibrary.TryGetExport(library, "scan_scores", out var score))
                Scorer = Marshal.GetDelegateForFunctionPointer<Score>(score);
            if (NativeLibrary.TryGetExport(library, "scan_correct", out var correct))
                Corrector = Marshal.GetDelegateForFunctionPointer<Correct>(correct);
            if (NativeLibrary.TryGetExport(library, "scan_detect_crop", out var detect) &&
                NativeLibrary.TryGetExport(library, "scan_crop", out var crop))
            {
                Detector = Marshal.GetDelegateForFunctionPointer<DetectCrop>(detect);
                Copier = Marshal.GetDelegateForFunctionPointer<CopyCrop>(crop);
            }
            Encoder = Marshal.GetDelegateForFunctionPointer<Encode>(encode);
            Release = Marshal.GetDelegateForFunctionPointer<Free>(free);
        }
        else NativeLibrary.Free(library);
    }

    private static bool Supported(BitwiseImageData data) =>
        data.stride > 0 && !data.invertY && !data.invertColorSpace && !data.premultipliedAlpha &&
        data.bOff == 0 && data.gOff == 1 && data.rOff == 2 &&
        (data.bitsPerPixel == 24 || data.bitsPerPixel == 32 && data.hasAlpha && data.aOff == 3);

    internal static unsafe bool TryScore(IMemoryImage image, int margin, Deskewer.SinCos[] angles, int[,] scores)
    {
        if (Scorer == null || Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") == "1") return false;
        using var locked = image.Lock(LockMode.ReadOnly, out var data);
        if (!Supported(data)) return false;
        fixed (Deskewer.SinCos* coefficients = angles)
        fixed (int* output = scores)
            return Scorer(data.safePtr, data.stride, data.w, data.h, data.bytesPerPixel, margin,
                (IntPtr)coefficients, angles.Length, (IntPtr)output, scores.Length) == 1;
    }

    internal static ScanBounds Detect(IMemoryImage image)
    {
        var full = new ScanBounds(0, 0, image.Width, image.Height);
        if (Detector == null || Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") == "1") return full;
        using var read = image.Lock(LockMode.ReadOnly, out var src);
        var b = new int[4];
        if (!Supported(src) || Detector(src.safePtr, src.stride, src.w, src.h, src.bytesPerPixel, b) != 1)
            return full;
        var result = new ScanBounds(b[0], b[1], b[2], b[3]);
        return result.Fits(full) ? result : full;
    }

    internal static IMemoryImage Crop(IMemoryImage image, ScanBounds bounds)
    {
        if (!bounds.Fits(new ScanBounds(0, 0, image.Width, image.Height)))
            throw new ArgumentOutOfRangeException(nameof(bounds));
        if (Copier != null && Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") != "1")
        {
            var result = image.ImageContext.Create(bounds.Width, bounds.Height, image.PixelFormat);
            bool copied = false;
            try
            {
                result.SetResolution(image.HorizontalResolution, image.VerticalResolution);
                using var read = image.Lock(LockMode.ReadOnly, out var src);
                using var write = result.Lock(LockMode.WriteOnly, out var dst);
                copied = Supported(src) && Supported(dst) && src.bytesPerPixel == dst.bytesPerPixel &&
                    Copier(src.safePtr, src.stride, src.w, src.h, src.bytesPerPixel, dst.safePtr, dst.stride,
                        bounds.Left, bounds.Top, bounds.Width, bounds.Height) == 1;
                if (copied) return result;
            }
            finally { if (!copied) result.Dispose(); }
        }
        return image.Clone().PerformTransform(new CropTransform(bounds.Left, image.Width - bounds.Right,
            bounds.Top, image.Height - bounds.Bottom));
    }

    internal static IMemoryImage CorrectDocument(IMemoryImage image)
    {
        var histogram = new WhiteBlackPointPreOp(CorrectionMode.Document);
        histogram.Perform(image);
        var calibration = new WhiteBlackPointOp(histogram, preserveStrokes: true);
        if (TryCorrect(image, calibration) is { } native) return native;
        calibration.Perform(image);
        var result = image.CopyBlank();
        try
        {
            new BilateralFilterOp().Perform(image, result);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static IMemoryImage? TryCorrect(IMemoryImage image, WhiteBlackPointOp calibration)
    {
        if (Corrector == null || Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") == "1") return null;
        if (calibration.DocumentCurves is not { Length: 1024 } curves ||
            calibration.ChromaScales is { Length: not 256 }) return null;
        var output = image.CopyBlank();
        bool success = false;
        try
        {
            using var read = image.Lock(LockMode.ReadOnly, out var src);
            using var write = output.Lock(LockMode.WriteOnly, out var dst);
            success = Supported(src) && Supported(dst) && src.stride == dst.stride &&
                      src.bytesPerPixel == dst.bytesPerPixel &&
                      Corrector(src.safePtr, dst.safePtr, src.stride, src.w, src.h, src.bytesPerPixel,
                          curves, calibration.ChromaScales) == 1;
            return success ? output : null;
        }
        finally
        {
            if (!success) output.Dispose();
        }
    }

    internal static byte[]? TryPng(IMemoryImage image, double scale)
    {
        if (Encoder == null || Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") == "1") return null;
        int width = Math.Max(1, (int)Math.Round(image.Width * scale));
        int height = Math.Max(1, (int)Math.Round(image.Height * scale));
        using var locked = image.Lock(LockMode.ReadOnly, out var data);
        if (!Supported(data)) return null;
        var result = Encoder(data.safePtr, data.stride, data.w, data.h, data.bytesPerPixel,
            width, height, out var length);
        if (result == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[checked((int)length)];
            Marshal.Copy(result, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { Release!(result, length); }
    }
}
