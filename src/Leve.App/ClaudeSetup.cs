using System.Diagnostics;
using Leve.Core;
using Leve.Core.Best;

namespace Leve.App;

/// <summary>Installs Claude Code and opens its sign-in, when the person asks. The same way as in Dilo.</summary>
internal static class ClaudeSetup
{
    /// <summary>One for all windows.</summary>
    public static Claude Claude { get; } = new();

    /// <summary>Anthropic's own installer, out of sight.</summary>
    public static async Task InstallAsync()
    {
        using var process = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", "irm https://claude.ai/install.ps1 | iex"])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(10));
        await output;
        await Claude.CheckAsync();
        if (Claude.State == ClaudeState.NotInstalled) throw new CompressException("Claude Code didn't install. Try again, or install it from claude.com/claude-code.");
    }

    /// <summary>Claude's own sign-in, in the browser; a small window shows the link in case the browser doesn't open. Waits up to five minutes.</summary>
    public static async Task SignInAsync(CancellationToken cancel)
    {
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
            Arguments = $"/d /c title Sign in to Claude for Leve by Noctera & \"{Claude.Exe}\" auth login",
        })?.Dispose();
        for (var i = 0; i < 100 && Claude.State != ClaudeState.Ready; i++)
        {
            await Task.Delay(3000, cancel);
            await Claude.CheckAsync();
        }
        if (Claude.State != ClaudeState.Ready) throw new CompressException("Leve didn't see you sign in. Try again.");
    }
}
