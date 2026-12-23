using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ModernIIS.Rath;

/// <summary>Makes the browsers of the current user trust the local certificates of this server.</summary>
internal static class LocalTrust
{
    private const string Name = "Modern IIS Local Authority";

    /// <summary>Returns what happened, in words for the user.</summary>
    public static async Task<string> InstallAsync(string authorityPem)
    {
        if (OperatingSystem.IsWindows())
        {
            using var certificate = X509Certificate2.CreateFromPem(authorityPem);
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            try { store.Add(certificate); } // Windows asks the user to confirm this
            catch (CryptographicException) { return "The local certificates are not trusted, because the question from Windows was not answered with Yes."; }
            return "Browsers on this account now trust the local certificates. Restart your browser to see the effect.";
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, authorityPem);
            var chrome = Path.Combine(home, ".pki", "nssdb");
            if (!File.Exists(Path.Combine(chrome, "cert9.db")))
            {
                Directory.CreateDirectory(chrome, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await CertUtilAsync("-N", "--empty-password", "-d", "sql:" + chrome);
            }
            string[] firefox = [".mozilla/firefox", ".config/mozilla/firefox", "snap/firefox/common/.mozilla/firefox", ".var/app/org.mozilla.firefox/.mozilla/firefox"];
            var profiles = firefox.Select(f => Path.Combine(home, f)).Where(Directory.Exists).SelectMany(Directory.GetDirectories).Where(p => File.Exists(Path.Combine(p, "cert9.db"))).ToList();
            foreach (var database in profiles.Prepend(chrome))
            {
                await CertUtilAsync(ignoreErrors: true, "-D", "-n", Name, "-d", "sql:" + database); // an older authority
                await CertUtilAsync("-A", "-n", Name, "-t", "C,,", "-i", file, "-d", "sql:" + database);
            }
            return $"Chrome, Chromium and {profiles.Count} Firefox profile(s) of this account now trust the local certificates. Restart your browser to see the effect.";
        }
        catch (Win32Exception) { return "The tool that adds certificates to browsers is not installed. Run this command and try again:\n\n" + ModernIIS.Becca.LinuxPackages.Command("libnss3-tools", "nss-tools"); }
        catch (InvalidOperationException e) { return "The local certificates could not be added to the browsers: " + e.Message; }
        finally { File.Delete(file); }
    }

    private static Task CertUtilAsync(params string[] arguments) => CertUtilAsync(ignoreErrors: false, arguments);

    private static async Task CertUtilAsync(bool ignoreErrors, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("certutil", arguments) { RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true })!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await output;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 && !ignoreErrors) throw new InvalidOperationException(error.Trim());
    }
}
