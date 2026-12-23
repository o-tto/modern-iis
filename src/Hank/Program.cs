namespace ModernIIS.Hank;

/// <summary>
/// Starts one app for Karen and makes sure it never outlives her.
/// On Linux this process gives up its rights and then becomes the app (exec).
/// On Windows it stays next to the app, because a clean stop needs a shared console. There it is started under the name of the site; see ProgramNames in Karen.
/// Usage: Hank --name N --parent PID --dir D [--uid U --gid G [--group G]] [--net-bind] [--account A] [--own-input] -- program args...
/// The last two are for Windows: the account to use, and that standard input is for the program and not for Hank.
/// Variables for the app arrive as HANK_ENV_X. They may come from the app's own folder, so they
/// must not influence this process: a DOTNET_STARTUP_HOOKS would otherwise run here as root.
/// </summary>
internal static class Program
{
    public const string EnvironmentPrefix = "HANK_ENV_";

    private static int Main(string[] args)
    {
        try
        {
            var options = Options.Parse(args);
            return OperatingSystem.IsWindows() ? WindowsHost.Run(options) : LinuxHost.Run(options);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Modern IIS could not start the app: " + e.Message);
            return 126;
        }
    }
}

internal sealed record Options(string Name, int Parent, string Directory, uint? Uid, uint? Gid, uint? Group, bool NetBind, string? Account, bool OwnInput, string Program, string[] Arguments)
{
    public static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>();
        bool netBind = false, ownInput = false;
        var i = 0;
        for (; i < args.Length && args[i] != "--"; i++)
        {
            if (args[i] == "--net-bind") netBind = true;
            else if (args[i] == "--own-input") ownInput = true;
            else if (i + 1 < args.Length) values[args[i]] = args[++i];
        }
        if (i + 1 >= args.Length || !values.ContainsKey("--name") || !values.ContainsKey("--parent") || !values.ContainsKey("--dir"))
            throw new ArgumentException("Hank is started by Karen and is not meant to be run by hand.");
        uint? Number(string key) => values.TryGetValue(key, out var value) ? uint.Parse(value) : null;
        return new(values["--name"], int.Parse(values["--parent"]), values["--dir"], Number("--uid"), Number("--gid"), Number("--group"), netBind, values.GetValueOrDefault("--account"), ownInput, args[i + 1], args[(i + 2)..]);
    }

    public static IEnumerable<KeyValuePair<string, string>> AppEnvironment()
    {
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (((string)entry.Key).StartsWith(Hank.Program.EnvironmentPrefix, StringComparison.Ordinal))
                yield return new(((string)entry.Key)[Hank.Program.EnvironmentPrefix.Length..], (string?)entry.Value ?? "");
    }
}
