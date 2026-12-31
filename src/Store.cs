using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeagueAway;

/// <summary>Ayarlar, şampiyon rün kayıtları ve önbellek (%APPDATA%\LeagueAway).</summary>
public sealed class Store
{
    readonly object _gate = new();
    public string Dir { get; }
    public int Port { get; private set; } = 8777;
    public string Token { get; private set; } = "";
    public bool AutoAccept { get; private set; }
    JsonArray _presets = new();
    readonly SemaphoreSlim _codeGate = new(1, 1);
    const int MaxPresets = 1000;
    int _wrong, _tries;      // _tries: son doğru koddan bu yana toplam yanlış
    long _closedUntil;       // bu ana kadar kod kabul edilmez
    /// <summary>Telefona girilen 6 haneli geçici kod. Karşılığında uzun ve kalıcı anahtar verilir.</summary>
    public string Code { get; private set; } = MakeCode();

    static string MakeCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    /// <summary>Denemeler sıraya girer, yanlışta bekletir ve 5 yanlışta kod değişir, 50 yanlışta kodla eşleşme
    /// 10 dakika kapanır; kaba kuvvetle bulunamasın. QR ve eşleşmiş telefonlar etkilenmez.</summary>
    public async Task<bool> TryCode(string? code)
    {
        await _codeGate.WaitAsync();
        try
        {
            if (Environment.TickCount64 < _closedUntil) { await Task.Delay(700); return false; }
            if (code is { } c && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(c), Encoding.UTF8.GetBytes(Code)))
            { _wrong = 0; _tries = 0; return true; }
            if (++_wrong >= 5) { _wrong = 0; Code = MakeCode(); }
            if (++_tries >= 50) { _tries = 0; _closedUntil = Environment.TickCount64 + 10 * 60_000; }
            await Task.Delay(700);
            return false;
        }
        finally { _codeGate.Release(); }
    }

    public Store()
    {
        Dir = Environment.GetEnvironmentVariable("LOT_DATA")
              ?? Home(Environment.GetEnvironmentVariable("LOT_ROOT") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Directory.CreateDirectory(Dir);
        if (Read("settings.json") is JsonObject s)
        {
            Port = s["port"]?.GetValue<int>() ?? Port;
            Token = s["token"]?.GetValue<string>() ?? "";
            AutoAccept = s["autoAccept"]?.GetValue<bool>() ?? false;
        }
        if (Token.Length < 20) NewToken();
        if (Read("presets.json") is JsonArray p) _presets = p;
    }

    /// <summary>Ayar klasörü. Programın eski adıyla açılmış klasör varsa bir kez yeni ada taşınır.</summary>
    static string Home(string root)
    {
        string dir = Path.Combine(root, "LeagueAway"), old = Path.Combine(root, "LoLOnToilet");
        if (Directory.Exists(dir) || !Directory.Exists(old)) return dir;
        try { Directory.Move(old, dir); return dir; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return old; } // eski program hâlâ açık
    }

    public void NewToken()
    {
        Code = MakeCode();
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _wrong = _tries = 0; _closedUntil = 0; // yenilenince hemen kullanılabilsin
        Save();
    }

    void Save() => Write("settings.json", new JsonObject { ["port"] = Port, ["token"] = Token, ["autoAccept"] = AutoAccept });

    public void SetAuto(bool on) { lock (_gate) { AutoAccept = on; Save(); } }

    public JsonNode Presets() { lock (_gate) return _presets.DeepClone(); }

    public void SavePreset(JsonObject preset)
    {
        lock (_gate)
        {
            string? id = preset["id"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
            if (string.IsNullOrEmpty(id) || !IsPresetId(id) && !Has(id)) preset["id"] = id = Guid.NewGuid().ToString("N")[..10];
            // Dosya sınırsız büyümesin; var olan bir kaydı güncellemek her zaman serbest, eskiler silinmez.
            if (_presets.Count >= MaxPresets && !Has(id)) throw new LcuException(409, "Rün kaydı sınırı doldu, önce birini sil.");
            RemoveLocked(id);
            _presets.Add(preset.DeepClone());
            Write("presets.json", _presets);
        }
    }

    bool Has(string id) => _presets.Any(p => p?["id"]?.GetValue<string>() == id);

    // Telefondan gelen yeni kimlik yalnızca bizim ürettiğimiz biçimde olabilir.
    static bool IsPresetId(string id) => id.Length is > 0 and <= 32 && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    public void DeletePreset(string id)
    {
        lock (_gate) { RemoveLocked(id); Write("presets.json", _presets); }
    }

    void RemoveLocked(string id)
    {
        for (int i = _presets.Count - 1; i >= 0; i--)
            if (_presets[i]?["id"]?.GetValue<string>() == id) _presets.RemoveAt(i);
    }

    public JsonNode? Read(string name)
    {
        var path = Path.Combine(Dir, name);
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null; }
        catch (JsonException)
        {
            // Bozuk dosyayı ezmeden kenara al.
            File.Move(path, path + ".bozuk", true);
            return null;
        }
    }

    public void Write(string name, JsonNode node)
    {
        var path = Path.Combine(Dir, name);
        File.WriteAllText(path + ".tmp", node.ToJsonString());
        File.Move(path + ".tmp", path, true);
    }
}
