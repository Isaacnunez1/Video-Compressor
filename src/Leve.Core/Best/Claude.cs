using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Leve.Core.Best;

public enum ClaudeState { NotInstalled, SignedOut, Ready }

/// <summary>
/// Claude through the person's own sign-in: Claude Code, Anthropic's own app, on this PC. Nothing goes anywhere else.
/// When Dilo uses an account that was added in Dilo, Leve uses that one too.
/// </summary>
public sealed class Claude
{
    /// <summary>Good at judging pictures, without using up a plan quickly.</summary>
    private const string Model = "sonnet";

    public ClaudeState State { get; private set; } = ClaudeState.NotInstalled;
    public string? Exe { get; private set; }
    /// <summary>The email of the account in use, when it can be read.</summary>
    public string? Email { get; private set; }
    private string? _account; // an account's own folder; null for this PC's own sign-in

    /// <summary>Looks for Claude Code and for an account that is signed in.</summary>
    public async Task CheckAsync()
    {
        (Exe, Email, _account) = (Find(), null, null);
        State = Exe is null ? ClaudeState.NotInstalled : ClaudeState.SignedOut;
        if (Exe is null) return;
        foreach (var account in new[] { DilosAccount(), null }.Distinct())
        {
            if (!await SignedInAsync(Exe, account)) continue;
            (State, _account, Email) = (ClaudeState.Ready, account, EmailOf(account));
            return;
        }
    }

    private static string? Find()
    {
        // The build's checks use a stand-in.
        if (Environment.GetEnvironmentVariable("LEVE_CLAUDE") is { Length: > 0 } standIn) return File.Exists(standIn) ? standIn : null;
        var windows = OperatingSystem.IsWindows();
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim('"')).ToList();
        // Where the official installers put it, in case Leve started before PATH was updated.
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        if (windows)
        {
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "claude"));
        }
        string[] names = windows ? ["claude.exe", "claude.cmd"] : ["claude"];
        return dirs.SelectMany(d => names.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists);
    }

    private static string? DilosAccount()
    {
        try
        {
            var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(LevePaths.Dilo, "settings.json")));
            if (settings?["ClaudeAccount"]?.ToString() is not { Length: > 0 } id || id != Path.GetFileName(id)) return null;
            var folder = Path.Combine(LevePaths.Dilo, "accounts", id);
            return Directory.Exists(folder) ? folder : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    private static string? EmailOf(string? account)
    {
        try
        {
            var folder = account ?? Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return JsonNode.Parse(File.ReadAllText(Path.Combine(folder, ".claude.json")))?["oauthAccount"]?["emailAddress"]?.ToString();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    private static async Task<bool> SignedInAsync(string exe, string? account)
    {
        try
        {
            using var process = Process.Start(Start(exe, ["auth", "status", "--json"], Path.GetTempPath(), account))!;
            process.StandardInput.Close();
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(patience.Token); }
            catch (OperationCanceledException) { Compressor.Kill(process); return false; }
            await errors;
            return Json(await output)?["loggedIn"]?.GetValue<bool>() == true;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException) { return false; }
    }

    /// <summary>A start for Claude Code. A .cmd (an npm install) has to go through cmd.exe; no argument here holds characters it treats specially.</summary>
    private static ProcessStartInfo Start(string exe, IEnumerable<string> arguments, string folder, string? account)
    {
        ProcessStartInfo start;
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            start = new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"\"{exe}\" {string.Join(" ", arguments.Select(a => a.Length == 0 || a.Contains(' ') ? $"\"{a}\"" : a))}\"" };
        else if (exe.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) // the stand-in
            start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3", [exe, .. arguments]);
        else start = new ProcessStartInfo(exe, arguments);
        start.WorkingDirectory = folder;
        if (account is not null) start.Environment["CLAUDE_CONFIG_DIR"] = account;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        start.StandardInputEncoding = new UTF8Encoding(false);
        return start;
    }

    /// <summary>One question with pictures (JPEG files), one answer. Claude gets no tools: it can only answer.</summary>
    public async Task<string> AskAsync(string rules, string question, IReadOnlyList<string> pictures, CancellationToken cancel)
    {
        if (Exe is null) throw new CompressException("Claude isn't set up yet.");
        var folder = Path.Combine(LevePaths.Root, "claude");
        // Its own folder, whose settings keep the person's own Claude Code hooks from running.
        Directory.CreateDirectory(Path.Combine(folder, ".claude"));
        await File.WriteAllTextAsync(Path.Combine(folder, ".claude", "settings.json"), "{ \"disableAllHooks\": true }", cancel);
        var rulesFile = Path.Combine(folder, "rules.txt");
        await File.WriteAllTextAsync(rulesFile, rules, cancel);

        var content = new JsonArray();
        foreach (var picture in pictures)
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(picture, cancel)) },
            });
        content.Add(new JsonObject { ["type"] = "text", ["text"] = question });
        var message = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } };

        Process process;
        try
        {
            process = Process.Start(Start(Exe, ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--model", Model,
                "--system-prompt-file", rulesFile, "--no-session-persistence", "--strict-mcp-config", "--tools", ""], folder, _account))!;
        }
        catch (Win32Exception e) { throw new CompressException("Claude Code didn't start: " + e.Message); }
        using (process)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromMinutes(15));
            using var stop = patience.Token.Register(() => Compressor.Kill(process));
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var send = Task.Run(async () =>
            {
                try
                {
                    await process.StandardInput.WriteLineAsync(message.ToJsonString());
                    process.StandardInput.Close();
                }
                catch (IOException) { } // it stopped early: what it printed says why
            }, CancellationToken.None);
            JsonNode? result = null;
            while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
                if (line.StartsWith('{') && line.Contains("\"result\"") && Json(line) is { } e && e["type"]?.ToString() == "result") result = e;
            await send;
            await process.WaitForExitAsync(CancellationToken.None);
            cancel.ThrowIfCancellationRequested();
            if (patience.IsCancellationRequested) throw new CompressException("Claude took too long to answer. Try again.");
            var said = result?["result"]?.ToString();
            if (result is null || result["is_error"]?.GetValue<bool>() == true || string.IsNullOrWhiteSpace(said))
            {
                var why = (string.IsNullOrWhiteSpace(said) ? await errors : said).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "no answer";
                throw new CompressException($"Claude couldn't do it: {(why.Length > 200 ? why[..200] + "…" : why)}");
            }
            return said;
        }
    }

    /// <summary>The JSON in a text that may have words around it.</summary>
    internal static JsonNode? Json(string text)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        if (start < 0 || end < start) return null;
        try { return JsonNode.Parse(text[start..(end + 1)]); }
        catch (JsonException) { return null; }
    }
}
