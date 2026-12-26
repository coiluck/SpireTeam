using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using SpireHost.Replay;

namespace SpireTeam;

internal sealed class ForecastWorker : IDisposable
{
    private static volatile bool windowsOnly = Environment.GetEnvironmentVariable("SPIRETEAM_FORECAST") == "windows";
    private readonly CancellationTokenSource stop = new();
    private readonly Task<Process> ready;
    private bool wsl;
    internal string Backend => wsl ? "WSL CUDA" : "Windows ONNX";
    internal Task Ready => ready;

    internal ForecastWorker() => ready = Task.Run(Start);

    private static bool Installed()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var distros = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
        if (distros == null) return false;
        foreach (var id in distros.GetSubKeyNames())
        {
            using var distro = distros.OpenSubKey(id);
            if (distro?.GetValue("DistributionName") as string == "Ubuntu-22.04") return true;
        }
        return false;
    }

    private async Task<Process> Start()
    {
        if (!windowsOnly)
        {
            try
            {
                if (Installed())
                {
                    var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"));
                    foreach (var arg in new[] { "-d", "Ubuntu-22.04", "--cd", "~", "-e", "sh", "-c",
                        "d=.local/share/spireteam; [ -f $d/installed ] || d=spireteam; exec $d/venv/bin/python $d/forecast/serve.py" })
                        info.ArgumentList.Add(arg);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    var process = await Launch(info, timeout.Token, "READY 115-fp32");
                    wsl = true;
                    return process;
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                Debug.WriteLine(e);
            }
            stop.Token.ThrowIfCancellationRequested();
            windowsOnly = true;
        }
        var windows = await WindowsForecast.Prepare(Policy.DirectoryPath,
            Path.GetDirectoryName(Environment.ProcessPath!)!, stop.Token);
        return await Launch(windows, stop.Token);
    }

    private static async Task<Process> Launch(ProcessStartInfo info, CancellationToken token, string ready = "READY")
    {
        token.ThrowIfCancellationRequested();
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        var process = new Process { StartInfo = info };
        string? error = null;
        process.ErrorDataReceived += (_, e) => { if (e.Data != null && (error?.Length ?? 0) < 4096) error += e.Data + "\n"; };
        process.Start();
        try
        {
            process.BeginErrorReadLine();
            while (await process.StandardOutput.ReadLineAsync().WaitAsync(token) is string line)
            {
                if (line == ready) return process;
                if (line.StartsWith("READY", StringComparison.Ordinal))
                    throw new IOException("Incompatible forecast worker");
            }
            throw new IOException(error ?? "Forecast worker did not start");
        }
        catch
        {
            Close(process);
            throw;
        }
    }

    internal Task<string> Predict(Request request) => Task.Run(async () =>
    {
        var process = await ready;
        string input = request.Encode();
        if (wsl)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
                gzip.Write(Encoding.UTF8.GetBytes(input));
            input = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        await process.StandardInput.WriteLineAsync(input);
        while (await process.StandardOutput.ReadLineAsync() is string line)
        {
            if (line.StartsWith("RESULT ")) return line[7..];
            if (line.StartsWith("FAIL ")) throw new InvalidDataException(line);
        }
        throw new IOException("Forecast worker exited");
    });

    private static void Close(Process process)
    {
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(2000)) process.Kill(true);
        }
        catch (Exception e) { Debug.WriteLine(e); }
        finally { process.Dispose(); }
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = Task.Run(async () =>
        {
            try { Close(await ready); }
            catch (Exception e) { Debug.WriteLine(e); }
            finally { stop.Dispose(); }
        });
    }
}
