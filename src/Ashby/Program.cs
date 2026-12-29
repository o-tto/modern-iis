using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ModernIIS.Ashby;

/// <summary>
/// One step of a deployment, started by Karen under the account that may do that step and nothing more:
/// fetch and build as the build account, install as the account of the app.
/// Lines that start with ASHBY- are for Karen; everything else is for the log.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            switch (args)
            {
                case ["fetch", var repository, var branch, var source]: await Git.FetchAsync(repository, branch, source); return 0;
                case ["newest", var repository, var branch]: await Git.NewestAsync(repository, branch); return 0;
                case ["look", var repository, var branch, var project, var folder]: await Look.AtAsync(repository, branch, project, folder); return 0;
                case ["build", var source, var project, var release]: await Builder.BuildAsync(source, project, release); return 0;
                case ["install", var release, var site, var manifest]: Installer.Install(release, site, manifest); return 0;
                default: throw new StepException("Ashby is started by Karen and is not meant to be run by hand.");
            }
        }
        catch (Exception e) when (e is StepException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("ASHBY-ERROR " + e.Message.ReplaceLineEndings(" "));
            return 1;
        }
    }
}

internal sealed class StepException(string message) : Exception(message);

internal static class Tool
{
    /// <summary>The full path of a script. Windows scripts such as npm.cmd look for their own files in the wrong folder without it.</summary>
    public static string Find(string script) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(folder => Path.Combine(folder.Trim('"'), script)).FirstOrDefault(p => Path.IsPathFullyQualified(p) && File.Exists(p)) ?? script;

    /// <summary>Runs a program and shows its output in the log. Its errors are shown too, and explain the exception.</summary>
    public static async Task RunAsync(string directory, string program, params string[] arguments)
    {
        Console.WriteLine($"> {Path.GetFileNameWithoutExtension(program)} {string.Join(' ', arguments)}");
        var last = "";
        var code = await StartAsync(directory, program, arguments, (isError, line) =>
        {
            // Compilers explain themselves on standard output, git on standard error.
            if (line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("fatal:", StringComparison.Ordinal) || (isError && last == "")) { if (!last.Contains("error ", StringComparison.Ordinal)) last = line.Trim(); }
            Console.WriteLine(line);
        });
        if (code != 0) throw new StepException($"{Path.GetFileNameWithoutExtension(program)} failed with exit code {code}. {last}");
    }

    public static async Task<string> ReadAsync(string directory, string program, params string[] arguments)
    {
        var text = new StringBuilder();
        var reason = "";
        var code = await StartAsync(directory, program, arguments, (isError, line) => { 
            if (!isError) { text.AppendLine(line); return; }
            // The first line that git calls fatal says why. What comes after it is only advice.
            if (!reason.StartsWith("fatal:", StringComparison.Ordinal) && line.Trim() != "") reason = line.Trim();
            Console.WriteLine(line);
        });
        return code == 0 ? text.ToString().Trim() : throw new StepException($"{Path.GetFileNameWithoutExtension(program)} failed with exit code {code}. {reason}".TrimEnd());
    }

    private static async Task<int> StartAsync(string directory, string program, string[] arguments, Action<bool, string> onLine)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close(); // nothing may wait for an answer
            var gate = new Lock();
            void Show(bool isError, string? line) { if (line is not null) lock (gate) onLine(isError, line); }
            process.OutputDataReceived += (_, e) => Show(false, e.Data);
            process.ErrorDataReceived += (_, e) => Show(true, e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Win32Exception) { throw new StepException($"{Path.GetFileNameWithoutExtension(program)} is needed for this repository, but it is not installed on this machine."); }
    }
}

internal static class Git
{
    public static async Task NewestAsync(string repository, string branch)
    {
        var reference = branch == "" ? "HEAD" : "refs/heads/" + branch;
        var line = (await Tool.ReadAsync(Environment.CurrentDirectory, "git", "ls-remote", repository, reference)).Split('\n').Select(l => l.Trim().Split('\t')).FirstOrDefault(l => l.Length == 2 && l[1] == reference);
        Console.WriteLine("ASHBY-NEWEST " + (line?[0] ?? throw new StepException(branch == "" ? "The repository is still empty." : $"The repository has no branch '{branch}'.")));
    }

    public static async Task FetchAsync(string repository, string branch, string source)
    {
        Directory.CreateDirectory(source);
        if (!Directory.Exists(Path.Combine(source, ".git"))) await Tool.RunAsync(source, "git", "init", "--quiet");
        await Tool.RunAsync(source, "git", "fetch", "--depth", "1", "--no-tags", "--force", repository, branch == "" ? "HEAD" : "refs/heads/" + branch);
        await ChangeFilesAsync(source, "checkout", "--quiet", "--force", "--detach", "FETCH_HEAD");
        // Always from a clean start, so that a build never depends on the one before it.
        await ChangeFilesAsync(source, "clean", "-ffdxq");
        if (File.Exists(Path.Combine(source, ".gitmodules"))) await Tool.RunAsync(source, "git", "submodule", "update", "--init", "--recursive", "--force", "--depth", "1");
        Console.WriteLine("ASHBY-COMMIT " + await Tool.ReadAsync(source, "git", "log", "-1", "--format=%h %s"));
    }

    /// <summary>Windows does not change a file that another program has open, such as a virus scanner that looks at the build before this one. That is over in a moment.</summary>
    private static async Task ChangeFilesAsync(string source, params string[] arguments)
    {
        for (var tries = OperatingSystem.IsWindows() ? 10 : 1; ; tries--)
        {
            try { await Tool.RunAsync(source, "git", arguments); return; }
            catch (StepException) when (tries > 1) { await Task.Delay(1000); }
        }
    }
}
