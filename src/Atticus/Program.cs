using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

// Serves the files in the current folder. Runs in a pool like any app, so a static site has the same isolation.
// The empty builder is deliberate: an appsettings.json in the site's folder is content, not configuration.

var folder = Directory.GetCurrentDirectory();
var port = new Uri(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? throw new InvalidOperationException("Atticus is started by Karen.")).Port;
var singlePage = Environment.GetEnvironmentVariable("ATTICUS_SINGLE_PAGE") == "1";

var builder = WebApplication.CreateEmptyBuilder(new() { ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseKestrelCore().ConfigureKestrel(k => { k.AddServerHeader = false; k.Listen(IPAddress.Loopback, port); });
builder.Logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
// Safe here, although it is off by default for https: these files hold no secrets of the visitor.
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

await using var app = builder.Build();
using var files = new PhysicalFileProvider(folder); // leaves out hidden files and names that start with a dot
var types = new FileExtensionContentTypeProvider { Mappings = { [".mjs"] = "text/javascript", [".avif"] = "image/avif" } };

app.UseResponseCompression();
app.Use(async (context, next) =>
{
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = "GET, HEAD";
        return;
    }
    // Known to IIS users as "request filtering": settings files are never sent to visitors.
    var name = Path.GetFileName(context.Request.Path.Value ?? "");
    if (name.EndsWith(".config", StringComparison.OrdinalIgnoreCase) || name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(context);
});
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
var options = new StaticFileOptions
{
    FileProvider = files, ContentTypeProvider = types,
    // Browsers ask again before using their copy, so a new version shows up at once. Unchanged files are not sent twice.
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
};
app.UseStaticFiles(options);
app.Run(async context =>
{
    var path = context.Request.Path.Value ?? "/";
    if (singlePage && !Path.HasExtension(path) && files.GetFileInfo("index.html") is { Exists: true } index)
    {
        context.Response.ContentType = "text/html";
        context.Response.Headers.CacheControl = "no-cache";
        if (!HttpMethods.IsHead(context.Request.Method)) await context.Response.SendFileAsync(index);
        return;
    }
    if (files.GetFileInfo(path).Exists) Console.Error.WriteLine($"{path} was not sent, because its file type is unknown.");
    context.Response.StatusCode = StatusCodes.Status404NotFound;
    context.Response.ContentType = "text/html; charset=utf-8";
    if (!HttpMethods.IsHead(context.Request.Method))
        await context.Response.WriteAsync("<!DOCTYPE html>\n<html><head><title>Not Found</title></head>\n<body><h2>Not Found</h2><hr><p>HTTP Error 404. The requested file does not exist.</p></body></html>");
});
Console.WriteLine($"Serving the files in {folder}.");
app.Run();
