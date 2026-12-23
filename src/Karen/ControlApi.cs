using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>What the GUI talks to. Only reachable on this machine, and only by administrators the user who started Karen, or the user who installed her as a service.</summary>
internal static class ControlApi
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static void Listen(IWebHostBuilder host, string endpoint, string? manager)
    {
        host.UseKestrelCore();
        if (OperatingSystem.IsWindows())
        {
            var security = AdministratorsOnly(manager);
            host.UseNamedPipes(options =>
            {
                options.CurrentUserOnly = false;
                options.PipeSecurity = security;
            });
            host.ConfigureKestrel(k => k.ListenNamedPipe(endpoint));
            return;
        }
        var directory = Path.GetDirectoryName(endpoint)!;
        Directory.CreateDirectory(directory, OwnerOnly);
        File.SetUnixFileMode(directory, OwnerOnly); // closed until the socket has its final rights
        File.Delete(endpoint);
        host.ConfigureKestrel(k => k.ListenUnixSocket(endpoint));
    }

    [SupportedOSPlatform("windows")]
    private static PipeSecurity AdministratorsOnly(string? manager)
    {
        var security = new PipeSecurity();
        foreach (var identity in new IdentityReference[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new PipeAccessRule(identity, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (manager is not null) security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(manager), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }

    public static void Open(string endpoint, Accounts accounts, string? manager)
    {
        if (OperatingSystem.IsWindows()) return;
        var rights = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (accounts.AdminGid is { } gid) { Accounts.GiveTo(endpoint, manager is null ? null : uint.Parse(manager), gid); rights |= UnixFileMode.GroupRead | UnixFileMode.GroupWrite; }
        File.SetUnixFileMode(endpoint, rights);
        if (accounts.AdminGid is not null) File.SetUnixFileMode(Path.GetDirectoryName(endpoint)!, OwnerOnly | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    public static void Map(WebApplication app, Supervisor supervisor, Action stop)
    {
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (Exception e) when (!context.Response.HasStarted && e is ConfigException or BadHttpRequestException or JsonException or IOException or UnauthorizedAccessException)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new ApiError(e.Message));
            }
        });
        app.Use(async (context, next) =>
        {
            // Stopping is allowed, because an update has to stop the version before it.
            if (!HttpMethods.IsGet(context.Request.Method) && context.Request.Path != "/shutdown" && context.Request.Headers[ControlClient.VersionHeader] != Release.Own.ToString())
                throw new ConfigException($"This manager is from another version than the server ({Release.Own}), so nothing was changed. Close it and open Modern IIS Manager again.");
            await next(context);
        });
        app.MapGet("/state", supervisor.Describe);
        app.MapPost("/sites", (NewSite site) => supervisor.AddSiteAsync(site));
        app.MapPut("/sites/{id:int}", (int id, SiteConfig site) => supervisor.UpdateSiteAsync(id, site));
        app.MapDelete("/sites/{id:int}", (int id) => supervisor.RemoveSiteAsync(id));
        app.MapPost("/sites/{id:int}/deploy", (int id) => supervisor.Deploy(id));
        app.MapGet("/sites/{id:int}/deployments", (int id) => supervisor.Deployments(id));
        app.MapPost("/sites/{id:int}/deployments/{version}/restore", (int id, string version) => supervisor.RestoreDeployment(id, version));
        app.MapGet("/sites/{id:int}/deployments/{version}/log", (int id, string version) => supervisor.DeploymentLog(id, version));
        app.MapGet("/sites/{id:int}/requests", (int id) => supervisor.Requests(id));
        app.MapGet("/sites/{id:int}/pages", (int id) => supervisor.Pages(id));
        app.MapGet("/pools/{name}/errors", (string name) => supervisor.Errors(name));
        app.MapGet("/pools/{name}/load", (string name) => supervisor.Load(name));
        app.MapPost("/sites/{id:int}/copy", (int id, SiteCopy copy) => supervisor.CopySiteAsync(id, copy));
        app.MapPost("/sites/{id:int}/swap", (int id) => supervisor.SwapTestAsync(id));
        app.MapGet("/sites/{id:int}/check", (int id) => supervisor.CheckSiteAsync(id));
        app.MapGet("/sites/{id:int}/answer", (int id) => supervisor.AnswerOfAsync(id));
        app.MapGet("/sites/{id:int}/security", (int id) => supervisor.CheckSecurityAsync(id));
        app.MapPost("/check", (NewSite site) => supervisor.CheckNewAsync(site));
        app.MapPost("/sites/{id:int}/firewall", (int id) => supervisor.OpenFirewallAsync(id));
        app.MapPost("/sites/{id:int}/share", (int id) => supervisor.Share(id));
        app.MapDelete("/sites/{id:int}/share", (int id) => supervisor.StopSharing(id));
        app.MapPut("/settings", (ServerSettings settings) => supervisor.UpdateSettingsAsync(settings));
        app.MapPut("/tasks", (TaskConfig[] tasks) => supervisor.UpdateTasksAsync(tasks));
        app.MapPost("/tasks/{name}/run", (string name) => supervisor.RunTask(name));
        app.MapPost("/notifications/test", supervisor.TestNotificationAsync);
        app.MapPost("/backup", async (HttpContext context, SecretValue password) =>
        {
            context.Response.ContentType = "application/octet-stream";
            await supervisor.BackupAsync(password.Value, context.Response.Body, context.RequestAborted);
        });
        app.MapPost("/backup/restore", async (HttpContext context) =>
        {
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = null;
            await supervisor.RestoreBackupAsync(Uri.UnescapeDataString(context.Request.Headers["ModernIIS-Password"].ToString()), context.Request.Body, context.RequestAborted);
        });
        app.MapPut("/secrets/{name}", (string name, SecretValue secret) => supervisor.SetSecretAsync(name, secret.Value));
        app.MapPut("/github-token", (GitHubToken token) => supervisor.SetGitHubToken(token.Token));
        app.MapPut("/trusted-proxies", (string[] addresses) => supervisor.UpdateTrustedProxiesAsync(addresses));
        app.MapGet("/statistics/{site:int}/{period}", (int site, StatisticsPeriod period) => supervisor.Statistics(site, period));
        app.MapGet("/overview/{period}", (StatisticsPeriod period) => supervisor.Overview(period));
        app.MapPost("/shutdown", (HttpContext context) =>
        {
            context.Response.OnCompleted(() => { stop(); return Task.CompletedTask; });
            return Results.Json(Environment.ProcessId);
        });
        app.MapPost("/sites/{id:int}/{action}", (int id, string action) => supervisor.SiteActionAsync(id, action));
        app.MapPut("/pools/{name}", (string name, PoolConfig pool) => supervisor.UpdatePoolAsync(name, pool));
        app.MapPost("/accounts", ([Microsoft.AspNetCore.Mvc.FromBody] string pool) => Results.Json(supervisor.AccountFor(pool)));
        app.MapPost("/pools/{name}/{action}", (string name, string action) => supervisor.PoolActionAsync(name, action));
        app.MapPost("/certificates", async (NewCertificate certificate) => Results.Json(await supervisor.AddCertificateAsync(certificate)));
        app.MapPost("/certificates/import", async (ImportedFile file) => Results.Json(await supervisor.ImportCertificateAsync(file)));
        app.MapDelete("/certificates/{name}", (string name) => supervisor.RemoveCertificateAsync(name));
        app.MapPost("/certificates/{name}/renew", (string name) => supervisor.RenewCertificate(name));
        app.MapPut("/letsencrypt", (LetsEncryptConfig settings) => supervisor.UpdateLetsEncryptAsync(settings));
        app.MapGet("/authority", () => Results.Json(supervisor.AuthorityPem));
        app.MapGet("/history", supervisor.History);
        app.MapPost("/history/{id}/restore", (string id) => supervisor.RestoreAsync(id));
        app.MapPost("/reload", supervisor.ReloadAsync);
        app.MapGet("/pools/{name}/output", (string name) => supervisor.Output(name));
    }
}
