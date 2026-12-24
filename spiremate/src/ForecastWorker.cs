#if STS2_BETA
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using SpireHost.Replay;

namespace SpireMate;

internal sealed class ForecastWorker : IDisposable
{
    private readonly Process process = new()
    {
        StartInfo = new("wsl.exe", "-d Ubuntu-22.04 --cd ~ -e spireteam/venv/bin/python spireteam/forecast/serve.py")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false)
        }
    };
    private string? error;
    internal Task Ready { get; }

    internal ForecastWorker()
    {
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) error = e.Data; };
        process.Start();
        process.BeginErrorReadLine();
        Ready = WaitReady();
    }

    private async Task WaitReady()
    {
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            if (line == "READY") return;
        throw new IOException(error ?? "Forecast worker did not start");
    }

    internal Task<string> Predict(Request request) => Task.Run(async () =>
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
            gzip.Write(Encoding.UTF8.GetBytes(request.Encode()));
        await process.StandardInput.WriteLineAsync(Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length));
        var line = await process.StandardOutput.ReadLineAsync();
        if (line == null) throw new IOException(error ?? "Forecast worker exited");
        if (!line.StartsWith("RESULT ")) throw new InvalidDataException(line);
        return line[7..];
    });

    public void Dispose()
    {
        _ = Task.Run(() =>
        {
            try
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(2000)) process.Kill(true);
            }
            catch (Exception e) { Debug.WriteLine(e); }
            finally { process.Dispose(); }
        });
    }
}
#endif
