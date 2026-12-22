// A small app that can misbehave on request.
if (Environment.GetEnvironmentVariable("CRASH_AT_START") == "1")
{
    Console.Error.WriteLine("Hank forgot his manuscript.");
    return 7;
}

var app = WebApplication.CreateBuilder(args).Build();
app.MapGet("/", (HttpContext c) => $"Hello from process {Environment.ProcessId}. You asked for {c.Request.Scheme}://{c.Request.Host}{c.Request.Path} from {c.Connection.RemoteIpAddress}.");
app.MapGet("/pid", () => Environment.ProcessId);
app.MapGet("/user", () => Environment.UserName);
app.MapGet("/home", () => Environment.GetEnvironmentVariable("HOME"));
app.MapGet("/env/{name}", (string name) => Environment.GetEnvironmentVariable(name) ?? "(not set)");
app.MapGet("/seen", (HttpContext c) => new { Host = c.Request.Host.Value, Client = c.Connection.RemoteIpAddress?.ToString(), c.Request.Scheme });
app.MapGet("/slow/{ms:int}", async (int ms) => { await Task.Delay(ms); return "done"; });
app.MapPost("/size", async (HttpContext c) => { long n = 0; var b = new byte[65536]; int r; while ((r = await c.Request.Body.ReadAsync(b)) > 0) n += r; return n; });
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
