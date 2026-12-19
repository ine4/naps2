using System.Diagnostics;
using System.Text;

namespace NAPS2.Images;

// One serialized pipe per stage. OCR of one page can overlap geometry of the next.
// Closing the parent's pipe on exit releases the Python process and its model sessions.
internal sealed class ScanWorker(string stage)
{
    private Process? _process;

    private Process Start()
    {
        var root = PageComparison.Root;
        var info = new ProcessStartInfo(Path.Combine(root, "runtime", "python.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { Path.Combine(root, "process.py"), "--worker", stage }
        };
        var process = Process.Start(info)!;
        process.ErrorDataReceived += (_, e) => Trace.WriteLine(e.Data);
        process.BeginErrorReadLine();
        return process;
    }

    public byte[][] Run(params byte[][] inputs)
    {
        lock (this)
        {
            if (_process is { HasExited: true })
            {
                _process.Dispose();
                _process = null;
            }
            var process = _process ??= Start();
            try
            {
                return Task.Run(() => Exchange(process, inputs, stage == "geometry" ? 2 : 1)).WaitAsync(TimeSpan.FromSeconds(120))
                    .GetAwaiter().GetResult();
            }
            catch
            {
                _process = null;
                try { if (!process.HasExited) process.Kill(true); }
                catch (InvalidOperationException) { }
                process.Dispose();
                throw;
            }
        }
    }

    private static byte[][] Exchange(Process process, byte[][] inputs, int count)
    {
        using var writer = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8, true);
        using var reader = new BinaryReader(process.StandardOutput.BaseStream, Encoding.UTF8, true);
        writer.Write((byte)(Environment.GetEnvironmentVariable("NAPS2_DISABLE_RUST") == "1" ? 0 : 1));
        foreach (var input in inputs)
        {
            writer.Write(input.Length);
            writer.Write(input);
        }
        writer.Flush();
        var result = new byte[count][];
        for (int i = 0; i < result.Length; i++)
        {
            int length = reader.ReadInt32();
            if (length is < 0 or > 536870912) throw new InvalidDataException("Invalid scan worker response");
            result[i] = GC.AllocateUninitializedArray<byte>(length);
            reader.BaseStream.ReadExactly(result[i]);
        }
        return result;
    }
}
