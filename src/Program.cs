using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LeagueAway;

static class Program
{
    const string Cookie = "lot";

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, "LeagueAway-" + (Environment.GetEnvironmentVariable("LOT_DATA") is { } test ? "test-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(test))[^40..] : "main"), out var first);
        if (!first) { MessageBox.Show("League Away zaten açık. Saatin yanındaki simgelere bak.", "League Away"); return; }

        var store = new Store();
        var hub = new Hub(store);
        using var stop = new CancellationTokenSource();

        WebApplication? app = null;
        int port = store.Port;
        for (; port < store.Port + 10; port++)
        {
            var candidate = Build(store, hub, port);
            try { candidate.StartAsync().GetAwaiter().GetResult(); app = candidate; break; }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { ((IDisposable)candidate).Dispose(); } // dolu ya da Windows'un ayırdığı port
        }
        if (app is null) { MessageBox.Show($"{store.Port}-{port - 1} arası portların hepsi dolu.", "League Away"); return; }

        var loop = Task.Run(() => hub.Run(stop.Token));
        Application.Run(new MainForm(store, hub, port));
        stop.Cancel();
        hub.DropPhones();
        Task.WaitAll([loop, app.StopAsync(TimeSpan.FromSeconds(2))], 4000);
    }

    static WebApplication Build(Store store, Hub hub, int port)
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => { if (Environment.GetEnvironmentVariable("LOT_LOCAL") == "1") k.ListenLocalhost(port); else k.ListenAnyIP(port); k.Limits.MaxRequestBodySize = 64 * 1024; k.AddServerHeader = false; });
        var app = b.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

        void Remember(HttpContext c) => c.Response.Cookies.Append(Cookie, store.Token, new CookieOptions
        { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(365), Path = "/" });
        bool Authed(HttpContext c) => Same(c.Request.Cookies[Cookie], store.Token);

        app.Use(async (c, next) =>
        {
            // Telefon her zaman IP ile bağlanır. Alan adıyla gelen istek, adını bu bilgisayara çeviren bir sitedir (DNS rebinding).
            var host = c.Request.Host.Host;
            if (host.Length > 0 && host != "localhost" && !System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _)) { c.Response.StatusCode = 403; return; }
            // Eski Safari sürümleri 'self' içine ws adresini katmıyor; o yüzden yalnızca kendi adresimiz ayrıca yazılı.
            var self = c.Request.Host.Port is { } at ? $"{host}:{at}" : host;
            c.Response.Headers.ContentSecurityPolicy = $"default-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self' ws://{self}; frame-ancestors 'none'";
            c.Response.Headers["Referrer-Policy"] = "no-referrer";
            c.Response.Headers.XContentTypeOptions = "nosniff";
            // Başka bir sitenin telefon tarayıcısı üzerinden komut göndermesini engelle.
            var origin = c.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && origin != "http://" + c.Request.Host) { c.Response.StatusCode = 403; return; }
            var p = c.Request.Path;
            bool open = p == "/api/pair" || p == "/api/code" || p == "/api/hello" || !(p.StartsWithSegments("/api") || p.StartsWithSegments("/img") || p.StartsWithSegments("/ws")); // "/ws/" da aynı kapı
            if (!open && !Authed(c)) { c.Response.StatusCode = 401; return; }
            await next();
        });

        app.MapPost("/api/pair", async (HttpContext c) =>
        {
            var body = await Body(c);
            if (!Same(body?["token"]?.ToString(), store.Token)) { await Task.Delay(500); return Results.StatusCode(401); }
            Remember(c);
            return Results.NoContent();
        });
        // Telefon uygulaması ağı tararken programı buradan tanır.
        app.MapGet("/api/hello", () => Results.Json(new { app = "league-away" }));
        app.MapPost("/api/code", async (HttpContext c) =>
        {
            var body = await Body(c);
            if (!await store.TryCode(body?["code"]?.ToString())) return Results.StatusCode(401);
            Remember(c);
            return Results.Json(new { token = store.Token });
        });
        app.MapGet("/api/alert", async (string? known, HttpContext c) => Results.Json(new { state = await hub.Alert(known, c.RequestAborted) }));
        app.MapGet("/api/static", () => Json(new JsonObject { ["data"] = hub.Static?.DeepClone(), ["presets"] = store.Presets() }));
        app.MapPost("/api/do/{name}", async (string name, HttpContext c) =>
        {
            try { return Json(await hub.Command(name, await Body(c) ?? new JsonObject())); }
            catch (LcuException e) { return Results.Json(new { error = Friendly(e), status = e.Status }, statusCode: e.Status is >= 400 and < 600 && e.Status != 401 ? e.Status : 502); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return Results.Json(new { error = "LoL istemcisi yanıt vermiyor.", status = 502 }, statusCode: 502); }
            catch (Exception e) when (e is InvalidOperationException or FormatException) { return Results.Json(new { error = "Geçersiz istek.", status = 400 }, statusCode: 400); }
        });
        app.MapGet("/img", async (string p, string? alt, HttpContext c) =>
        {
            if ((await hub.Image(p) ?? (alt is null ? null : await hub.Image(alt))) is not { } img) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.Bytes(img.data, img.type);
        });
        app.Map("/ws", async (HttpContext c) =>
        {
            if (!c.WebSockets.IsWebSocketRequest) { c.Response.StatusCode = 400; return; }
            using var ws = await c.WebSockets.AcceptWebSocketAsync();
            await hub.ServePhone(ws, c.RequestAborted);
        });

        foreach (var (url, file, type) in new[]
        {
            ("/", "index.html", "text/html; charset=utf-8"), ("/app.js", "app.js", "text/javascript; charset=utf-8"),
            ("/style.css", "style.css", "text/css; charset=utf-8"), ("/icon.png", "icon.png", "image/png"), ("/bg.jpg", "bg.jpg", "image/jpeg")
        })
        {
            var bytes = Resource(file);
            app.MapGet(url, (HttpContext c) => { c.Response.Headers.CacheControl = "no-cache"; return Results.Bytes(bytes, type); });
        }
        // LoL'ün rol sembolleri ve profil çerçeveleri (exe'ye gömülü).
        app.MapGet("/lol/{name}", (string name, HttpContext c) =>
        {
            if (!name.All(x => char.IsAsciiLetterLower(x) || char.IsAsciiDigit(x) || x is '-' or '.') || !name.EndsWith(".png") || !HasResource(name)) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.Bytes(Resource(name), "image/png");
        });
        return app;
    }

    static bool HasResource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceInfo("web/" + name) is not null;

    static string Friendly(LcuException e) => e.Message switch
    {
        var m when m.Contains("GATEKEEPER", StringComparison.OrdinalIgnoreCase) => "Bu sıraya şu an giremiyorsun (LoL kısıtlaması).",
        var m => m
    };

    public static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("web/" + name) ?? throw new FileNotFoundException(name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static IResult Json(JsonNode? n) => Results.Text(n?.ToJsonString() ?? "null", "application/json");

    static async Task<JsonObject?> Body(HttpContext c)
    {
        try { return await JsonNode.ParseAsync(c.Request.Body) as JsonObject; } catch (JsonException) { return null; }
    }

    static bool Same(string? a, string b) =>
        a is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
