using System.Text;

namespace ModernIIS.Karen;

/// <summary>
/// Gives the process of every site a name of its own, "ModernIIS.Shop", instead of "dotnet" for all of them.
/// Linux: a link with that name. Windows: a copy of the small program that .NET puts next to an app, which then starts the app of the site.
/// It is only a name, so whenever this is not possible a site simply runs under the ordinary one.
/// </summary>
internal static class ProgramNames
{
    /// <summary>Where that program expects the path of the app, which is relative to itself.</summary>
    private static readonly byte[] Mark = "c3ab8ff13720e8ad9047dd39466b3c8974e592c2fa383d4a3960714caef0c4f2"u8.ToArray();
    private const int Room = 1024;
    private static readonly string Template = Path.Combine(AppContext.BaseDirectory, "worker.template");
    private static readonly Lock Files = new();
    private static string? _folder;

    /// <param name="folder">Must be open to the accounts of the sites, and closed for changes by them.</param>
    public static void Prepare(string folder)
    {
        if (OperatingSystem.IsWindows() && !File.Exists(Template)) return;
        try
        {
            // Nothing in it is used any more: the processes of an earlier server ended together with it.
            if (Directory.Exists(folder)) try { Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Directory.CreateDirectory(Path.Combine(folder, "hosts"));
            _folder = folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>For a machine that refuses programs it does not know.</summary>
    public static void GiveUp() => _folder = null;

    public static string For(string pool) => "ModernIIS." + pool;

    /// <summary>The same command, but with the name of the pool.</summary>
    public static AppCommand Name(AppCommand command, string pool)
    {
        if (_folder is not { } folder) return command;
        var file = Path.Combine(folder, For(pool));
        if (!OperatingSystem.IsWindows()) return Link(file, command.Program) ? command with { Program = file } : command;

        if (command.Program == ChildProcess.Sibling("Atticus")) return Copy(file + ".exe", Path.ChangeExtension(command.Program, ".dll")) ? command with { Program = file + ".exe" } : command;
        // Node.js, Python and apps that bring their own .NET keep their name; the program next to them has the name of the pool.
        if (!Path.GetFileName(command.Program).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) || command.Arguments is not [var app, ..] || !app.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return command;
        return SameKind(command.Program) && Copy(file + ".exe", app) ? command with { Program = file + ".exe", Arguments = [.. command.Arguments.Skip(1)] } : command;
    }

    /// <summary>Hank, who stays next to the app on Windows. On Linux he becomes the app.</summary>
    public static string Host(string pool)
    {
        var hank = ChildProcess.Sibling("Hank");
        if (!OperatingSystem.IsWindows() || _folder is not { } folder) return hank;
        var file = Path.Combine(folder, "hosts", For(pool) + ".Host.exe"); // in a folder of their own, for a pool that is named "Shop.Host"
        return Copy(file, Path.ChangeExtension(hank, ".dll")) ? file : hank;
    }

    private static bool Link(string file, string program)
    {
        lock (Files)
            try
            {
                if (new FileInfo(file).LinkTarget == program) return true;
                File.Delete(file);
                File.CreateSymbolicLink(file, program);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Copy(string file, string app)
    {
        lock (Files)
            try
            {
                var path = Encoding.UTF8.GetBytes(Path.GetRelativePath(Path.GetDirectoryName(file)!, app));
                if (Path.IsPathRooted(Path.GetRelativePath(Path.GetDirectoryName(file)!, app)) || path.Length >= Room) return false; // on another disk
                var program = File.ReadAllBytes(Template);
                var at = program.AsSpan().IndexOf(Mark);
                if (at < 0) return false;
                program.AsSpan(at, Room).Clear();
                path.CopyTo(program, at);
                if (File.Exists(file))
                {
                    if (File.ReadAllBytes(file).AsSpan().SequenceEqual(program)) return true;
                    // Windows does not change a program that runs, but it does let it move out of the way.
                    File.Move(file, Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N") + ".old"));
                }
                File.WriteAllBytes(file, program);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A 64-bit program cannot start a 32-bit .NET.</summary>
    private static bool SameKind(string dotnet)
    {
        try { return Kind(dotnet) == Kind(Template); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }

        static ushort Kind(string file)
        {
            using var reader = new BinaryReader(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            reader.BaseStream.Position = 0x3C;
            reader.BaseStream.Position = reader.ReadUInt32() + 4;
            return reader.ReadUInt16();
        }
    }
}
