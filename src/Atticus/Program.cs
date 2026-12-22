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
var startPage = Environment.GetEnvironmentVariable("ATTICUS_START_PAGE") is { Length: > 0 } start ? start : "index.html";
var browse = Environment.GetEnvironmentVariable("ATTICUS_BROWSE") == "1";
var singlePage = Environment.GetEnvironmentVariable("ATTICUS_SINGLE_PAGE") == "1";

var builder = WebApplication.CreateEmptyBuilder(new() { ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseKestrelCore().ConfigureKestrel(k => { k.AddServerHeader = false; k.Listen(IPAddress.Loopback, port); });
builder.Logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
// Safe here, although it is off by default for https: these files hold no secrets of the visitor.
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

await using var app = builder.Build();
using var files = new PhysicalFileProvider(folder); // leaves out hidden files and names that start with a dot
var types = new FileExtensionContentTypeProvider { Mappings = { [".mjs"] = "text/javascript", [".avif"] = "image/avif" } };

if (Environment.GetEnvironmentVariable("ATTICUS_TYPES") is { Length: > 0 } more)
    foreach (var (extension, type) in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(more)!) types.Mappings[extension] = type;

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
    if (IsPrivate(name))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(context);
});
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files, DefaultFileNames = [startPage] });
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
    if (singlePage && !Path.HasExtension(path) && files.GetFileInfo(startPage) is { Exists: true } index)
    {
        context.Response.ContentType = "text/html";
        context.Response.Headers.CacheControl = "no-cache";
        if (!HttpMethods.IsHead(context.Request.Method)) await context.Response.SendFileAsync(index);
        return;
    }
    if (browse && files.GetDirectoryContents(path) is { Exists: true } list)
    {
        // Without the last slash, the links on the page would lead one folder too high.
        if (!path.EndsWith('/')) { context.Response.Redirect(new PathString(path + "/").ToUriComponent()); return; }
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.WriteAsync(Listing(path, list));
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

static string Listing(string path, IDirectoryContents list)
{
    var html = new System.Text.StringBuilder();
    var title = WebUtility.HtmlEncode(path);
    html.Append($"<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>{title}</title></head><body><h2>{title}</h2><hr><table cellpadding=\"4\">");
    if (path != "/") html.Append("<tr><td><a href=\"../\">[To Parent Directory]</a></td></tr>");
    foreach (var item in list.Where(i => !IsPrivate(i.Name)).OrderByDescending(i => i.IsDirectory).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        html.Append($"<tr><td><a href=\"./{Uri.EscapeDataString(item.Name)}{(item.IsDirectory ? "/" : "")}\">{WebUtility.HtmlEncode(item.Name)}</a></td><td>{item.LastModified.LocalDateTime:yyyy-MM-dd HH:mm}</td><td align=\"right\">{(item.IsDirectory ? "&lt;dir&gt;" : item.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))}</td></tr>");
    return html.Append("</table><hr></body></html>").ToString();
}

static bool IsPrivate(string name) => name.EndsWith(".config", StringComparison.OrdinalIgnoreCase) || name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase);
