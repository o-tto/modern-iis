namespace ModernIIS.Becca;

/// <summary>Mint, Ubuntu and Debian install programs with apt, and Fedora with dnf. Some packages have another name there.</summary>
public static class LinuxPackages
{
    public static bool UsesDnf { get; } = !File.Exists("/usr/bin/apt-get") && File.Exists("/usr/bin/dnf");
    public static string Tool => UsesDnf ? "dnf" : "apt";

    /// <summary>What a person can type to install a missing program.</summary>
    public static string Command(string apt, string? dnf = null) => $"sudo {Tool} install {(UsesDnf ? dnf ?? apt : apt)}";
}
