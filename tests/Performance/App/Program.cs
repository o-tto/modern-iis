// The same small app for every web server in the comparison.
var builder = WebApplication.CreateBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning); // otherwise the console is measured
var app = builder.Build();
var page = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<p>An ordinary page of about 50 kB.</p>\n", 1280)));
app.MapGet("/", () => "Hello");
app.MapGet("/page", () => Results.Bytes(page, "text/html"));
app.Run();
