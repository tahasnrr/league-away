using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeagueAway;

public sealed class LcuException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>LoL istemcisinin bilgisayardaki yerel API'si. Oyunun belleğine dokunmaz, yalnızca 127.0.0.1 ile konuşur.</summary>
public sealed class Lcu : IDisposable
{
    readonly HttpClient _http;
    readonly string _auth;
    readonly int _port;
    public string LockText { get; }
    public string Folder { get; }

    static readonly string[] Events =
    [
        "lol-gameflow_v1_gameflow-phase", "lol-champ-select_v1_session", "lol-matchmaking_v1_ready-check",
        "lol-lobby_v2_lobby", "lol-lobby_v2_received-invitations", "lol-chat_v1_conversations", "lol-perks_v1_pages", "lol-perks_v1_currentpage",
        "lol-lobby-team-builder_champ-select_v1_subset-champion-list"
    ];

    Lcu(string lockText, string folder, int port, string password)
    {
        Folder = folder;
        LockText = lockText;
        _port = port;
        _auth = Convert.ToBase64String(Encoding.ASCII.GetBytes("riot:" + password));
        // İstemci kendinden imzalı sertifika kullanıyor; adres her zaman loopback olduğu için kabul ediyoruz.
        _http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
            UseProxy = false
        })
        { BaseAddress = new Uri($"https://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(8) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", _auth);
    }

    public static string? ReadLockfile() => FindLock()?.text;

    static (string text, string folder)? FindLock()
    {
        foreach (var path in LockfilePaths())
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var text = new StreamReader(fs).ReadToEnd().Trim();
                if (text.Split(':').Length == 5) return (text, Path.GetDirectoryName(path)!);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    public static Lcu? TryOpen()
    {
        if (FindLock() is not var (text, folder)) return null;
        var p = text.Split(':');
        return int.TryParse(p[2], out var port) ? new Lcu(text, folder, port, p[3]) : null;
    }

    static IEnumerable<string> LockfilePaths()
    {
        if (Environment.GetEnvironmentVariable("LOT_LOCKFILE") is { Length: > 0 } forced) { yield return forced; yield break; }
        foreach (var name in new[] { "LeagueClientUx", "LeagueClient" })
            foreach (var proc in Process.GetProcessesByName(name))
                using (proc)
                    if (ProcessPath(proc.Id) is { } exe) yield return Path.Combine(Path.GetDirectoryName(exe)!, "lockfile");
        foreach (var dir in InstallDirs()) yield return Path.Combine(dir, "lockfile");
    }

    static List<string> InstallDirs()
    {
        var dirs = new List<string>();
        try
        {
            var json = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "RiotClientInstalls.json");
            if (File.Exists(json) && JsonNode.Parse(File.ReadAllText(json))?["associated_client"] is JsonObject o)
                dirs.AddRange(o.Select(kv => kv.Key).Where(k => k.Contains("League", StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        dirs.Add(@"C:\Riot Games\League of Legends");
        return dirs;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);

    static string? ProcessPath(int pid)
    {
        var h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION: yalnızca dosya yolu */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public async Task<JsonNode?> Send(HttpMethod method, string path, JsonNode? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonNode? node = null;
        try { if (text.Length > 0) node = JsonNode.Parse(text); } catch (JsonException) { }
        if (!res.IsSuccessStatusCode)
            throw new LcuException((int)res.StatusCode, (node as JsonObject)?["message"]?.ToString() ?? res.ReasonPhrase ?? "Hata");
        return node;
    }

    public Task<JsonNode?> Get(string path) => Send(HttpMethod.Get, path);

    /// <summary>İstenen kaynak o an yoksa (404 gibi) null döner; bağlantı kopması yine fırlatılır.</summary>
    public async Task<JsonNode?> TryGet(string path)
    {
        try { return await Get(path); } catch (LcuException) { return null; }
    }

    public async Task<(byte[] data, string type)?> GetBytes(string path)
    {
        using var res = await _http.GetAsync(path);
        if (!res.IsSuccessStatusCode) return null;
        return (await res.Content.ReadAsByteArrayAsync(), res.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
    }

    /// <summary>Olayları dinler; içerik yerine sadece "bir şey değişti" sinyali verir. Kopunca döner.</summary>
    public async Task Listen(Action changed, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("wamp");
        ws.Options.SetRequestHeader("Authorization", "Basic " + _auth);
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        ws.Options.Proxy = null;
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{_port}/"), ct);
        foreach (var e in Events)
            await ws.SendAsync(Encoding.UTF8.GetBytes($"[5,\"OnJsonApiEvent_{e}\"]"), WebSocketMessageType.Text, true, ct);
        var buf = new byte[32768];
        while (ws.State == WebSocketState.Open)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) return;
            if (r.EndOfMessage) changed();
        }
    }

    public void Dispose() => _http.Dispose();
}
