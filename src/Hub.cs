using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeagueAway;

/// <summary>İstemciyi izler, telefona giden durumu üretir ve telefondan gelen komutları uygular.</summary>
public sealed partial class Hub(Store store)
{
    public const string PagePrefix = "LoT ";
    readonly ConcurrentDictionary<Guid, Phone> _phones = new();
    readonly SemaphoreSlim _wake = new(0, 1);
    volatile Lcu? _lcu;
    string _state = """{"connected":false,"phase":"None"}""";
    JsonNode? _static = store.Read("static.json");
    int _skinsFor; JsonNode? _skins;
    readonly Dictionary<string, (long until, JsonObject who)> _people = new();

    public bool LolConnected => _lcu is not null;
    public int PhoneCount => _phones.Count;
    public string State => Volatile.Read(ref _state);
    public JsonNode? Static => _static;

    sealed class Phone(WebSocket ws)
    {
        public readonly WebSocket Ws = ws;
        public readonly SemaphoreSlim Gate = new(1, 1); // sokete tek seferde tek gönderim (yayın + pong)
        public readonly object Lock = new();            // yalnızca aşağıdaki iki alan için
        public byte[]? Next;                            // telefona gidecek en son durum (eskiler atlanır)
        public bool Sending;                            // bu telefon için bir gönderici çalışıyor mu
    }

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    // ---------- izleme döngüsü ----------

    public async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var lcu = Lcu.TryOpen();
                if (lcu is not null)
                {
                    await lcu.Get("/lol-gameflow/v1/gameflow-phase"); // hazır mı?
                    await Session(lcu, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { } // döngü ne olursa olsun yaşar (ör. önbellek dosyasını o an başka bir program tutuyor); durursa telefon donar
            _lcu = null;
            _skinsFor = 0; _skins = null;
            await Publish(Reopening ? """{"connected":false,"phase":"None","reopening":true}""" : """{"connected":false,"phase":"None"}""");
            try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    async Task Session(Lcu lcu, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listener = ListenLoop(lcu, stop.Token);
        try
        {
            _me = null; _histPhase = ""; _people.Clear(); // başka hesaba geçilmiş olabilir
            _lcu = lcu;
            while (!ct.IsCancellationRequested)
            {
                // İstemci yeniden açıldıysa port ve parola değişmiştir.
                if (Lcu.ReadLockfile() != lcu.LockText) return;
                if (!_staticFresh) await LoadStatic(lcu);
                await Publish((await BuildState(lcu)).ToJsonString());
                await _wake.WaitAsync(1500, ct);
                await Task.Delay(120, ct); // art arda gelen olayları birleştir
            }
        }
        finally
        {
            _staticFresh = false;
            stop.Cancel();
            await listener;
        }
    }

    async Task ListenLoop(Lcu lcu, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await lcu.Listen(Wake, ct); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or HttpRequestException) { }
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { }
        }
    }

    // ---------- durağan veri ----------

    bool _staticFresh;

    async Task LoadStatic(Lcu lcu)
    {
        var champs = await lcu.TryGet("/lol-game-data/assets/v1/champion-summary.json") as JsonArray;
        var spells = await lcu.TryGet("/lol-game-data/assets/v1/summoner-spells.json") as JsonArray;
        var styles = await lcu.TryGet("/lol-perks/v1/styles") as JsonArray;
        var perks = await lcu.TryGet("/lol-perks/v1/perks") as JsonArray;
        var queues = await lcu.TryGet("/lol-game-queues/v1/queues") as JsonArray;
        if (champs is null || spells is null || styles is null || perks is null || queues is null
            || champs.Count == 0 || styles.Count == 0 || perks.Count == 0) return; // istemci hâlâ yükleniyor
        var data = new JsonObject
        {
            ["champions"] = Pick(champs.Where(c => I(c, "id") > 0), "id", "name", "alias", "squarePortraitPath"),
            ["spells"] = Pick(spells, "id", "name", "iconPath", "gameModes"),
            ["styles"] = Pick(styles, "id", "name", "iconPath", "allowedSubStyles", "slots"),
            ["perks"] = Pick(perks, "id", "name", "iconPath", "shortDesc"),
            ["queues"] = Pick(queues.Where(q => S(q, "queueAvailability") == "Available" && B(q, "isVisible") && !B(q, "isCustom")
                    && S(q, "gameMode") != "TFT" && S(q, "category") == "PvP"),
                "id", "name", "description", "gameMode", "gameSelectModeGroup")
        };
        _queueNames = queues.DistinctBy(q => I(q, "id")).ToDictionary(q => I(q, "id"), q => S(q, "description") is { Length: > 0 } d ? d : S(q, "name"));
        _static = data;
        _staticFresh = true;
        store.Write("static.json", data);
        await SendAll("""{"type":"static"}""");
    }

    static JsonArray Pick(IEnumerable<JsonNode?> items, params string[] keys) =>
        new(items.Select(i => (JsonNode)Copy(i, keys)).ToArray());

    static JsonObject Copy(JsonNode? src, params string[] keys)
    {
        var o = new JsonObject();
        foreach (var k in keys) if (src?[k] is { } v) o[k] = v.DeepClone();
        return o;
    }

    static int I(JsonNode? n, string key) => n?[key] is not JsonValue v ? 0 : v.TryGetValue(out double d) ? (int)d : v.TryGetValue(out int i) ? i : 0;
    static bool B(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue(out bool b) && b;
    static string S(JsonNode? n, string key) => n?[key]?.ToString() ?? "";

    // ---------- canlı durum ----------

    /// <summary>Lobideki oyuncular: ad, resim, çerçeve ve roller. Önce ben.</summary>
    // ---------- antrenman botları (rakip takım) ----------
    JsonArray? _botIds;
    static readonly string[] BotLevels = ["RSINTRO", "RSBEGINNER", "RSINTERMEDIATE"], Lanes = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"];

    static readonly string[] Sides = ["100", "200"]; // mavi, kırmızı

    static JsonArray Bots(JsonNode? lobby) => new(Sides.SelectMany(side => (lobby?["gameConfig"]?["customTeam" + side] as JsonArray ?? []).Where(b => B(b, "isBot")).Select(b => (JsonNode)new JsonObject
    {
        ["id"] = S(b, "botUuid"), ["champion"] = I(b, "botChampionId"), ["pos"] = S(b, "botPosition"), ["level"] = Array.IndexOf(BotLevels, S(b, "botDifficulty")), ["team"] = side
    })).ToArray());

    static async Task AddBot(Lcu lcu, int champion, string pos, int level, string team)
    {
        if (champion <= 0 || !Lanes.Contains(pos) || level < 0 || level >= BotLevels.Length || !Sides.Contains(team)) throw new InvalidOperationException();
        await lcu.Send(HttpMethod.Post, "/lol-lobby/v1/lobby/custom/bots", new JsonObject
        { ["championId"] = champion, ["botDifficulty"] = BotLevels[level], ["teamId"] = team, ["position"] = pos, ["botUuid"] = "" });
    }

    /// <summary>Özel oyunda bir taraftaki oyuncular (botlar hariç).</summary>
    async Task<JsonArray> Side(Lcu lcu, JsonNode lobby, string side)
    {
        var my = S(lobby["localMember"], "puuid");
        var list = new JsonArray();
        foreach (var m in lobby["gameConfig"]?["customTeam" + side] as JsonArray ?? [])
        {
            if (m is null || B(m, "isBot")) continue;
            var p = (JsonObject)(await Person(lcu, m)).DeepClone();
            p["me"] = my.Length > 0 && S(m, "puuid") == my;
            p["leader"] = B(m, "isLeader");
            list.Add(p);
        }
        return list;
    }

    // ---------- arkadaş daveti ----------

    /// <summary>LoL istemcisi açık olan arkadaşlar. Riot Mobile'dakiler oyuna davet edilemez.</summary>
    static IEnumerable<JsonNode> Online(JsonNode? friends) => (friends as JsonArray ?? []).OfType<JsonNode>()
        .Where(f => S(f, "product") == "league_of_legends" && S(f, "availability") is "chat" or "away" or "dnd");

    static JsonArray Friends(JsonNode? friends, JsonNode lobby)
    {
        var inside = (lobby["members"] as JsonArray ?? []).Select(m => S(m, "puuid")).ToHashSet();
        var asked = new Dictionary<string, string>();
        foreach (var i in lobby["invitations"] as JsonArray ?? []) asked[S(i, "toPuuid")] = S(i, "state");
        return new JsonArray(Online(friends).Where(f => !inside.Contains(S(f, "puuid"))).Select(f =>
        {
            var game = S(f["lol"], "gameStatus");
            int busy = game is "inGame" or "championSelect" or "spectating" ? 2 : S(f, "availability") == "chat" ? 0 : 1;
            return (busy, name: S(f, "gameName"), row: new JsonObject
            {
                ["id"] = S(f, "puuid"), ["name"] = S(f, "gameName"), ["icon"] = I(f, "icon"), ["away"] = S(f, "availability") == "away", ["game"] = game,
                ["busy"] = busy == 2, ["asked"] = asked.GetValueOrDefault(S(f, "puuid"), "")
            });
        }).OrderBy(x => x.busy).ThenBy(x => x.name, StringComparer.CurrentCultureIgnoreCase).Select(x => (JsonNode)x.row).ToArray());
    }

    static async Task Invite(Lcu lcu, string id)
    {
        var f = Online(await lcu.Get("/lol-chat/v1/friends")).FirstOrDefault(x => id.Length > 0 && S(x, "puuid") == id) ?? throw new LcuException(409, "Arkadaşın çevrimdışı olmuş.");
        await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/lobby/invitations", new JsonArray(new JsonObject { ["toSummonerId"] = f["summonerId"]?.DeepClone() }));
    }

    static async Task RemoveBot(Lcu lcu, string id)
    {
        if (!Guid.TryParse(id, out _)) throw new InvalidOperationException();
        // LoL lobideki bot adını boş veriyor ama adreste boş ad kabul etmiyor; hangi adın geçtiği sonuçtan anlaşılır.
        async Task<JsonObject?> Find() => Bots(await lcu.Get("/lol-lobby/v2/lobby")).OfType<JsonObject>().FirstOrDefault(b => S(b, "id") == id);
        if (await Find() is not { } bot) return;
        foreach (var name in new[] { "bot", id, $"bot_{I(bot, "champion")}_{S(bot, "team")}" })
        {
            try { await lcu.Send(HttpMethod.Delete, $"/lol-lobby/v1/lobby/custom/bots/{name}/{id}/{S(bot, "team")}"); } catch (LcuException) { continue; }
            for (int i = 0; i < 4; i++) { if (await Find() is null) return; await Task.Delay(150); }
        }
        throw new LcuException(409, "LoL botu çıkarmadı.");
    }

    Dictionary<string, JsonObject>? _mates; // lobideki arkadaşların adı ve resmi; şampiyon seçiminde onları ayırt etmek için

    async Task<JsonArray> Party(Lcu lcu, JsonNode lobby)
    {
        var my = S(lobby["localMember"], "puuid");
        var mates = new Dictionary<string, JsonObject>();
        var list = new List<JsonObject>();
        foreach (var m in lobby["members"] as JsonArray ?? [])
        {
            if (m is null) continue;
            var p = (JsonObject)(await Person(lcu, m)).DeepClone();
            p["me"] = my.Length > 0 && S(m, "puuid") == my;
            p["leader"] = B(m, "isLeader");
            p["first"] = S(m, "firstPositionPreference");
            p["second"] = S(m, "secondPositionPreference");
            p["ready"] = Ready(m);
            list.Add(p);
            if (S(m, "puuid") is { Length: > 0 } id && !B(p, "me") && S(p, "name").Length > 0) mates[id] = new JsonObject { ["name"] = S(p, "name"), ["icon"] = I(p, "icon") };
        }
        _mates = mates;
        return new JsonArray(list.OrderByDescending(p => B(p, "me")).ToArray<JsonNode?>());
    }

    async Task<JsonObject> Person(Lcu lcu, JsonNode m)
    {
        var puuid = S(m, "puuid");
        if (_people.TryGetValue(puuid, out var known) && known.until > Environment.TickCount64) return known.who;
        var who = await lcu.TryGet("/lol-summoner/v2/summoners/puuid/" + Uri.EscapeDataString(puuid));
        var id = m["summonerId"]?.ToString() ?? "";
        var look = id.Length > 0 && id.All(char.IsAsciiDigit) ? await lcu.TryGet($"/lol-regalia/v2/summoners/{id}/regalia") : null;
        int level = Math.Max(I(who, "summonerLevel"), I(m, "summonerLevel")), icon = I(who, "profileIconId");
        var name = S(who, "gameName");
        var p = new JsonObject
        {
            ["name"] = name.Length > 0 ? name : S(m, "summonerName"),
            ["icon"] = icon > 0 ? icon : I(m, "summonerIconId"),
            ["level"] = level,
            ["frame"] = Frame(look, level)
        };
        if (_people.Count > 200) _people.Clear();
        // Çerçeve ya da resim oyunda değişirse bir dakika içinde yansısın.
        _people[puuid] = (Environment.TickCount64 + (who is null || look is null ? 10_000 : 60_000), p);
        return p;
    }

    /// <summary>Oyuncunun LoL'de seçtiği çerçeve: lig kanatları ya da seviye çerçevesi.</summary>
    static string Frame(JsonNode? look, int level)
    {
        var tier = S(look?["highestRankedEntry"], "tier").ToLowerInvariant();
        if (S(look, "crestType") == "ranked" && Tiers.Contains(tier)) return "wings-" + tier;
        int chosen = I(look, "selectedPrestigeCrest");
        int byLevel = level < 30 ? 1 : level < 50 ? 2 : Math.Min(21, 3 + (level - 50) / 25);
        return "border-" + (chosen is >= 1 and <= 21 ? chosen : byLevel);
    }
    static readonly string[] Tiers = ["iron", "bronze", "silver", "gold", "platinum", "emerald", "diamond", "master", "grandmaster", "challenger"];

    async Task<JsonObject> BuildState(Lcu lcu)
    {
        var phase = (await lcu.Get("/lol-gameflow/v1/gameflow-phase"))?.ToString() ?? "None";
        var st = new JsonObject { ["connected"] = true, ["phase"] = phase, ["auto"] = store.AutoAccept };
        if (_staticFresh) KeepHistory(lcu, phase); // kuyruk adları yüklendikten sonra
        if (phase is "GameStart" or "InProgress") { st["me"] = await Profile(lcu); st["chat"] = await ChatState(lcu); } // oyunda da son maçlara bakılabilsin, yazışılabilsin
        else if (phase is not ("ChampSelect" or "Reconnect"))
        {
            st["me"] = await Profile(lcu);
            if (phase != "ReadyCheck") { st["invites"] = await Invites(lcu); st["chat"] = await ChatState(lcu); }
        }

        if (phase is "Lobby" or "Matchmaking" or "ReadyCheck")
        {
            if (await lcu.TryGet("/lol-lobby/v2/lobby") is { } lobby)
            {
                var cfg = lobby["gameConfig"];
                var me = lobby["localMember"];
                _partyIds = (lobby["members"] as JsonArray ?? []).Select(m => S(m, "puuid")).ToHashSet();
                st["lobby"] = new JsonObject
                {
                    ["queueId"] = I(cfg, "queueId"),
                    ["custom"] = B(cfg, "isCustom"),
                    ["practice"] = S(cfg, "gameMode") == "PRACTICETOOL",
                    ["positions"] = B(cfg, "showPositionSelector") && !B(cfg, "showQuickPlaySlotSelection"),
                    ["slots"] = B(cfg, "showQuickPlaySlotSelection"),
                    ["members"] = (lobby["members"] as JsonArray)?.Count ?? 1,
                    ["maxMembers"] = I(cfg, "maxLobbySize"),
                    ["leader"] = B(me, "isLeader"),
                    ["canStart"] = B(lobby, "canStartActivity"),
                    ["first"] = S(me, "firstPositionPreference"),
                    ["second"] = S(me, "secondPositionPreference"),
                    ["scarce"] = lobby["scarcePositions"]?.DeepClone(), // LoL'ün "öncelikli" dediği, az seçilen koridorlar
                    ["force"] = B(cfg, "shouldForceScarcePositionSelection"),
                    ["ready"] = Ready(me),
                    ["block"] = phase == "Lobby" ? await Blocker(lcu, lobby) : null,
                    ["quick"] = phase == "Lobby" && B(cfg, "showQuickPlaySlotSelection") ? await QuickState(lcu, lobby) : null,
                    ["party"] = await Party(lcu, lobby),
                    ["chat"] = await LobbyChat(lcu, lobby)
                };
                if (B(me, "allowedInviteOthers")) st["friends"] = Friends(await lcu.TryGet("/lol-chat/v1/friends"), lobby);
                if (B(cfg, "isCustom"))
                {
                    st["lobby"]!["teams"] = new JsonObject { ["100"] = await Side(lcu, lobby, "100"), ["200"] = await Side(lcu, lobby, "200") };
                    st["lobby"]!["teamSize"] = I(cfg, "maxTeamSize") is > 0 and <= 5 and var size ? size : 5;
                    _botIds ??= await lcu.TryGet("/lol-lobby/v2/lobby/custom/available-bots") is JsonArray { Count: > 0 } all
                        ? new JsonArray(all.Where(b => B(b, "active")).Select(b => (JsonNode)I(b, "id")).ToArray()) : null;
                    st["lobby"]!["botIds"] = _botIds?.DeepClone();
                    st["lobby"]!["bots"] = Bots(lobby);
                }
            }
            if (await lcu.TryGet("/lol-matchmaking/v1/search") is { } search)
            {
                double wait = 0;
                foreach (var e in search["errors"] as JsonArray ?? []) wait = Math.Max(wait, I(e, "penaltyTimeRemaining"));
                st["search"] = Copy(search, "isCurrentlyInQueue", "timeInQueue", "estimatedQueueTime");
                st["search"]!["penalty"] = wait;
            }
        }
        if (phase == "ReadyCheck" && await lcu.TryGet("/lol-matchmaking/v1/ready-check") is { } ready)
        {
            var r = Copy(ready, "state", "playerResponse", "timer");
            await AutoAccept(lcu, r);
            st["ready"] = r;
        }

        if (phase == "ChampSelect" && await lcu.TryGet("/lol-champ-select/v1/session") is { } cs)
            st["cs"] = await BuildChampSelect(lcu, cs);
        else { _skinsFor = 0; _skins = null; }

        if (phase is "GameStart" or "InProgress" or "Reconnect") st["game"] = await BuildGame(lcu);
        else if (phase != "ChampSelect") { if (_game is not null || _gameSeen != 0) ForgetKnown(); _game = null; _startedAt = 0; _gameSeen = 0; _skinAsked = false; }

        if (await lcu.TryGet("/lol-perks/v1/pages") is JsonArray pages)
            st["pages"] = Pick(pages, "id", "name", "current", "isEditable", "isValid", "primaryStyleId", "subStyleId", "selectedPerkIds");
        return st;
    }

    // ---------- oyun sırası ----------

    JsonObject? _game;                 // seçim ekranından hatırlanan şampiyon
    long _startedAt, _gameSeen, _clockAsked;
    bool _skinAsked;
    static readonly HttpClient Live = new(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseProxy = false })
    {
        // Riot'un oyun içi resmi yerel API'si; yalnızca bu bilgisayardan erişilir.
        BaseAddress = new Uri(Environment.GetEnvironmentVariable("LOT_LIVE") ?? "https://127.0.0.1:2999"), Timeout = TimeSpan.FromMilliseconds(900)
    };

    async Task<JsonObject> BuildGame(Lcu lcu)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_gameSeen == 0) _gameSeen = now;
        // Program oyun sırasında açıldıysa şampiyonu istemciden öğren.
        if (I(_game, "champion") == 0 && await lcu.TryGet("/lol-gameflow/v1/session") is { } flow)
        {
            var puuid = S(await lcu.TryGet("/lol-summoner/v1/current-summoner"), "puuid");
            var data = flow["gameData"];
            var mine = new[] { "teamOne", "teamTwo" }.SelectMany(k => data?[k] as JsonArray ?? []).FirstOrDefault(p => puuid.Length > 0 && S(p, "puuid") == puuid);
            _game = new JsonObject { ["champion"] = I(mine, "championId"), ["queueId"] = I(data?["queue"], "id") };
        }
        if (now - _clockAsked > (_startedAt == 0 ? 2500 : 10_000))
        {
            _clockAsked = now;
            try
            {
                var time = Num(JsonNode.Parse(await Live.GetStringAsync("/liveclientdata/gamestats")), "gameTime");
                var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)(time * 1000);
                if (time > 0 && Math.Abs(start - _startedAt) > 1500) _startedAt = start;
                if (time > 0 && !_skinAsked) { await RealSkin(lcu); _skinAsked = true; }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { } // oyun daha yükleniyor
        }
        var g = (JsonObject)(_game ?? new JsonObject()).DeepClone();
        g["known"] = Known(lcu);
        g["startedAt"] = _startedAt;
        g["loading"] = _startedAt == 0 && now - _gameSeen < 360_000;
        return g;
    }

    /// <summary>Oyuna gerçekten girilen kostümün görseli; seçim ekranında görülenden farklı olabilir.</summary>
    async Task RealSkin(Lcu lcu)
    {
        int champ = I(_game, "champion"); if (champ == 0) return;
        var name = JsonNode.Parse(await Live.GetStringAsync("/liveclientdata/activeplayername"))?.ToString();
        var me = (JsonNode.Parse(await Live.GetStringAsync("/liveclientdata/playerlist")) as JsonArray ?? []).FirstOrDefault(p => S(p, "riotId") == name || S(p, "summonerName") == name);
        if (string.IsNullOrEmpty(name) || me is null) return;
        if (await SkinArt(lcu, champ, champ * 1000 + I(me, "skinID")) is { } art) _game!["art"] = art;
    }

    /// <summary>Kostümün büyük görseli; renk verilirse ait olduğu kostümünki, bulunamazsa ana kostümünki.</summary>
    static async Task<string?> SkinArt(Lcu lcu, int champ, int id)
    {
        var skins = (await lcu.TryGet($"/lol-game-data/assets/v1/champions/{champ}.json"))?["skins"] as JsonArray ?? [];
        var skin = skins.FirstOrDefault(k => I(k, "id") == id || (k?["chromas"] as JsonArray ?? []).Any(c => I(c, "id") == id));
        return new[] { skin, skins.FirstOrDefault(k => I(k, "id") == champ * 1000) }.Select(k => S(k, "splashPath")).FirstOrDefault(a => a.Length > 0);
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"/champion-splashes/(\d{1,6})/(\d{1,9})\.jpg$")] private static partial System.Text.RegularExpressions.Regex SplashPath();

    public static IEnumerable<JsonNode> Actions(JsonNode session) =>
        (session["actions"] as JsonArray ?? []).OfType<JsonArray>().SelectMany(g => g).OfType<JsonNode>();

    /// <summary>
    /// Sıradaki hamlem. PLANNING aşamasında istemci yasaklamayı da "devam ediyor" gösterir ama o sırada
    /// yapılabilen tek şey şampiyon niyeti belirtmektir.
    /// </summary>
    public static (JsonNode? action, string mode) MyTurn(JsonNode session)
    {
        var cell = I(session, "localPlayerCellId");
        var mine = Actions(session).Where(a => I(a, "actorCellId") == cell && !B(a, "completed")).ToList();
        var pick = mine.FirstOrDefault(a => S(a, "type") == "pick");
        var phase = S(session["timer"], "phase");
        if (phase != "PLANNING" && mine.FirstOrDefault(a => B(a, "isInProgress") && S(a, "type") is "ban" or "pick") is { } now)
            return (now, S(now, "type"));
        return pick is null ? (null, "done") : (pick, "intent");
    }

    async Task<JsonObject> BuildChampSelect(Lcu lcu, JsonNode s)
    {
        var cell = I(s, "localPlayerCellId");
        var (action, mode) = MyTurn(s);
        var turns = Actions(s).Where(a => B(a, "isInProgress") && S(a, "type") == "pick").Select(a => I(a, "actorCellId")).ToHashSet();

        // Yalnızca birlikte lobi kurduğun arkadaşların adı gider; yabancılarınkini göndermiyoruz, dereceli seçimde Riot gizliyor.
        if (_mates is null) { _mates = []; if (await lcu.TryGet("/lol-lobby/v2/lobby") is { } lobby) await Party(lcu, lobby); } // program seçim sırasında açıldıysa
        JsonObject? Friend(JsonNode? p) => _mates.TryGetValue(S(p, "puuid"), out var f) ? (JsonObject)f.DeepClone() : null;
        var groups = (s["actions"] as JsonArray ?? []).OfType<JsonArray>().Select(g => g.OfType<JsonNode>().Where(a => S(a, "type") == "pick").ToList()).Where(g => g.Count > 0).ToList();
        var picks = groups.SelectMany(g => g).ToList();
        // Herkes aynı anda seçiyorsa sıra diye bir şey yok.
        int Order(int c, bool mine) => groups.Count < 2 ? 0 : picks.Where(a => B(a, "isAllyAction") == mine).ToList().FindIndex(a => I(a, "actorCellId") == c) + 1;
        bool Done(int c) => picks.Any(a => I(a, "actorCellId") == c && B(a, "completed"));
        var waiting = groups.Where(g => g.Any(a => !B(a, "completed"))).ToList();
        bool next = waiting.Count > 1 && waiting[0].Any(a => B(a, "isInProgress")) && waiting[1].Any(a => I(a, "actorCellId") == cell);
        bool allPicked = picks.All(a => B(a, "completed")); // şampiyon takası ancak herkes seçince anlamlı
        JsonObject? Swap(string key, int c) => (s[key] as JsonArray ?? []).FirstOrDefault(w => I(w, "cellId") == c) is { } w ? Copy(w, "id", "state") : null;

        JsonArray Team(string key) => new((s[key] as JsonArray ?? []).Select(p => (JsonNode)new JsonObject
        {
            ["me"] = key == "myTeam" && I(p, "cellId") == cell,
            ["champion"] = I(p, "championId"),
            ["intent"] = I(p, "championPickIntent"),
            ["position"] = S(p, "assignedPosition"),
            ["friend"] = key == "myTeam" && I(p, "cellId") != cell ? Friend(p) : null,
            ["cell"] = I(p, "cellId"),
            ["order"] = Order(I(p, "cellId"), key == "myTeam"),
            ["done"] = Done(I(p, "cellId")),
            ["swapOrder"] = key == "myTeam" ? Swap("pickOrderSwaps", I(p, "cellId")) : null,
            ["swapRole"] = key == "myTeam" ? Swap("positionSwaps", I(p, "cellId")) : null,
            ["swapChamp"] = key == "myTeam" && allPicked && I(p, "championId") > 0 ? Swap(s["trades"] is null ? "championSwaps" : "trades", I(p, "cellId")) : null,
            ["turn"] = turns.Contains(I(p, "cellId"))
        }).ToArray());

        var bans = new HashSet<int>();
        foreach (var k in new[] { "myTeamBans", "theirTeamBans" })
            foreach (var b in s["bans"]?[k] as JsonArray ?? []) if (b is not null) bans.Add((int)b.GetValue<double>());
        foreach (var a in Actions(s)) if (S(a, "type") == "ban" && B(a, "completed")) bans.Add(I(a, "championId"));
        bans.Remove(0); bans.Remove(-1);

        // Takımlara göre yasaklar, yasaklama sırasıyla.
        JsonArray Bans(bool mine) => new(Actions(s).Where(a => S(a, "type") == "ban" && B(a, "completed") && I(a, "championId") > 0 && B(a, "isAllyAction") == mine)
            .Select(a => (JsonNode)I(a, "championId")).ToArray());

        var me = (s["myTeam"] as JsonArray ?? []).FirstOrDefault(p => I(p, "cellId") == cell);
        int champ = I(me, "championId");
        var t = s["timer"];
        double left = Num(t, "adjustedTimeLeftInPhase") - (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Num(t, "internalNowInEpochMs"));

        if (champ > 0 && (champ != _skinsFor || _skins is not JsonArray { Count: > 0 }))
        {
            _skins = null;
            if (await lcu.TryGet("/lol-champ-select/v1/skin-carousel-skins") is JsonArray skins
                && skins.Count > 0 && I(skins[0], "championId") == champ)
            {
                _skins = new JsonArray(skins.Where(k => !B(k, "disabled")).Select(k =>
                {
                    var o = Copy(k, "id", "name", "unlocked", "splashPath", "tilePath", "chromaPreviewPath");
                    o["chromas"] = Pick((k!["childSkins"] as JsonArray ?? []).Where(c => !B(c, "disabled")),
                        "id", "name", "shortName", "unlocked", "colors", "chromaPreviewPath");
                    return (JsonNode)o;
                }).ToArray());
                _skinsFor = champ;
            }
        }
        else if (champ == 0) { _skins = null; _skinsFor = 0; }

        // ARAM: herkese 2-3 kart dağıtılır, seçilmeyenler sıraya (bench) düşer. Seçilebilir şampiyon listesi kartları göstermez, hepsini sayar.
        JsonArray? cards = null;
        if (B(s, "allowSubsetChampionPicks") && S(t, "phase") == "BAN_PICK")
            cards = new JsonArray((await lcu.TryGet("/lol-lobby-team-builder/champ-select/v1/subset-champion-list") as JsonArray ?? []).Select(x => x?.DeepClone()).ToArray());
        var flow = await lcu.TryGet("/lol-gameflow/v1/session"); // Şamata'da rün yok; istemci de bu ayara bakıyor
        bool noRunes = B(flow?["map"]?["properties"], "suppressRunesMasteriesPerks") || S(flow?["gameData"]?["queue"], "gameMode").StartsWith("KIWI");

        _game = new JsonObject
        {
            ["champion"] = champ, ["queueId"] = I(s, "queueId"),
            ["art"] = (_skins as JsonArray)?.FirstOrDefault(k => I(k, "id") == I(me, "selectedSkinId") || (k?["chromas"] as JsonArray ?? []).Any(c => I(c, "id") == I(me, "selectedSkinId")))?["splashPath"]?.ToString()
        };
        return new JsonObject
        {
            ["next"] = next,
            ["myBans"] = Bans(true),
            ["theirBans"] = Bans(false),
            ["phase"] = S(t, "phase"),
            ["msLeft"] = B(t, "isInfinite") ? -1 : Math.Max(0, left),
            ["msTotal"] = Num(t, "totalTimeInPhase"),
            ["queueId"] = I(s, "queueId"),
            ["mode"] = mode,
            ["selected"] = action is null ? champ : I(action, "championId"),
            ["champion"] = champ,
            ["locked"] = mode == "done" && champ > 0,
            ["skin"] = I(me, "selectedSkinId"),
            ["spells"] = new JsonArray(I(me, "spell1Id"), I(me, "spell2Id")),
            ["position"] = S(me, "assignedPosition"),
            ["myTeam"] = Team("myTeam"),
            ["theirTeam"] = Team("theirTeam"),
            ["custom"] = B(s, "isCustomGame"),
            ["hasBans"] = Actions(s).Any(a => S(a, "type") == "ban"),
            ["bans"] = new JsonArray(bans.Select(b => (JsonNode)b).ToArray()),
            ["pickable"] = (await lcu.TryGet("/lol-champ-select/v1/pickable-champion-ids"))?.DeepClone(),
            ["bannable"] = mode == "ban" ? await Bannable(lcu) : null,
            ["noBan"] = mode == "ban" && B(s, "disallowBanningTeammateHoveredChampions")
                ? new JsonArray((s["myTeam"] as JsonArray ?? []).Where(p => I(p, "cellId") != cell && I(p, "championPickIntent") > 0).Select(p => (JsonNode)I(p, "championPickIntent")).ToArray()) : null,
            ["bench"] = B(s, "benchEnabled") ? new JsonArray((s["benchChampions"] as JsonArray ?? []).Select(b => (JsonNode)I(b, "championId")).ToArray()) : null,
            ["cards"] = cards,
            ["noRunes"] = noRunes,
            ["rerolls"] = B(s, "allowRerolling") && !B(s, "allowSubsetChampionPicks") ? I(s, "rerollsRemaining") : 0,
            ["skins"] = _skins?.DeepClone()
        };
    }

    /// <summary>LoL "hepsi yasaklanabilir" demek için [-1] gönderiyor.</summary>
    async Task<JsonArray> Bannable(Lcu lcu)
    {
        var ids = (await lcu.TryGet("/lol-champ-select/v1/bannable-champion-ids") as JsonArray ?? []).Select(x => (int)Num(new JsonObject { ["v"] = x?.DeepClone() }, "v")).ToList();
        if (ids.Count == 0 || ids.Contains(-1))
        {
            var off = (await lcu.TryGet("/lol-champ-select/v1/disabled-champion-ids") as JsonArray ?? []).Select(x => x?.ToString()).ToHashSet();
            ids = (_static?["champions"] as JsonArray ?? []).Select(c => I(c, "id")).Where(i => i is > 0 and < 3000 && !off.Contains(i.ToString())).ToList();
        }
        return new JsonArray(ids.Select(i => (JsonNode)i).ToArray());
    }

    static double Num(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue(out double d) ? d : 0;

    // ---------- telefona yayın ----------

    Task Publish(string state)
    {
        if (state == _state) return Task.CompletedTask;
        Volatile.Write(ref _state, state);
        SetAlert(state);
        Broadcast(state); // telefona gönderim izleme döngüsünü bekletmez
        return Task.CompletedTask;
    }

    // Her telefona kendi sıralı göndericisi: döngü hiç beklemez, uyuyan bir telefon diğerlerini geciktirmez,
    // ve geri kalan telefon ara durumları atlayıp doğrudan en güncel duruma geçer.
    void Broadcast(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        foreach (var (id, p) in _phones)
        {
            bool start;
            lock (p.Lock) { p.Next = data; start = !p.Sending && (p.Sending = true); }
            if (start) _ = Pump(id, p);
        }
    }

    // Nadir ama her telefona ulaşması gereken mesaj (ör. durağan veri değişti): birleştirilmez.
    async Task SendAll(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        await Task.WhenAll(_phones.Select(kv => SendTo(kv.Key, kv.Value, data)));
    }

    async Task Pump(Guid id, Phone p)
    {
        while (true)
        {
            byte[]? data;
            lock (p.Lock) { data = p.Next; p.Next = null; if (data is null) { p.Sending = false; return; } }
            await SendTo(id, p, data);
            if (!_phones.ContainsKey(id)) { lock (p.Lock) p.Sending = false; return; } // gönderim başarısız, telefon düştü
        }
    }

    async Task SendTo(Guid id, Phone p, byte[] data)
    {
        // Yanıt vermeyen telefon 3 sn sonra bırakılır.
        using var cts = new CancellationTokenSource(3000);
        try
        {
            await p.Gate.WaitAsync(cts.Token);
            try { await p.Ws.SendAsync(data, WebSocketMessageType.Text, true, cts.Token); }
            finally { p.Gate.Release(); }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
        {
            _phones.TryRemove(id, out _);
            p.Ws.Abort();
        }
    }

    public async Task ServePhone(WebSocket ws, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var phone = new Phone(ws);
        _phones[id] = phone;
        try
        {
            await SendTo(id, phone, Encoding.UTF8.GetBytes(State));
            var buf = new byte[1024];
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                await SendTo(id, phone, Encoding.UTF8.GetBytes($"{{\"type\":\"pong\",\"now\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}"));
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { }
        finally { _phones.TryRemove(id, out _); }
    }

    public void DropPhones() { foreach (var p in _phones.Values) p.Ws.Abort(); }

    // ---------- görseller ----------

    public async Task<(byte[] data, string type)?> Image(string path)
    {
        if (!path.StartsWith("/lol-game-data/assets/", StringComparison.OrdinalIgnoreCase) || path.Contains("..")
            || path.Contains('%') || path.Contains('?') || path.Contains('#') || path.Contains('\\')) return null;
        var type = Path.GetExtension(path).ToLowerInvariant() switch
        { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", _ => null };
        if (type is null) return null;
        var dir = Path.Combine(store.Dir, "img");
        var file = Path.Combine(dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()))));
        if (File.Exists(file)) return (await File.ReadAllBytesAsync(file), type);
        if (_lcu is not { } lcu) return null;
        try
        {
            // LoL bu adresi kaldırdı; görselin yeni yeri şampiyonun kendi kaydında yazıyor.
            var real = SplashPath().Match(path) is { Success: true } m && await SkinArt(lcu, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) is { } art ? art : path;
            if (await lcu.GetBytes(real) is not { } img) return null;
            Directory.CreateDirectory(dir);
            var tmp = file + "." + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(tmp, img.data);
            File.Move(tmp, file, true);
            return (img.data, type);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException) { return null; }
    }

    // ---------- komutlar ----------

    public async Task<JsonNode?> Command(string name, JsonObject a)
    {
        if (name == "preset-save") { SavePreset(a); return store.Presets(); }
        if (name == "preset-delete") { store.DeletePreset(S(a, "id")); return store.Presets(); }

        if (name == "auto") { store.SetAuto(B(a, "on")); Wake(); return null; }
        var lcu = _lcu ?? throw new LcuException(503, "LoL istemcisi açık değil.");
        try
        {
            switch (name)
            {
                case "lobby": await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/lobby", new JsonObject { ["queueId"] = I(a, "queueId") }); return null;
                case "invite": await Invite(lcu, S(a, "id")); return null;
                case "invite-accept": await Answer(lcu, S(a, "id"), true); return null;
                case "invite-decline": await Answer(lcu, S(a, "id"), false); return null;
                case "chats": return await Chats(lcu);
                case "say-lobby": return await SayLobby(lcu, S(a, "text"));
                case "chat": return await Chat(lcu, S(a, "id"));
                case "say": return await Say(lcu, S(a, "id"), S(a, "text"));
                case "history": return await History(lcu);
                case "game": return await Game(lcu, (long)Num(a, "id"));
                case "dodge": await Dodge(lcu); return null;
                case "side":
                    await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/lobby/team/" + (S(a, "team") == "200" ? "TEAM2" : "TEAM1"));
                    return null;
                case "practice":
                    await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/lobby", new JsonObject
                    {
                        ["queueId"] = 3140, // bu olmadan INVALID_LOBBY dönüyor
                        ["isCustom"] = true,
                        ["customGameLobby"] = new JsonObject
                        {
                            ["lobbyName"] = "Antrenman " + Random.Shared.Next(100000, 999999), // adlar sunucuda benzersiz olmalı
                            ["lobbyPassword"] = "",
                            ["configuration"] = new JsonObject
                            {
                                ["gameMode"] = "PRACTICETOOL", ["gameMutator"] = "", ["gameServerRegion"] = "", ["mapId"] = 11,
                                ["mutators"] = new JsonObject { ["id"] = 3140 }, ["spectatorPolicy"] = "NotAllowed", ["teamSize"] = 5
                            }
                        }
                    });
                    return null;
                case "bot": // aynı yerdeki bot varsa yenisiyle değişir
                    if (S(a, "id") is { Length: > 0 } was) await RemoveBot(lcu, was);
                    await AddBot(lcu, I(a, "champion"), S(a, "pos"), I(a, "level"), S(a, "team"));
                    return null;
                case "unbot": await RemoveBot(lcu, S(a, "id")); return null;
                case "start": 
                    if (await lcu.Send(HttpMethod.Post, "/lol-lobby/v1/lobby/custom/start-champ-select") is { } r && r["success"] is not null && !B(r, "success"))
                        throw new LcuException(409, "LoL seçimi başlatmadı.");
                    return null;
                case "leave": await lcu.Send(HttpMethod.Delete, "/lol-lobby/v2/lobby"); return null;
                case "positions":
                    await lcu.Send(HttpMethod.Put, "/lol-lobby/v2/lobby/members/localMember/position-preferences",
                        new JsonObject { ["firstPreference"] = S(a, "first"), ["secondPreference"] = S(a, "second") });
                    return null;
                case "slot": await SetSlot(lcu, a); return null;
                case "party-ready": await SetReady(lcu, B(a, "on")); return null;
                case "search": await Search(lcu); return null;
                case "cancel": await StopSearch(lcu); return null;
                case "accept": await lcu.Send(HttpMethod.Post, "/lol-matchmaking/v1/ready-check/accept"); return null;
                case "decline": await lcu.Send(HttpMethod.Post, "/lol-matchmaking/v1/ready-check/decline"); return null;
                case "hover": await SetChampion(lcu, a, false); return null;
                case "lock": await SetChampion(lcu, a, true); return null;
                case "skin":
                    await Selection(lcu, new JsonObject { ["selectedSkinId"] = I(a, "id") });
                    KeepColor(lcu, I(a, "id"));
                    return null;
                case "spells": await Selection(lcu, new JsonObject { ["spell1Id"] = I(a, "spell1"), ["spell2Id"] = I(a, "spell2") }); return null;
                case "bench": await lcu.Send(HttpMethod.Post, $"/lol-champ-select/v1/session/bench/swap/{I(a, "id")}"); return null;
                case "swap":
                    var list = S(a, "kind") switch { "order" => "pick-order-swaps", "role" => "position-swaps", "champ" => "champion-swaps", _ => throw new FormatException() };
                    var act = S(a, "act") is "request" or "accept" or "decline" or "cancel" ? S(a, "act") : throw new FormatException();
                    await lcu.Send(HttpMethod.Post, $"/lol-champ-select/v1/session/{list}/{I(a, "id")}/{act}"); return null;
                case "reroll": await lcu.Send(HttpMethod.Post, "/lol-champ-select/v1/session/my-selection/reroll"); return null;
                case "page": await lcu.Send(HttpMethod.Put, "/lol-perks/v1/currentpage", I(a, "id")); return null;
                case "runes": await ApplyRunes(lcu, a); return null;
                case "suggest": return await Suggest(lcu, I(a, "champion"), S(a, "position"));
                default: throw new LcuException(404, "Bilinmeyen komut.");
            }
        }
        finally { Wake(); }
    }

    // ---------- renk koruması ----------
    // Bazı istemci eklentileri oyundan ~0,2 sn önce seçili rengi kostümün ana hâline döndürüyor.
    // Telefondan seçilen (ve hesapta açık olan) renk o anda geri yazılır.
    CancellationTokenSource? _color;

    void KeepColor(Lcu lcu, int id)
    {
        _color?.Cancel(); _color = null;
        var skin = (_skins as JsonArray)?.FirstOrDefault(k => (k?["chromas"] as JsonArray ?? []).Any(c => I(c, "id") == id && B(c, "unlocked")));
        if (skin is null) return; // ana kostüm: korunacak renk yok
        var stop = _color = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _ = Task.Run(() => GuardColor(lcu, id, I(skin, "id"), stop.Token));
    }

    static async Task GuardColor(Lcu lcu, int id, int plain, CancellationToken ct)
    {
        try
        {
            double end = 0; long checkedAt = 0; int fixes = 0;
            while (!ct.IsCancellationRequested)
            {
                double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                bool last = end > 0 && end - now < 2500;
                if (!last || now - checkedAt > 500)
                {
                    if (await lcu.Get("/lol-champ-select/v1/session") is not { } s) return;
                    var t = s["timer"]; var phase = S(t, "phase");
                    if (phase == "GAME_STARTING") return;
                    end = phase == "FINALIZATION" ? Num(t, "internalNowInEpochMs") + Num(t, "adjustedTimeLeftInPhase") : 0;
                    checkedAt = (long)now;
                    last = end > 0 && end - now < 2500;
                }
                int cur = I(await lcu.Get("/lol-champ-select/v1/session/my-selection"), "selectedSkinId");
                if (cur != id)
                {
                    if (!last || cur != plain || ++fixes > 5) return; // seçimi sen değiştirdin
                    await Selection(lcu, new JsonObject { ["selectedSkinId"] = id });
                }
                await Task.Delay(last ? 25 : 350, ct);
            }
        }
        catch (Exception e) when (e is LcuException or HttpRequestException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { } // seçim bitti
    }

    static Task Selection(Lcu lcu, JsonObject body) => lcu.Send(HttpMethod.Patch, "/lol-champ-select/v1/session/my-selection", body);

    static async Task SetChampion(Lcu lcu, JsonObject a, bool complete)
    {
        var session = await lcu.Get("/lol-champ-select/v1/session") ?? throw new LcuException(409, "Şampiyon seçimi bitti.");
        var (action, mode) = MyTurn(session);
        // Telefon "yasakla" sanırken sıra "seç"e geçtiyse yanlış şampiyonu kilitlememek için modu karşılaştır.
        if (action is null || mode != S(a, "mode")) throw new LcuException(409, "Sıra değişti, tekrar dene.");
        if (complete && mode == "intent") throw new LcuException(409, "Henüz sıra sende değil.");
        int id = I(action, "id"), champ = I(a, "id");
        if (champ <= 0) throw new LcuException(400, "Önce şampiyon seç.");
        var body = new JsonObject { ["championId"] = champ };
        // Kilit, şampiyonla AYNI istekte gitmeli: ayrı ".../complete" çağrısı LoL'e "lockIn championId: 0"
        // olarak ulaşıyor ve hata vermeden yok sayılıyor.
        if (complete) body["completed"] = true;
        await lcu.Send(HttpMethod.Patch, $"/lol-champ-select/v1/session/actions/{id}", body);
        if (!complete) return;

        // İstemcinin "tamam" demesi yetmiyor, hamlenin gerçekten bittiğini gör.
        for (int i = 0; i < 12; i++)
        {
            var now = await lcu.TryGet("/lol-champ-select/v1/session");
            if (now is null) return; // seçim ekranı kapandı
            var mine = Actions(now).FirstOrDefault(x => I(x, "id") == id && S(x, "type") == S(action, "type"));
            if (mine is null || B(mine, "completed")) return;
            await Task.Delay(200);
        }
        throw new LcuException(409, mode == "ban" ? "LoL yasaklamayı onaylamadı, tekrar dene." : "LoL kilitlemeyi onaylamadı, tekrar dene.");
    }

    // ---------- rünler ----------

    static JsonObject RuneBody(JsonObject a)
    {
        if (a["perks"] is not JsonArray { Count: 9 } perks || perks.Any(p => p is null || p.GetValue<double>() <= 0)
            || I(a, "primary") <= 0 || I(a, "sub") <= 0 || I(a, "primary") == I(a, "sub"))
            throw new LcuException(400, "Rün sayfasında boş yer var.");
        return new JsonObject
        {
            ["primaryStyleId"] = I(a, "primary"),
            ["subStyleId"] = I(a, "sub"),
            ["selectedPerkIds"] = perks.DeepClone()
        };
    }

    void SavePreset(JsonObject a)
    {
        RuneBody(a);
        var name = S(a, "name").Trim();
        if (I(a, "champion") <= 0) throw new LcuException(400, "Önce şampiyon seç.");
        if (name.Length is 0 or > 24) throw new LcuException(400, "Kayıt adı 1-24 karakter olmalı.");
        var p = Copy(a, "id", "champion", "primary", "sub", "perks");
        p["name"] = name;
        store.SavePreset(p);
    }

    /// <summary>
    /// Rünü uygulamanın kendi sayfasına yazar. Kullanıcının diğer sayfalarına ancak telefonda
    /// açıkça "üzerine yaz" dediği sayfa kimliğiyle dokunur.
    /// </summary>
    static async Task ApplyRunes(Lcu lcu, JsonObject a)
    {
        var body = RuneBody(a);
        var title = PagePrefix + S(a, "name").Trim();
        body["name"] = title.Length > 25 ? title[..25] : title;
        body["current"] = true;

        var pages = await lcu.Get("/lol-perks/v1/pages") as JsonArray ?? [];
        int overwrite = I(a, "overwrite");
        var target = overwrite > 0
            ? pages.FirstOrDefault(p => I(p, "id") == overwrite && B(p, "isEditable")) ?? throw new LcuException(409, "O sayfa artık yok.")
            : pages.FirstOrDefault(p => B(p, "isEditable") && S(p, "name").StartsWith(PagePrefix, StringComparison.Ordinal));

        int id;
        if (target is not null)
        {
            id = I(target, "id");
            body["id"] = id;
            await lcu.Send(HttpMethod.Put, $"/lol-perks/v1/pages/{id}", body);
        }
        else
        {
            var inv = await lcu.TryGet("/lol-perks/v1/inventory");
            if (inv?["canAddCustomPage"] is not null && !B(inv, "canAddCustomPage"))
                throw new LcuException(507, "Boş rün sayfası yok.");
            id = I(await lcu.Send(HttpMethod.Post, "/lol-perks/v1/pages", body), "id");
        }
        await lcu.Send(HttpMethod.Put, "/lol-perks/v1/currentpage", id);

        // İstemci geçersiz rünü sessizce düzeltebiliyor; gerçekten yazıldığını doğrula.
        var saved = await lcu.Get($"/lol-perks/v1/pages/{id}");
        var got = (saved?["selectedPerkIds"] as JsonArray ?? []).Select(n => (int)n!.GetValue<double>());
        var want = ((JsonArray)body["selectedPerkIds"]!).Select(n => (int)n!.GetValue<double>());
        if (!got.Order().SequenceEqual(want.Order())) throw new LcuException(409, "LoL rünü olduğu gibi kabul etmedi, sayfayı kontrol et.");
    }

    static async Task<JsonNode> Suggest(Lcu lcu, int champ, string position)
    {
        var pos = position.ToUpperInvariant();
        if (champ <= 0 || pos is not ("TOP" or "JUNGLE" or "MIDDLE" or "BOTTOM" or "UTILITY")) return new JsonArray();
        var res = await lcu.TryGet($"/lol-perks/v1/recommended-pages/champion/{champ}/position/{pos}/map/11") as JsonArray ?? [];
        return new JsonArray(res.Select(r => (JsonNode)new JsonObject
        {
            ["primary"] = I(r, "primaryPerkStyleId"),
            ["sub"] = I(r, "secondaryPerkStyleId"),
            ["perks"] = new JsonArray((r!["perks"] as JsonArray ?? []).Select(p => (JsonNode)I(p, "id")).ToArray())
        }).ToArray());
    }
}
