using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModernIIS.Becca;
using ModernIIS.Karen;

if (SshQuestions.Answer(args) is { } answered) return answered;

// The background service is started with "--service" and the user who may manage it.
var manager = args is ["--service", var user] ? user : null;
var locations = manager is null ? Locations.ForServer() : Locations.ForService();
if (args is ["--install", var installer, var userData])
{
    try { await Installation.PrepareAsync(installer, userData); return 0; }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; } // the setup shows this
}
if (args is ["--stop"])
{
    using var client = new ControlClient(locations.ControlEndpoint);
    try { await client.ShutdownAsync(); Console.WriteLine("Modern IIS is stopped."); return 0; }
    catch (ControlException e) when (e.InnerException is not null and not TimeoutException) { return 0; } // it was not running
    catch (ControlException e) { Console.Error.WriteLine(e.Message); return 1; }
}
// What the manager on another computer starts over SSH. The rights are those of the user who signed in.
if (args is ["--relay"]) return await Relay.RunAsync(Locations.ForClient().ControlEndpoint);
if (args is ["--access" or "--give-access", var folder, var account])
{
    try
    {
        if (!Directory.Exists(folder)) { Console.WriteLine("missing"); return 0; }
        if (args[0] == "--give-access") InstalledService.GiveAccess(folder, account);
        var access = InstalledService.HasAccess(folder, account);
        if (access) InstalledService.KeepOtherSitesOut(folder, account);
        Console.WriteLine(access ? "yes" : "no");
        return 0;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); return 1; }
}
FileStream singleInstance;
ConfigStore store;
Accounts accounts;
try
{
    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(locations.Data);
    else Directory.CreateDirectory(locations.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    try { singleInstance = new FileStream(Path.Combine(locations.Data, "karen.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
    catch (IOException) { throw new InvalidOperationException($"Modern IIS is already running with {locations.Data}."); }
    if (ConfigBackup.Make(locations, Release.Own) is { } backup) Console.WriteLine($"Kept a copy of the settings in {backup}.");
    store = new ConfigStore(locations.ConfigFile);
    accounts = Accounts.Prepare();
}
catch (Exception e) when (e is InvalidOperationException or ConfigException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    // When the manager started this process, nobody sees the console.
    try { File.WriteAllText(Path.Combine(locations.Data, Locations.StartProblem), e.Message); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
    return 1;
}
File.Delete(Path.Combine(locations.Data, Locations.StartProblem));
// The data of the service is closed to the sites, so there it is next to the program.
ProgramNames.Prepare(Path.Combine(manager is null ? locations.Data : AppContext.BaseDirectory, "workers"));

using (singleInstance)
{
    var builder = WebApplication.CreateEmptyBuilder(new() { ContentRootPath = AppContext.BaseDirectory });
    ControlApi.Listen(builder.WebHost, locations.ControlEndpoint, manager);
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
    builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
    builder.Services.AddSystemd().AddWindowsService(o => o.ServiceName = "ModernIIS").AddRoutingCore();
    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMinutes(2)); // pools have their own limits
    builder.Services.ConfigureHttpJsonOptions(o =>
    {
        o.SerializerOptions.UnmappedMemberHandling = ConfigStore.Json.UnmappedMemberHandling;
        o.SerializerOptions.RespectNullableAnnotations = true;
        foreach (var converter in ConfigStore.Json.Converters) o.SerializerOptions.Converters.Add(converter);
    });
    builder.Services.AddSingleton(locations).AddSingleton(store).AddSingleton(accounts).AddSingleton<EventLog>().AddSingleton<Supervisor>();
    builder.Services.AddHostedService(s => s.GetRequiredService<Supervisor>());

    var app = builder.Build();
    app.UseRouting();
    ControlApi.Map(app, app.Services.GetRequiredService<Supervisor>(), app.Lifetime.StopApplication);
    await app.StartAsync();
    ControlApi.Open(locations.ControlEndpoint, accounts, manager);
    await app.WaitForShutdownAsync();
}
return 0;
