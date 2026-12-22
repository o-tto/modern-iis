using System.Diagnostics;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Starts the server on this machine without a window. It keeps running when the manager closes.</summary>
internal static class LocalServer
{
    /// <summary>The server that was installed next to this manager, or null.</summary>
    private static string? Program
    {
        get
        {
            var name = OperatingSystem.IsWindows() ? "ModernIIS.Karen.exe" : "ModernIIS.Karen";
            var file = Environment.GetEnvironmentVariable("MODERNIIS_SERVER") is { Length: > 0 } custom ? custom : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "server", name));
            return File.Exists(file) ? file : null;
        }
    }

    /// <summary>False when this manager watches a server of another account, which only that account can start.</summary>
    public static bool CanStart { get; } = Locations.UsesService || Program is not null && Locations.ForClient() == Locations.ForServer();

    public static async Task StartAsync(ControlClient control)
    {
        if (Locations.UsesService) { await StartServiceAsync(control); return; }
        var program = Program ?? throw new ControlException("The server program was not found next to this manager.");
        // On Linux it is cut loose from the terminal, which would otherwise take the server along when it closes.
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo(program) : new ProcessStartInfo("/bin/sh", ["-c", "exec setsid \"$0\" </dev/null >/dev/null 2>&1", program]);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WorkingDirectory = Path.GetDirectoryName(program)!;
        using var process = Process.Start(start)!;
        for (var wait = Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(30); await Task.Delay(200))
        {
            try { await control.GetStateAsync(); return; }
            catch (ControlException) when (!process.HasExited) { }
            catch (ControlException) { break; }
        }
        throw DidNotStart(Locations.ForServer().Data);
    }

    /// <summary>On Windows the user who installed it may start the service. Linux asks for the password.</summary>
    private static async Task StartServiceAsync(ControlClient control)
    {
        const int alreadyRunning = 1056;
        for (var wait = Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(60); await Task.Delay(500))
        {
            using var process = Process.Start(Command())!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            // While it is still stopping it counts as running, so ask again until it answers.
            if (process.ExitCode is not (0 or alreadyRunning)) throw new ControlException("The service did not start. " + output.Trim());
            try { await control.GetStateAsync(); return; }
            catch (ControlException) { }
        }
        throw DidNotStart(Locations.ForService().Data);
    }

    private static ProcessStartInfo Command()
    {
        var command = OperatingSystem.IsWindows() ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), ["start", InstalledService.WindowsName]) : new ProcessStartInfo("systemctl", ["start", InstalledService.LinuxName]);
        (command.UseShellExecute, command.CreateNoWindow, command.RedirectStandardOutput) = (false, true, true);
        return command;
    }

    private static ControlException DidNotStart(string data)
    {
        var reason = Path.Combine(data, Locations.StartProblem);
        return new("The server did not start. " + (File.Exists(reason) ? File.ReadAllText(reason) : $"The files in {Path.Combine(data, "logs")} may tell why."));
    }
}
