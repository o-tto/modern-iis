// A small app that can misbehave on request.
if (Environment.GetEnvironmentVariable("CRASH_AT_START") == "1")
{
    Console.Error.WriteLine("Hank forgot his manuscript.");
    return 7;
}

if (args is ["work", var seconds])
{
    // What a program such as ffprobe does: keep one core busy, with some memory. In processor time, because on a busy computer that takes longer.
    var memory = new byte[60_000_000];
    Array.Fill(memory, (byte)1);
    while (Environment.CpuUsage.TotalTime.TotalSeconds < double.Parse(seconds)) for (var i = 0; i < 1_000_000; i++) memory[i]++;
    return memory[0] == 0 ? 1 : 0;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDataProtection();
var app = builder.Build();
app.MapGet("/", (HttpContext c) => $"Hello from process {Environment.ProcessId}. You asked for {c.Request.Scheme}://{c.Request.Host}{c.Request.Path} from {c.Connection.RemoteIpAddress}.");
app.MapGet("/pid", () => Environment.ProcessId);
app.MapGet("/user", () => Environment.UserName);
// For build/check.sh: what this app may do on the machine.
app.MapGet("/read", (string path) => { try { return Directory.Exists(path) ? $"yes: {Directory.GetFileSystemEntries(path).Length}" : $"yes: {File.ReadAllBytes(path).Length}"; } catch (Exception e) { return "no: " + e.GetType().Name; } });
app.MapGet("/write", (string path) => { try { File.WriteAllText(path, "written"); return "yes"; } catch (Exception e) { return "no: " + e.GetType().Name; } });
app.MapGet("/works", async () =>
{
    // What ordinary apps do: temporary files, keys for login cookies, certificates and https to others.
    File.Delete(Path.GetTempFileName());
    var protector = app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("check");
    _ = Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Unprotect(protector, Microsoft.AspNetCore.DataProtection.DataProtectionCommonExtensions.Protect(protector, "x"));
    using var http = new HttpClient();
    return $"yes: {(int)(await http.GetAsync("https://github.com/")).StatusCode}";
});
app.MapGet("/pipe", async (string name) =>
{
    try { using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut); await pipe.ConnectAsync(2000); return "yes"; }
    catch (Exception e) { return "no: " + e.GetType().Name; }
});
app.MapGet("/home", () => Environment.GetEnvironmentVariable("HOME"));
app.MapGet("/env/{name}", (string name) => Environment.GetEnvironmentVariable(name) ?? "(not set)");
app.MapGet("/seen", (HttpContext c) => new { Host = c.Request.Host.Value, Client = c.Connection.RemoteIpAddress?.ToString(), c.Request.Scheme });
app.MapGet("/slow/{ms:int}", async (int ms) => { await Task.Delay(ms); return "done"; });
app.MapGet("/live", async (HttpContext c) =>
{
    // What a camera sends: a new picture again and again, until the visitor leaves.
    c.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
    try { while (true) { await c.Response.WriteAsync("--frame\r\n\r\npicture\r\n", c.RequestAborted); await c.Response.Body.FlushAsync(c.RequestAborted); await Task.Delay(50, c.RequestAborted); } }
    catch (OperationCanceledException) { }
});
app.MapPost("/size", async (HttpContext c) => { long n = 0; var b = new byte[65536]; int r; while ((r = await c.Request.Body.ReadAsync(b)) > 0) n += r; return n; });
System.Diagnostics.Process Work(double seconds) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ModernIIS.SampleApp" + (OperatingSystem.IsWindows() ? ".exe" : "")), ["work", seconds.ToString()]) { CreateNoWindow = true })!;
app.MapGet("/work", (int count, double seconds) => { for (var i = 0; i < count; i++) Work(seconds).Dispose(); return "started"; });
app.MapGet("/work-and-wait", async (double seconds) => { using var work = Work(seconds); await work.WaitForExitAsync(); return "done"; });
app.MapGet("/crash", () => Environment.FailFast("Self-destruct requested."));
app.UseWebSockets();
app.Map("/ws", async (HttpContext c) =>
{
    using var socket = await c.WebSockets.AcceptWebSocketAsync();
    var buffer = new byte[1024];
    var got = await socket.ReceiveAsync(buffer, default);
    await socket.SendAsync(buffer.AsMemory(0, got.Count), got.MessageType, true, default);
    await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, default);
});
app.Run();
return 0;
