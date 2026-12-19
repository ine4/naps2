using System.Runtime.InteropServices;

namespace NAPS2.Images;

// Only the Windows x64 build ships this optional helper. Resolve from the application
// directory exclusively; never probe the working directory of a document.
internal static class NativeScanPixels
{
    private delegate IntPtr Encode(IntPtr pixels, int stride, int width, int height, int channels,
        int targetWidth, int targetHeight, out nuint length);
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
