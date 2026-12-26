using System.Diagnostics;
using System.Security.Cryptography;
using Leve.Core;

namespace Leve.App;

/// <summary>Checks GitHub Releases for a newer Leve, downloads its installer, checks it, and runs it quietly.</summary>
internal static class Updater
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders = { { "User-Agent", "Leve-updater" }, { "Accept", "application/vnd.github+json" } },
    };

    /// <summary>This build's version, e.g. 0.1.6.</summary>
    public static Version Current { get; } = typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    public static async Task<AvailableUpdate?> CheckAsync()
    {
        using var response = await Http.GetAsync(UpdateCheck.LatestReleaseApi);
        response.EnsureSuccessStatusCode();
        return UpdateCheck.FromRelease(await response.Content.ReadAsStringAsync(), Current);
    }

    public static async Task<string> DownloadAsync(AvailableUpdate update, IProgress<double> progress)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Leve-update");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Path.GetFileName(update.InstallerName));
        using (var response = await Http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync();
            await using var to = File.Create(file);
            var buffer = new byte[81920];
            long done = 0;
            while (true)
            {
                using var quiet = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                int n;
                try { n = await from.ReadAsync(buffer, quiet.Token); }
                catch (OperationCanceledException) { throw new IOException("the download stopped coming. Check the internet connection and try again."); }
                if (n == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (update.Size > 0) progress.Report((double)done / update.Size);
            }
        }
        if (update.Sha256 is { } expected)
        {
            string actual;
            await using (var s = File.OpenRead(file)) actual = Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant();
            if (actual != expected)
            {
                File.Delete(file);
                throw new InvalidDataException("the download was damaged. Try again.");
            }
        }
        return file;
    }

    /// <summary>Runs the installer quietly: it updates Leve and opens it again.</summary>
    public static void RunInstaller(string file)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = true };
        foreach (var a in new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/REOPEN=1", "/MERGETASKS=!desktopicon" }) start.ArgumentList.Add(a);
        Process.Start(start)?.Dispose();
    }
}
