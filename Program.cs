#if SCALAR
using Scalar.AspNetCore;
#endif
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Contains("--self-test")) { await Checks.Run(); return; }
if (args.Contains("--probe"))
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    Environment.ExitCode = (await http.GetAsync("http://localhost:8787/health")).IsSuccessStatusCode ? 0 : 1;
    return;
}

// Load local settings before creating either GeoService or the web host.
Settings.LoadLocalEnvironment();

if (args.Contains("--check-data"))
{
    using var test=new GeoService();
    if (!test.Ready()) throw new Exception("Database not ready");
    await Task.WhenAll(Enumerable.Range(0,20).Select(_=>test.Lookup("8.8.8.8")));
    Console.WriteLine(JsonSerializer.Serialize(test.Stats()));
    return;
}
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => { o.TimestampFormat="O"; o.UseUtcTimestamp=true; });
var local=false;
#if DEBUG
local=builder.Environment.IsDevelopment() &&
    !Settings.Get("DOTNET_RUNNING_IN_CONTAINER","false").Equals("true",StringComparison.OrdinalIgnoreCase);
if(local) builder.Services.AddHostedService<LocalUpdate>();
#endif
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 128 * 1024);
var app = builder.Build();
var token = Settings.Secret("token", "GEOIP_API_TOKEN");
if (string.IsNullOrWhiteSpace(token))
{
    throw new InvalidOperationException(
        "GEOIP_API_TOKEN is missing or empty. Check .env next to Sanctum.csproj, " +
        "the process environment, or /run/secrets/token.");
}
if (token.Length < 32)
{
    throw new InvalidOperationException("GEOIP_API_TOKEN must contain at least 32 characters.");
}

var auth = Encoding.UTF8.GetBytes("Bearer " + token);
var batchLimit = Settings.Number("BATCH_MAX_SIZE",500,2000);
using var geo = new GeoService();
app.Use(async (ctx,next) =>
{
    var path = ctx.Request.Path;
    var docs = local && (path == "/" || path.StartsWithSegments("/scalar") || path == "/openapi/v1.json");
    if (docs && (ctx.Connection.RemoteIpAddress is not {} address || !System.Net.IPAddress.IsLoopback(address)))
    {
        ctx.Response.StatusCode=404;
        return;
    }
    if (!docs && path != "/health" && !CryptographicOperations.FixedTimeEquals(
        auth, Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString())))
    {
        ctx.Response.Headers.WWWAuthenticate="Bearer";
        ctx.Response.StatusCode = 401;
        return;
    }
    ctx.Response.Headers.CacheControl = "no-store";
    try { await next(); }
    catch (BadHttpRequestException ex) { ctx.Response.StatusCode = ex.StatusCode; }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        app.Logger.LogError("Lookup failed ({Error})", ex.GetType().Name);
        ctx.Response.StatusCode = 503;
        await ctx.Response.WriteAsJsonAsync(new {error="GeoIP database unavailable"});
    }
});
app.MapGet("/health", () => { var ready=geo.Ready(); return Results.Json(new {ready},statusCode:ready ? 200 : 503); });
app.MapGet("/stats", () => geo.Stats());
app.MapGet("/lookup/{ip}", async (string ip) =>
    Address.Normalize(ip) is string key ? Results.Json(await geo.Lookup(key)) :
    Results.Json(new {error="public unicast IP required"},statusCode:400));
app.MapPost("/lookup/batch", async (Batch input) =>
{
    if (input.Ips is not {Length: >0} ips || ips.Length > batchLimit)
        return Results.Json(new {error=$"Supply 1 to {batchLimit} addresses"},statusCode:400);
    var keys=ips.Select(Address.Normalize).ToArray();
    if (keys.Contains(null)) return Results.Json(new {error="public unicast IPs required"},statusCode:400);
    var unique=keys.Distinct().ToArray();
    var rows=new object[unique.Length];
    await Parallel.ForEachAsync(Enumerable.Range(0,unique.Length),
        new ParallelOptions {MaxDegreeOfParallelism=8}, async (i,_) => rows[i]=await geo.Lookup(unique[i]!));
    return Results.Json(new {requested=ips.Length, count=rows.Length, results=rows});
});
#if DEBUG
if(local)
{
    app.MapGet("/openapi/v1.json", () => Results.File(
        Path.Combine(AppContext.BaseDirectory,"openapi.json"),"application/json"));
#if SCALAR
    app.MapScalarApiReference(options => options.WithTitle("Sanctum GeoIP").WithTheme(ScalarTheme.DeepSpace));
    app.MapGet("/", () => Results.Redirect("/scalar/v1"));
#else
    app.MapGet("/", () => Results.Redirect("/openapi/v1.json"));
#endif
}
#endif
app.Run();

record Batch(string?[]? Ips);

static class Settings
{
    public static void LoadLocalEnvironment()
    {
        // Docker Compose supplies the environment and mounted secrets directly.
        if (string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
                          "true", StringComparison.OrdinalIgnoreCase))
            return;

        // Visual Studio and VS Code may launch from bin/Debug or a different working directory.
        // Only load a file in this project's directory, never an arbitrary ancestor's .env.
        DirectoryInfo? project = new DirectoryInfo(AppContext.BaseDirectory);
        while (project != null && !File.Exists(Path.Combine(project.FullName, "Sanctum.csproj")))
            project = project.Parent;

        if (project == null)
        {
            var cwd = Directory.GetCurrentDirectory();
            if (!File.Exists(Path.Combine(cwd, "Sanctum.csproj"))) return;
            project = new DirectoryInfo(cwd);
        }

        var envFile = Path.Combine(project.FullName, ".env");
        if (File.Exists(envFile))
            DotNetEnv.Env.NoClobber().Load(envFile);

        // Make ./databases independent of the debugger's working directory.
        var dbDir = Environment.GetEnvironmentVariable("GEOIP_DB_DIR");
        if (string.IsNullOrWhiteSpace(dbDir)) dbDir = "databases";
        Environment.SetEnvironmentVariable("GEOIP_DB_DIR", Path.GetFullPath(dbDir, project.FullName));
    }

    public static string Get(string key,string fallback) => Environment.GetEnvironmentVariable(key) ?? fallback;
    public static string Secret(string file,string name) => File.Exists("/run/secrets/"+file)
        ? File.ReadAllText("/run/secrets/"+file).Trim() : Get(name,"").Trim();
    public static int Number(string key,int fallback,int max=int.MaxValue) =>
        int.TryParse(Get(key,""),out var n) && n>0 && n<=max ? n : fallback;
}