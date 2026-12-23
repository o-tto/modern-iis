using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

internal sealed class SetupException(string message) : Exception(message);

/// <summary>
/// The program that people download is the manager with the server packed inside. It installs both as a background service.
/// The Components page asks, and a second copy with administrator rights does the work.
/// </summary>
internal static class Setup
{
    private const string Program = "ModernIIS";
    private const string WindowsUninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ModernIIS";
    private const string DesktopFile = "/usr/share/applications/modern-iis.desktop";
    private static readonly bool Windows = OperatingSystem.IsWindows();
    private static readonly string Folder = Windows ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Modern IIS") : "/opt/modern-iis";
    private static readonly string[] Parts = ["server", "runtime", ProgramName, Uninstaller, "version.txt", Picture];
    /// <summary>For the menu of Linux.</summary>
    private const string Picture = "logo.png";
    private static string ProgramName => Windows ? Program + ".exe" : Program;
    /// <summary>For people who look in the folder. It only starts the program with the question.</summary>
    private static string Uninstaller => Windows ? "uninstall.cmd" : "uninstall.sh";
    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Modern IIS Manager.lnk");
    /// <summary>Tells the window what went wrong; a program with administrator rights cannot print to it on Windows.</summary>
    private static string ProblemFile => Path.Combine(Folder, "setup-problem.txt");

    private const string Yes = "--yes";
    private const int Canceled = 2;
    /// <summary>Generous, because Windows makes a profile for every new account, one after the other.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(4);

    /// <summary>Changes with every build. Null when this is not the packed program, but one from run.cmd or run.sh.</summary>
    private static string? OwnBuild { get; } = Read("payload.id");
    /// <summary>The version on the first line, the build on the second.</summary>
    private static string[] Installed => File.Exists(Path.Combine(Folder, "version.txt")) ? File.ReadAllLines(Path.Combine(Folder, "version.txt")) : [];
    private static string? InstalledBuild => Installed.ElementAtOrDefault(1);
    public static Version? InstalledVersion => Release.ParseVersion(Installed.FirstOrDefault());
    private static bool HasOwnData => Environment.GetEnvironmentVariable(Locations.DataVariable) is { Length: > 0 };

    public static bool IsPacked => OwnBuild is not null && !HasOwnData;
    /// <summary>This file is older than what is installed. It must not touch the newer server.</summary>
    public static bool IsOutdated => IsPacked && InstalledService.IsInstalled && InstalledVersion > Release.Own && File.Exists(Path.Combine(Folder, ProgramName));
    public static bool IsNeeded => IsPacked && !IsOutdated && (OwnBuild != InstalledBuild || !InstalledService.IsInstalled);
    public static bool IsUpdate => InstalledVersion is not null && InstalledService.IsInstalled;
    public static bool CanRemove => OwnBuild is not null && InstalledVersion is not null;

    /// <summary>What will happen, for the person who has to agree.</summary>
    public static string Plan(Version version, string userData)
    {
        var data = Locations.ForService().Data;
        var now = !IsUpdate ? "Modern IIS is not installed yet. It will run in the background and start together with this computer."
            : InstalledVersion == version ? $"Version {version} is already installed. It will be installed again."
            : $"Version {InstalledVersion} is installed. It will be updated to {version}.";
        var settings = IsUpdate ? $"Your sites and settings stay as they are, and a copy is kept in {ConfigBackup.FolderIn(data)}. The sites are offline for a moment. If the new version does not work, the old one is put back."
            : File.Exists(Path.Combine(data, "modern-iis.json")) ? "The sites and settings that are already there will be used again."
            : File.Exists(Path.Combine(userData, "modern-iis.json")) ? $"Your sites and settings are copied from {userData}. The originals stay."
            : "You start without sites.";
        return $"""
            {now}

            Program:             {Folder}
            Sites and settings:  {data}

            {settings}
            """;
    }

    /// <summary>Everything that can be known beforehand, so that nothing is stopped or changed for an update that cannot work.</summary>
    /// <returns>The settings as they are now, or null when there are none.</returns>
    private static string? CheckFirst(string userData)
    {
        if (OwnBuild is null) throw new SetupException("This program holds no server. Use the file that build/release.proj makes.");
        if (InstalledService.IsInstalled && InstalledVersion > Release.Own) throw new SetupException($"Version {InstalledVersion} is installed, which is newer than this file ({Release.Own}). Nothing was changed.");
        var service = Locations.ForService().ConfigFile;
        var file = File.Exists(service) ? service : Path.Combine(userData, "modern-iis.json");
        if (!File.Exists(file)) return null;
        try { _ = new ConfigStore(file); }
        catch (ConfigException e) { throw new SetupException($"This version cannot read your settings, so nothing was changed. {e.Message}"); }
        return file == service ? File.ReadAllText(file) : null;
    }

    private static string? Read(string name)
    {
        using var stream = typeof(Setup).Assembly.GetManifestResourceStream(name);
        return stream is null ? null : new StreamReader(stream).ReadToEnd().Trim();
    }

    // ---- In the window ----

    /// <param name="file">A newer version that was downloaded, or this program itself.</param>
    /// <returns>False when the user changed their mind.</returns>
    public static Task<bool> InstallAsync(string? file = null)
    {
        // On Windows a console window tells what will happen and asks. On Linux the manager has asked already, because there may be no terminal.
        string[] arguments = ["install", UserId(), Locations.ForServer().Data];
        return RunElevatedAsync(file ?? Environment.ProcessPath!, Windows ? arguments : [.. arguments, Yes]);
    }

    public static Task RemoveAsync() => RunElevatedAsync(Environment.ProcessPath!, "remove");

    /// <summary>For "ModernIIS --install" in a terminal.</summary>
    public static async Task<int> InstallFromTerminalAsync(bool yes)
    {
        string[] arguments = ["--setup", "install", UserId(), Locations.ForServer().Data, .. yes ? [Yes] : Array.Empty<string>()];
        try
        {
            if (Windows && !Environment.IsPrivilegedProcess) return await RunElevatedAsync(Environment.ProcessPath!, arguments[1..]) ? 0 : Canceled;
            if (Environment.IsPrivilegedProcess)
            {
                if (Environment.GetEnvironmentVariable("SUDO_UID") is { Length: > 0 }) throw new SetupException("Start this without sudo. It asks for your password itself, and then knows whose sites to take along.");
                return await RunAsync(arguments[1..]);
            }
            using var process = Process.Start(new ProcessStartInfo("sudo", ["--", Environment.ProcessPath!, .. arguments]) { UseShellExecute = false })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception e) when (e is SetupException or System.ComponentModel.Win32Exception) { Console.Error.WriteLine(e.Message); return 1; }
    }

    /// <summary>For uninstall.sh on a computer without a desktop, and for "--uninstall --yes".</summary>
    public static async Task<int> RemoveFromTerminalAsync(bool yes)
    {
        try
        {
            if (!CanRemove) throw new SetupException("Modern IIS is not installed.");
            if (!yes)
            {
                Console.Write($"This stops the web server and removes it from this computer.\nYour sites and settings stay in {Locations.ForService().Data}.\n\nContinue? [y/N] ");
                if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes")) return Canceled;
            }
            if (Environment.IsPrivilegedProcess) return await RunAsync(["remove"]);
            if (Windows) { await RemoveAsync(); return 0; }
            using var process = Process.Start(new ProcessStartInfo("sudo", ["--", Environment.ProcessPath!, "--setup", "remove"]) { UseShellExecute = false })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception e) when (e is SetupException or System.ComponentModel.Win32Exception) { Console.Error.WriteLine(e.Message); return 1; }
    }

    /// <summary>Opens the installed manager, so that the downloaded file can be thrown away.</summary>
    public static void OpenInstalled() { using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Folder, ProgramName)) { UseShellExecute = false }); }

    private static string UserId()
    {
        if (!OperatingSystem.IsWindows()) return getuid().ToString();
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static async Task<bool> RunElevatedAsync(string self, params string[] arguments)
    {
        string[] all = ["--setup", .. arguments];
        var start = Windows ? new ProcessStartInfo(self, all) { UseShellExecute = true, Verb = "runas" }
            : Environment.IsPrivilegedProcess ? new ProcessStartInfo(self, all) { RedirectStandardError = true }
            : new ProcessStartInfo("pkexec", [self, .. all]) { RedirectStandardError = true };
        try
        {
            using var process = Process.Start(start)!;
            var error = Windows ? "" : await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode is 0 or Canceled) return process.ExitCode == 0;
            if (!Windows && process.ExitCode is 126 or 127) throw new SetupException("Modern IIS needs your permission to install a background service.");
            if (Windows && File.Exists(ProblemFile)) error = await File.ReadAllTextAsync(ProblemFile);
            throw new SetupException(error.Trim() is { Length: > 0 } reason ? reason : "The setup did not finish.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new SetupException(Windows ? "Modern IIS needs your permission to install a background service." : $"Your system cannot ask for permission here. Run this in a terminal instead:\n\nsudo \"{self}\" {string.Join(' ', all.Select(a => $"\"{a}\""))}");
        }
    }

    // ---- With administrator rights ----

    public static async Task<int> RunAsync(string[] arguments)
    {
        try
        {
            if (!Environment.IsPrivilegedProcess) throw new SetupException("Start this as administrator.");
            if (Windows && File.Exists(ProblemFile)) File.Delete(ProblemFile);
            switch (arguments)
            {
                case ["install", _, var data]:
                    if (!AskFirst(data)) return Canceled;
                    if (Windows) return await RunApartAsync([.. arguments, Yes]);
                    await InstallAsync(arguments[1], data);
                    break;
                case ["install", var user, var userData, Yes]: await InstallAsync(user, userData); break;
                case ["remove"]: await UninstallAsync(); break;
                default: throw new SetupException("Unknown command.");
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            if (Windows && Directory.Exists(Folder)) File.WriteAllText(ProblemFile, e.Message);
            return 1;
        }
    }

    private static bool AskFirst(string userData)
    {
        if (Windows) AllocConsole();
        Console.WriteLine($"Modern IIS {Release.Own}\n");
        try { CheckFirst(userData); }
        catch (SetupException e) when (Windows)
        {
            // This window belongs to the setup alone, so it would close before anybody could read it.
            Console.WriteLine(e.Message + "\n\nPress Enter to close.");
            Console.ReadLine();
            throw;
        }
        Console.WriteLine(Plan(Release.Own, userData));
        Console.Write("\nContinue? [Y/n] ");
        // No answer at all, such as a closed window, is not a yes.
        return Console.ReadLine() is { } answer && answer.Trim().ToLowerInvariant() is "" or "y" or "yes";
    }

    /// <summary>Does the work in a process without a window, so that closing the console cannot stop it halfway.</summary>
    private static async Task<int> RunApartAsync(string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--setup", .. arguments]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        Console.WriteLine();
        async Task ShowAsync(StreamReader from) { while (await from.ReadLineAsync() is { } line) Console.WriteLine(line); }
        await Task.WhenAll(ShowAsync(process.StandardOutput), ShowAsync(process.StandardError), process.WaitForExitAsync());
        if (process.ExitCode == 0) { await Task.Delay(1500); return 0; }
        Console.WriteLine("\nPress Enter to close.");
        Console.ReadLine();
        return process.ExitCode;
    }

    private static async Task InstallAsync(string user, string userData)
    {
        // Ctrl+C or a closed terminal must not leave half an installation behind.
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => c.Cancel = true);
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = true);
        CheckFirst(userData);
        if (!Windows && !Directory.Exists("/run/systemd/system")) throw new SetupException("Modern IIS needs a Linux with systemd, such as Linux Mint, Ubuntu or Fedora.");
        string fresh = Path.Combine(Folder, "new"), old = Path.Combine(Folder, "old");
        Directory.CreateDirectory(Folder);
        foreach (var rest in new[] { fresh, old }) if (Directory.Exists(rest)) TryDelete(rest);
        if (Directory.Exists(fresh)) throw new SetupException($"{fresh} is in use. Restart the computer and try again.");
        Console.WriteLine("Unpacking...");
        Unpack(fresh);

        var update = InstalledService.IsInstalled;
        if (update)
        {
            Console.WriteLine("Stopping the server...");
            await StopServiceAsync();
        }
        // Again, now that nobody can change them anymore.
        string? settings;
        try { settings = CheckFirst(userData); }
        catch when (update) { await StartServiceAsync(); throw; }
        // A manager that is open keeps the old folder in use, so every time a new one.
        old = Path.Combine(Folder, "old-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(old);
        try { await SwapAsync(Folder, old); }
        catch when (update)
        {
            // Something keeps a file in use. Nothing has changed yet, so carry on with what was there.
            await SwapAsync(old, Folder);
            await StartServiceAsync();
            throw;
        }
        try
        {
            await SwapAsync(fresh, Folder);
            Register(user);
            var karen = Path.Combine(Folder, "server", "ModernIIS.Karen" + (Windows ? ".exe" : ""));
            Execute(karen, "--install", user, userData);
            // For build/check.sh, which wants to see the old version come back. Only an administrator gets here.
            if (Environment.GetEnvironmentVariable("MODERNIIS_CHECK_BROKEN") is { Length: > 0 }) { File.AppendAllText(Locations.ForService().ConfigFile, "broken"); throw new SetupException("Broken on purpose."); }
            Console.WriteLine(update ? "Starting the server..." : "Starting the server. The first time, this can take a minute or two...");
            await StartServiceAsync();
        }
        catch when (update)
        {
            // Sites that worked before must keep working.
            Console.WriteLine("The new version does not work. Putting the old one back...");
            await StopServiceAsync();
            var failed = Directory.CreateDirectory(Path.Combine(Folder, "old-" + Guid.NewGuid().ToString("N")[..8])).FullName;
            await SwapAsync(Folder, failed);
            await SwapAsync(old, Folder);
            // The new version may have saved something that the old one cannot read.
            var file = Locations.ForService().ConfigFile;
            if (settings is not null && (!File.Exists(file) || File.ReadAllText(file) != settings)) ConfigStore.WriteSafely(file, settings);
            Register(user);
            await StartServiceAsync();
            throw;
        }
        AddToMenu();
        Console.WriteLine($"Modern IIS {Release.Own} is installed in {Folder} and running. Open Modern IIS Manager from the menu of your system.");
        foreach (var rest in Directory.GetDirectories(Folder, "old-*").Append(fresh)) TryDelete(rest);
    }

    private static void Unpack(string folder)
    {
        using var payload = typeof(Setup).Assembly.GetManifestResourceStream("payload.zip") ?? throw new SetupException("This program holds no server. Use the file that build/release.proj makes.");
        ZipFile.ExtractToDirectory(payload, folder);
        File.Copy(Environment.ProcessPath!, Path.Combine(folder, ProgramName));
        File.WriteAllText(Path.Combine(folder, "version.txt"), $"{Release.Own}\n{OwnBuild}");
        File.WriteAllText(Path.Combine(folder, Uninstaller), Windows ? $"@start \"\" \"%~dp0{ProgramName}\" --uninstall\r\n"
            : $"#!/bin/sh\nexec \"$(dirname \"$(readlink -f \"$0\")\")/{ProgramName}\" --uninstall \"$@\"\n");
        using (var picture = Logo.Open()) using (var copy = File.Create(Path.Combine(folder, Picture))) picture.CopyTo(copy);
        if (OperatingSystem.IsWindows()) return;
        // The package can be made on Windows, which does not know which files are programs.
        const UnixFileMode read = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        const UnixFileMode run = read | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        foreach (var directory in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Append(folder).Append(Folder)) File.SetUnixFileMode(directory, run);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetUnixFileMode(file, Path.GetFileName(file) is Program or "uninstall.sh" or "dotnet" or "createdump" || Path.GetFileName(file).StartsWith("ModernIIS.", StringComparison.Ordinal) && !file.EndsWith(".dll", StringComparison.Ordinal) && !file.EndsWith(".json", StringComparison.Ordinal) ? run : read);
    }

    /// <summary>Moves the parts one by one, because Windows can rename a program that is open but not the folder around it.</summary>
    private static async Task SwapAsync(string from, string to)
    {
        foreach (var part in Parts)
        {
            string source = Path.Combine(from, part), target = Path.Combine(to, part);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(source)) Directory.Move(source, target);
                    else if (File.Exists(source)) File.Move(source, target);
                    break;
                }
                // A virus scanner or a process that is just ending.
                catch (Exception e) when (attempt < 40 && e is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
            }
        }
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the next update tries again
    }

    private static void Register(string user)
    {
        var karen = Path.Combine(Folder, "server", "ModernIIS.Karen");
        if (OperatingSystem.IsWindows())
        {
            var command = $"\"{karen}.exe\" --service {new SecurityIdentifier(user)}";
            const string name = InstalledService.WindowsName;
            if (!InstalledService.IsInstalled) Sc("create", name, "binPath=", command, "start=", "auto", "DisplayName=", "Modern IIS");
            // Like the part of IIS that starts the sites. Only with this account can it give every site an account of its own; the sites and the proxy never run with it.
            Sc("config", name, "binPath=", command, "start=", "auto", "obj=", "LocalSystem");
            Sc("description", name, "Runs the websites of Modern IIS.");
            Sc("failure", name, "reset=", "86400", "actions=", "restart/1000/restart/5000/restart/10000");
            Sc("failureflag", name, "1");
            // As Windows makes it, plus starting and stopping for the user who installs.
            Sc("sdset", name, "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)" + $"(A;;CCLCSWRPWPLOCRRC;;;{user})");
            return;
        }
        // Fedora limits a service whose file is not marked as a program. A failure is no problem: if it matters, the server does not start, and the setup tells that.
        if (File.Exists("/sys/fs/selinux/enforce")) Start("chcon", out _, "-t", "bin_t", karen);
        // "on-failure" leaves a server alone that was stopped in the manager, and never gives up on one that crashed.
        File.WriteAllText(InstalledService.UnitFile, $"""
            [Unit]
            Description=Modern IIS web server
            Wants=network-online.target
            After=network-online.target
            StartLimitIntervalSec=0

            [Service]
            Type=notify
            ExecStart={karen} --service {uint.Parse(user)}
            Restart=on-failure
            RestartSec=2
            KillMode=mixed
            TimeoutStopSec=130
            LimitNOFILE=1048576

            [Install]
            WantedBy=multi-user.target

            """.ReplaceLineEndings("\n"));
        Execute("systemctl", "daemon-reload");
        Execute("systemctl", "enable", "--quiet", InstalledService.LinuxName);
    }

    /// <summary>Also checks that the server really works, so that a broken version is never left behind.</summary>
    private static async Task StartServiceAsync()
    {
        if (Windows) Sc("start", InstalledService.WindowsName); else Execute("systemctl", "start", InstalledService.LinuxName);
        using var control = new ControlClient(Locations.ForService().ControlEndpoint);
        for (var wait = Stopwatch.StartNew(); ; await Task.Delay(300))
        {
            try
            {
                if ((await control.GetStateAsync()).Proxy == RunState.Started) return;
                if (wait.Elapsed > StartLimit) throw new SetupException("The server runs, but its proxy does not start.");
            }
            catch (ControlException) when (wait.Elapsed < StartLimit) { }
            catch (ControlException)
            {
                var reason = Path.Combine(Locations.ForService().Data, Locations.StartProblem);
                throw new SetupException("The server does not start. " + (File.Exists(reason) ? File.ReadAllText(reason) : ""));
            }
        }
    }

    private static async Task StopServiceAsync()
    {
        if (!Windows) { Execute("systemctl", "stop", InstalledService.LinuxName); return; }
        const int notRunning = 1062;
        var code = Start("sc.exe", out var output, "stop", InstalledService.WindowsName);
        if (code is not (0 or notRunning)) throw new SetupException("The service cannot be stopped. " + output);
        for (var wait = Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(140); await Task.Delay(300))
        {
            Start("sc.exe", out output, "query", InstalledService.WindowsName);
            // The number, because the words are translated.
            if (output.Split('\n').Any(l => l.Contains(": 1 ", StringComparison.Ordinal) && l.Contains("STOPPED", StringComparison.Ordinal))) return;
        }
        throw new SetupException("The sites are still busy. Try again later.");
    }

    private static void AddToMenu()
    {
        var program = Path.Combine(Folder, ProgramName);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!); // a server without a desktop does not have it
            File.WriteAllText(DesktopFile, $"[Desktop Entry]\nType=Application\nName=Modern IIS Manager\nComment=Manage the websites on this computer\nExec={program}\nIcon={Path.Combine(Folder, Picture)}\nCategories=Development;Network;System;\nTerminal=false\n");
            return;
        }
        var type = Type.GetTypeFromProgID("WScript.Shell")!;
        var shell = Activator.CreateInstance(type)!;
        const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod, set = System.Reflection.BindingFlags.SetProperty;
        var link = type.InvokeMember("CreateShortcut", call, null, shell, [Shortcut])!;
        link.GetType().InvokeMember("TargetPath", set, null, link, [program]);
        link.GetType().InvokeMember("WorkingDirectory", set, null, link, [Folder]);
        link.GetType().InvokeMember("Save", call, null, link, []);

        using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(WindowsUninstall);
        key.SetValue("DisplayName", "Modern IIS");
        key.SetValue("Publisher", "Modern IIS");
        key.SetValue("DisplayVersion", typeof(Setup).Assembly.GetName().Version!.ToString(3));
        key.SetValue("DisplayIcon", program);
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", $"\"{program}\" --uninstall");
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
    }

    /// <summary>The sites and settings stay.</summary>
    private static async Task UninstallAsync()
    {
        if (InstalledService.IsInstalled)
        {
            await StopServiceAsync();
            if (Windows) Sc("delete", InstalledService.WindowsName);
            else
            {
                Execute("systemctl", "disable", "--quiet", InstalledService.LinuxName);
                File.Delete(InstalledService.UnitFile);
                Execute("systemctl", "daemon-reload");
            }
        }
        if (OperatingSystem.IsWindows())
        {
            File.Delete(Shortcut);
            // Only there when the firewall was opened, so a failure is normal.
            Start(Path.Combine(Environment.SystemDirectory, "netsh.exe"), out _, "advfirewall", "firewall", "delete", "rule", "name=Modern IIS");
            Start(Path.Combine(Environment.SystemDirectory, "netsh.exe"), out _, "advfirewall", "firewall", "delete", "rule", "name=Modern IIS (home network)");
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(WindowsUninstall, throwOnMissingSubKey: false);
        }
        else if (File.Exists(DesktopFile)) File.Delete(DesktopFile);
        foreach (var part in Parts.Append("new").Concat(Directory.GetDirectories(Folder, "old-*").Select(d => Path.GetFileName(d))))
        {
            var path = Path.Combine(Folder, part);
            if (Directory.Exists(path)) TryDelete(path);
            else if (File.Exists(path) && !Windows) File.Delete(path);
            // This program itself is still open, so Windows removes it at the next start. Under another name, or it would take a new installation with it.
            else if (File.Exists(path)) try { File.Delete(path); }
                catch (UnauthorizedAccessException) { var rest = Path.Combine(Folder, $"old-{Guid.NewGuid():N}.exe"); File.Move(path, rest); MoveFileExW(rest, null, 4); }
        }
        if (!Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        else if (Windows) MoveFileExW(Folder, null, 4);
    }

    private static void Sc(params string[] arguments) => Execute("sc.exe", arguments);

    private static void Execute(string program, params string[] arguments)
    {
        if (Start(program, out var output, arguments) != 0) throw new SetupException($"{Path.GetFileName(program)} {arguments[0]} failed. {output}");
    }

    private static int Start(string program, out string output, params string[] arguments)
    {
        // Never a program with the same name from the folder of the download.
        if (program == "sc.exe") program = Path.Combine(Environment.SystemDirectory, program);
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        output = (output + error.Result).Trim();
        return process.ExitCode;
    }

    [DllImport("libc")] private static extern uint getuid();
    [DllImport("kernel32")] private static extern bool AllocConsole();
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileExW(string from, string? to, uint flags);
}
