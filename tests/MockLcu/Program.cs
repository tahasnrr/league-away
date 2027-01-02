// LoL istemcisinin sahtesi: gerçek maça girmeden uçtan uca denemek için.
// Kullanım: MockLcu <CommunityDragon json klasörü> <lockfile yolu>
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

var dir = args[0]; var lockfile = args[1];
int port = args.Length > 2 ? int.Parse(args[2]) : 28999; const string pass = "mock-pass";
JsonNode F(string n) => JsonNode.Parse(File.ReadAllText(Path.Combine(dir, n)));
JsonNode champs = F("cd-champion-summary.json"), perks = F("cd-perks.json"), spells = F("cd-summoner-spells.json");
var styles = F("cd-perkstyles.json")["styles"];
var ahri = F("cd-103.json");
var queues = new JsonArray(F("cd-queues.json").AsArray().Where(q => new[] { 400, 420, 440, 450, 480, 1700, 2400 }.Contains((int)q["id"])).Select(q =>
{
    var o = q.DeepClone().AsObject(); int id = (int)o["id"];
    o["queueAvailability"] = "Available"; o["isVisible"] = true; o["isCustom"] = false; o["category"] = "PvP";
    o["gameMode"] = id == 450 ? "ARAM" : id == 2400 ? "KIWI" : id == 480 ? "SWIFTPLAY" : "CLASSIC"; o["isRanked"] = id is 420 or 440;
    o["showPositionSelector"] = id != 450; return (JsonNode)o;
}).ToArray());

var items = F("cd-items.json"); var invites = new JsonArray(); var closed = false; var junk = false;
int[] cast = [103, 64, 86, 51, 412, 157, 11, 99, 22, 122];
// Oyuncular her maçta yabancı; yalnızca bunlar tekrar ediyor (maç, sıra) -> kimlik.
var again = new Dictionary<(int, int), string> { [(0, 1)] = "x1", [(3, 1)] = "x1", [(7, 3)] = "x3", [(1, 5)] = "x5", [(5, 2)] = "x2", [(11, 2)] = "x2", [(10, 4)] = "x4", [(4, 2)] = "p1", [(2, 8)] = "x8", [(6, 4)] = "f71", [(8, 7)] = "x7" };
var foes = new JsonArray();
var team = new JsonArray(new JsonObject { ["puuid"] = "p0", ["championId"] = 64 });
JsonObject Game(int n, bool all)
{
    var r = new Random(n); bool win = n % 3 != 1; int q = junk ? 3140 : n == 2 ? 1700 : n % 4 == 3 ? 450 : n == 5 || junk ? 3140 : n == 12 ? 0 : 420;
    int[] build = [6655, 3020, 3157, 4645, 3089, 3135, 3363];
    var who = Enumerable.Range(0, all ? 10 : 1).ToArray();
    return new JsonObject
    {
        ["gameId"] = 9_100_000_000L + n + (junk ? 50 : 0), ["queueId"] = q, ["gameMode"] = q == 450 ? "ARAM" : q == 1700 ? "CHERRY" : "CLASSIC", ["endOfGameResult"] = q == 3140 ? "Abort_TooFewPlayers" : "GameComplete", ["gameDuration"] = n == 4 ? 190 : 1300 + r.Next(1200), ["gameCreation"] = DateTimeOffset.UtcNow.AddHours(-2 - n * 9).ToUnixTimeMilliseconds(),
        ["participantIdentities"] = new JsonArray(who.Select(i => (JsonNode)new JsonObject { ["participantId"] = i + 1, ["player"] = new JsonObject { ["puuid"] = i == 0 ? "p0" : again.GetValueOrDefault((n, i)) ?? $"g{n}x{i}", ["gameName"] = new[] { "Deneme Sihirdar", "Kuzey", "ÇokUzunİsimliOyuncu", "Mira", "Ada", "Bora", "Defne", "Poyraz", "Rüzgarlı Vadi", "Ege" }[i], ["tagLine"] = i == 0 || again.ContainsKey((n, i)) ? "TR1" : $"T{n}" } }).ToArray()),
        ["participants"] = new JsonArray(who.Select(i => (JsonNode)new JsonObject
        {
            ["participantId"] = i + 1, ["teamId"] = i < 5 ? 100 : 200, ["championId"] = cast[(i + n) % 10], ["spell1Id"] = 4, ["spell2Id"] = i == 1 ? 11 : 14,
            ["stats"] = new JsonObject { ["win"] = i < 5 == win, ["gameEndedInEarlySurrender"] = n == 4, ["kills"] = r.Next(16), ["deaths"] = r.Next(11), ["assists"] = r.Next(20), ["champLevel"] = 11 + r.Next(8), ["totalMinionsKilled"] = 40 + r.Next(200), ["neutralMinionsKilled"] = r.Next(30), ["goldEarned"] = 7000 + r.Next(9000), ["totalDamageDealtToChampions"] = 6000 + r.Next(30000), ["perk0"] = 8112, ["perkSubStyle"] = 8300, ["subteamPlacement"] = q == 1700 ? i / 2 + 1 : 0, ["playerSubteamId"] = q == 1700 ? i / 2 + 1 : 0,
                ["item0"] = build[0], ["item1"] = build[1], ["item2"] = build[2], ["item3"] = i % 3 == 0 ? build[3] : 0, ["item4"] = i % 2 == 0 ? build[4] : 1058, ["item5"] = i == 0 ? build[5] : 0, ["item6"] = build[6] }
        }).ToArray())
    };
}
int msgNo = 0;
JsonNode Msg(string from, string body, double minutesAgo, bool old = false, string type = "chat") => new JsonObject { ["id"] = "m" + ++msgNo, ["type"] = type, ["fromPuuid"] = from, ["fromSummonerId"] = 0, ["body"] = body, ["isHistorical"] = old, ["timestamp"] = DateTime.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-ddTHH:mm:ss.fffZ") };
var talks = new Dictionary<string, List<JsonNode>>
{
    ["f71@eu1.pvp.net"] = [Msg("f71", "Akşam giriyor musun", 1500, true), Msg("p0", "Girerim 9 gibi", 1498, true), Msg("f71", "Tamam bekliyorum", 1497, true), Msg("p0", "Geldim, lobi kuruyorum", 40, true)],
    ["f72@eu1.pvp.net"] = [Msg("p0", "Naber", 3000, true), Msg("f72", "İyi <b>sen</b> & ben", 2990, true)],
    ["lobi"] = [Msg("p1", "joined_room", 1, false, "system")]
};
var gate = new object();
DateTime started = default; string phase = "None"; JsonObject lobby = null, session = null, ready = null; bool canAdd = true, stuck = false, fast = false; int nextPage = 100; int[] cards = [];
var pages = new JsonArray(Page(1, "Benim Sayfam", 8100, 8300, [8112, 8139, 8138, 8135, 8304, 8345, 5008, 5008, 5001]));
var log = new ConcurrentQueue<string>();
JsonObject Page(int id, string name, int p, int s, int[] ids) => new()
{ ["id"] = id, ["name"] = name, ["current"] = true, ["isEditable"] = true, ["isValid"] = true, ["primaryStyleId"] = p, ["subStyleId"] = s, ["selectedPerkIds"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray()) };

JsonArray asked = null; JsonNode quickSaved = null;
JsonArray Ban(string code, params int[] who) => new(new JsonObject { ["restrictionCode"] = code, ["restrictionArgs"] = new JsonObject(), ["summonerIds"] = new JsonArray(who.Select(i => (JsonNode)i).ToArray()), ["expiredTimestamp"] = 0 });
JsonObject Slot(int champ, string pos, int skin, int s1, int s2, string perks) => new() { ["championId"] = champ, ["perks"] = perks, ["positionPreference"] = pos, ["skinId"] = skin, ["spell1"] = s1, ["spell2"] = s2 };
const string Perks = "{\"perkIds\":[8112,8139,8138,8135,8304,8345,5008,5008,5001],\"perkStyle\":8100,\"perkSubStyle\":8300}";
void Judge() // Tam Gaz: gerçek günlükte görülen engeller
{
    var sl = lobby["localMember"]["playerSlots"].AsArray(); var sc = lobby["scarcePositions"].AsArray().Select(x => (string)x).ToList(); lobby.Remove("restrictions");
    string bad = sl.Count < 2 ? "QPInvalidNumberOfPlayerSlotsRestriction" : sl.Any(x => (int)x["championId"] == 0) ? "QPInvalidChampionSelectionRestriction" : !sl.Any(x => sc.Contains((string)x["positionPreference"])) ? "QPPlayerScarcePositionCoverageRestriction" : null;
    lobby["canStartActivity"] = bad is null; if (bad is not null) lobby["restrictions"] = Ban(bad, 900);
}

JsonArray Members(int n) => new(Enumerable.Range(0, n).Reverse().Select(i => (JsonNode)new JsonObject { ["puuid"] = "p" + i, ["summonerId"] = 900 + i, ["summonerName"] = "", ["summonerIconId"] = 29, ["summonerLevel"] = 30, ["isLeader"] = i == 0, ["firstPositionPreference"] = i == 0 ? "UNSELECTED" : new[] { "TOP", "JUNGLE", "UTILITY", "FILL" }[i - 1], ["secondPositionPreference"] = i is 0 or 4 ? "UNSELECTED" : "MIDDLE" }).ToArray());
JsonObject Session(string ph)
{
    cards = [];
    JsonNode Act(int id, int cell, string type, int champ, bool done, bool prog) => new JsonObject { ["id"] = id, ["actorCellId"] = cell, ["type"] = type, ["championId"] = champ, ["completed"] = done, ["isInProgress"] = prog, ["isAllyAction"] = cell < 5 };
    JsonNode P(int cell) => Act(10 + cell, cell, "pick", 0, false, false);
    JsonNode Sw(int id, int cell, string st) => new JsonObject { ["id"] = id, ["cellId"] = cell, ["state"] = st };
    JsonNode Pl(int cell, int intent, string pos) => new JsonObject { ["cellId"] = cell, ["championId"] = 0, ["championPickIntent"] = intent, ["assignedPosition"] = pos, ["selectedSkinId"] = 0, ["spell1Id"] = 14, ["spell2Id"] = 4, ["gameName"] = "GIZLI-ISIM", ["puuid"] = cell switch { 0 => "p1", 2 => "p0", 3 => "p2", 4 => "p3", _ => "" } };
    return new JsonObject
    {
        ["queueId"] = 420, ["localPlayerCellId"] = 2, ["benchEnabled"] = false, ["benchChampions"] = new JsonArray(), ["allowRerolling"] = false, ["rerollsRemaining"] = 0,
        ["bans"] = new JsonObject { ["myTeamBans"] = new JsonArray(), ["theirTeamBans"] = new JsonArray() },
        ["timer"] = Timer(ph, 30000),
        ["actions"] = new JsonArray(
            new JsonArray(Enumerable.Range(0, 10).Select(i => Act(i, i, "ban", 0, false, true)).ToArray()),
            new JsonArray(Act(100, -1, "ten_bans_reveal", 0, false, false)),
            new JsonArray(P(0)), new JsonArray(P(5), P(6)), new JsonArray(P(1), P(2)), new JsonArray(P(7), P(8)), new JsonArray(P(3), P(4)), new JsonArray(P(9))),
        ["pickOrderSwaps"] = new JsonArray(Sw(31, 1, "AVAILABLE"), Sw(33, 3, "AVAILABLE")), ["positionSwaps"] = new JsonArray(Sw(41, 1, "AVAILABLE"), Sw(44, 4, "AVAILABLE")),
        ["myTeam"] = new JsonArray(Pl(0, 0, "top"), Pl(1, 64, "jungle"), Pl(2, 0, "middle"), Pl(3, 0, "bottom"), Pl(4, 412, "utility")),
        ["theirTeam"] = new JsonArray(Enumerable.Range(5, 5).Select(i => Pl(i, 0, "")).ToArray())
    };
}
JsonObject Timer(string ph, int ms) => new() { ["phase"] = ph, ["adjustedTimeLeftInPhase"] = ms, ["totalTimeInPhase"] = ms, ["isInfinite"] = false, ["internalNowInEpochMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
void Finish(int cell, int ch) { var a = Acts().First(x => (int)x["id"] == 10 + cell); a["completed"] = true; a["isInProgress"] = false; a["championId"] = ch; session[cell < 5 ? "myTeam" : "theirTeam"][cell % 5]["championId"] = ch; }
IEnumerable<JsonNode> Acts() => session["actions"].AsArray().SelectMany(g => g.AsArray());
JsonNode Me() => session["myTeam"].AsArray().First(x => (int)x["cellId"] == 2);

using var rsa = RSA.Create(2048);
var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var cert = X509CertificateLoader.LoadPkcs12(req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(2)).Export(X509ContentType.Pfx), null);
var b = WebApplication.CreateBuilder([]);
b.Logging.ClearProviders();
b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port, o => o.UseHttps(cert)));
var app = b.Build();
app.UseWebSockets();
var basic = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("riot:" + pass));
var http = new HttpClient();

app.Run(async c =>
{
    var m = c.Request.Method; var p = c.Request.Path.Value;
    if (p.StartsWith("/mock/"))   // test denetimi
    {
        lock (gate) switch (p[6..])
        {
            case "invite": invites.Add(new JsonObject { ["invitationId"] = Guid.NewGuid().ToString(), ["fromSummonerId"] = 72, ["fromSummonerName"] = "", ["state"] = "Pending", ["canAcceptInvitation"] = true, ["gameConfig"] = new JsonObject { ["queueId"] = 440, ["gameMode"] = "CLASSIC" } }); break;
            case "reopen": closed = false; phase = "None"; session = null; lobby = null; File.WriteAllText(lockfile, $"LeagueClient:1235:{port}:{pass}:https"); break;
            case "junk": junk = true; break;
            // lobi uyarıları: derece farkı (kayıtta), aynısı (yalnızca sorulunca), aynı koridor, öncelikli koridor zorunlu, arkadaş seçmedi
            case "diff": case "diffask": case "same": case "force": case "idle": case "clear":
                foreach (var k in new[] { "restrictions" }) lobby.Remove(k); asked = null; lobby["canStartActivity"] = p.EndsWith("clear"); foreach (var x in lobby["members"].AsArray()) if ((string)x["puuid"] == "p1") x["firstPositionPreference"] = p.EndsWith("same") ? "MIDDLE" : "TOP";
                if (lobby["members"].AsArray().Count < 2) lobby["members"] = Members(2);
                foreach (var x in lobby["members"].AsArray()) if ((string)x["puuid"] == "p0") foreach (var k in new[] { "firstPositionPreference", "secondPositionPreference" }) x[k] = (string)lobby["localMember"][k];
                if (p.EndsWith("diff")) lobby["restrictions"] = Ban("TeamDivisionRestriction", 900, 901);
                if (p.EndsWith("diffask")) asked = new JsonArray(new JsonObject { ["queueId"] = (int)lobby["gameConfig"]["queueId"], ["eligible"] = false, ["restrictions"] = Ban("TeamDivisionRestriction", 900, 901) });
                if (p.EndsWith("force")) { lobby["gameConfig"]["shouldForceScarcePositionSelection"] = true; lobby["scarcePositions"] = new JsonArray("UTILITY", "JUNGLE"); }
                if (p.EndsWith("idle")) lobby["members"].AsArray().First(x => (string)x["puuid"] == "p1")["firstPositionPreference"] = "UNSELECTED";
                break;
            case "qsolo": lobby["members"] = Members(1); Judge(); break;
            case "qready": lobby["members"].AsArray().First(x => (string)x["puuid"] == "p1")["memberData"] = new JsonObject { ["isPlayerReady"] = "true" }; break;
            case "qmember": lobby["localMember"]["isLeader"] = false; foreach (var x in lobby["members"].AsArray()) x["isLeader"] = (string)x["puuid"] == "p1"; break;
            case "qempty": lobby["localMember"]["playerSlots"] = new JsonArray(); Judge(); break;
            case "late": session["timer"] = Timer("FINALIZATION", 2500); break;
            case "fast": fast = true; break; // gerçek günlükteki gibi: kabulden 0,28 sn sonra seçim açılır
            case "ready": phase = "ReadyCheck"; ready = new JsonObject { ["state"] = "InProgress", ["playerResponse"] = "None", ["timer"] = 1.0 }; break;
            case "planning": phase = "ChampSelect"; session = Session("PLANNING"); break;
            case "ban": session["disallowBanningTeammateHoveredChampions"] = true; session["timer"] = Timer("BAN_PICK", 27000); break;
            case "pick":
                foreach (var a in Acts().Where(a => (string)a["type"] == "ban")) { a["completed"] = true; a["isInProgress"] = false; if ((int)a["championId"] == 0) a["championId"] = 20 + (int)a["id"]; }
                var pk = Acts().First(a => (int)a["id"] == 12); pk["isInProgress"] = true; Finish(0, 86); Finish(5, 157); Finish(6, 22); session["timer"] = Timer("BAN_PICK", 27000); break;
            case "open": Acts().First(a => (int)a["id"] == 10)["isInProgress"] = true; session["timer"] = Timer("BAN_PICK", 27000); foreach (var a in Acts().Where(a => (string)a["type"] == "ban")) { a["completed"] = true; a["isInProgress"] = false; if ((int)a["championId"] == 0) a["championId"] = 20 + (int)a["id"]; } break;
            case "enemy": Finish(0, 86); foreach (var i in new[] { 15, 16 }) Acts().First(a => (int)a["id"] == i)["isInProgress"] = true; break;
            case "rest": Finish(1, 64); Finish(7, 99); Finish(8, 11); Finish(3, 51); Finish(4, 412); Finish(9, 122); session["trades"] = JsonNode.Parse("[{\"id\":51,\"cellId\":1,\"state\":\"AVAILABLE\"},{\"id\":54,\"cellId\":4,\"state\":\"AVAILABLE\"}]"); break;
            case "askchamp": session["trades"][1]["state"] = "RECEIVED"; break;
            case "ask": session["pickOrderSwaps"][1]["state"] = "RECEIVED"; break;
            case "full": canAdd = false; pages = new JsonArray(pages.Where(x => !((string)x["name"]).StartsWith("LoT ")).Select(x => x.DeepClone()).ToArray()); break;
            case "stuck": stuck = !stuck; break;
            case "game": phase = "InProgress"; session = null; started = DateTime.UtcNow.AddMinutes(-12.4); break;
            case "flip": // eklenti gibi: süre dolmadan 0,2 sn önce rengi ana kostüme döndür
                session["timer"] = Timer("FINALIZATION", 4000);
                _ = Task.Run(async () => { await Task.Delay(3800); int k = (int)Me()["selectedSkinId"]; Me()["selectedSkinId"] = 103027; await Task.Delay(200); log.Enqueue($"FLIP once={k} oyuna={(int)Me()["selectedSkinId"]}"); phase = "InProgress"; session = null; started = DateTime.UtcNow; });
                break;
            case "word": talks["f72@eu1.pvp.net"].Add(Msg("f72", "Geliyor musun?", 0)); break;
            case "words": for (int k = 0; k < 25; k++) talks["f71@eu1.pvp.net"].Add(Msg(k % 2 == 0 ? "f71" : "p0", "Deneme mesajı " + k, 0)); break;
            case "lword": talks["lobi"].Add(Msg("p1", "Hangi koridoru alıyorsun?", 0)); talks["lobi"].Add(Msg("p2", "Ben ormandayım, siz seçin", 0)); break;
            case "known": foes = new JsonArray(new[] { ("x8", 99), ("f71", 22), ("y1", 11) }.Select(x => (JsonNode)new JsonObject { ["puuid"] = x.Item1, ["championId"] = x.Item2 }).ToArray()); team = new JsonArray(new[] { ("p0", 64), ("x1", 103), ("x3", 51), ("x5", 157), ("x2", 86) }.Select(x => (JsonNode)new JsonObject { ["puuid"] = x.Item1, ["championId"] = x.Item2 }).ToArray()); break;
            case "friend": team = new JsonArray(new[] { ("p0", 64), ("p1", 103), ("x1", 51) }.Select(x => (JsonNode)new JsonObject { ["puuid"] = x.Item1, ["championId"] = x.Item2 }).ToArray()); break;
            case "home": phase = "None"; lobby = null; session = null; started = default; break;
            case "loading": phase = "InProgress"; session = null; started = default; break;
            case "mayhem": case "aramcards": case "two": // gerçek günlükteki gibi: 3 kart, 15 sn, herkes aynı anda
                phase = "ChampSelect"; session = Session("BAN_PICK"); session["queueId"] = p.EndsWith("mayhem") ? 2400 : 450; session["timer"] = Timer("BAN_PICK", 15000);
                session["actions"] = new JsonArray(new JsonArray(Enumerable.Range(0, 5).Select(i => (JsonNode)new JsonObject { ["id"] = 10 + i, ["actorCellId"] = i, ["type"] = "pick", ["championId"] = 0, ["completed"] = false, ["isInProgress"] = true, ["isAllyAction"] = true }).ToArray()));
                foreach (var k in new[] { "benchEnabled", "allowSubsetChampionPicks", "allowRerolling" }) session[k] = true; session["rerollsRemaining"] = 0; session["pickOrderSwaps"] = new JsonArray(); session["positionSwaps"] = new JsonArray();
                foreach (var x in session["myTeam"].AsArray()) { x["assignedPosition"] = ""; x["championPickIntent"] = 0; }
                cards = p.EndsWith("two") ? [103, 268] : [887, 103, 72]; break;
            case "others": // takım arkadaşları seçer, bıraktıkları sıraya düşer
                foreach (var (cell, ch, left) in new[] { (1, 74, new[] { 131 }), (0, 29, [895]), (4, 9, [427, 127]), (3, 875, [83, 233]) }) { Finish(cell, ch); foreach (var x in left) session["benchChampions"].AsArray().Add(new JsonObject { ["championId"] = x, ["isPriority"] = false }); }
                break;
            case "final": session["timer"] = Timer("FINALIZATION", 30000); session["trades"] = JsonNode.Parse("[{\"id\":50,\"cellId\":0,\"state\":\"AVAILABLE\"},{\"id\":51,\"cellId\":1,\"state\":\"AVAILABLE\"}]"); break;
            case "aram": phase = "ChampSelect"; session = Session("BAN_PICK"); session["queueId"] = 450; session["actions"] = new JsonArray(); session["benchEnabled"] = true; session["benchChampions"] = new JsonArray(new JsonObject { ["championId"] = 99 }, new JsonObject { ["championId"] = 22 }); session["allowRerolling"] = true; session["rerollsRemaining"] = 1; Me()["championId"] = 103; Me()["selectedSkinId"] = 103000; break;
        }
        await c.Response.WriteAsync(string.Join("\n", log)); return;
    }
    if (p == "/liveclientdata/activeplayername") { await c.Response.WriteAsync("\"Ben#TR1\""); return; }
    if (p == "/liveclientdata/playerlist") { if (started == default) { c.Response.StatusCode = 404; return; } await c.Response.WriteAsync("""[{"riotId":"Biri#TR1","skinID":1,"team":"CHAOS"},{"riotId":"Ben#TR1","skinID":30,"team":"ORDER"},{"riotId":"Ada#TR1","skinID":0,"team":"ORDER"},{"riotId":"Poyraz#TR1","skinID":0,"team":"CHAOS"}]"""); return; }
    if (p == "/liveclientdata/gamestats") { if (started == default) { c.Response.StatusCode = 404; return; } await c.Response.WriteAsync($"{{\"gameTime\":{(DateTime.UtcNow - started).TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}"); return; }
    if (closed) { c.Abort(); return; }
    if (c.Request.Headers.Authorization != basic) { c.Response.StatusCode = 401; return; }
    if (c.WebSockets.IsWebSocketRequest)
    {
        using var ws = await c.WebSockets.AcceptWebSocketAsync("wamp"); var buf = new byte[4096];
        while ((await ws.ReceiveAsync(buf, default)).MessageType != System.Net.WebSockets.WebSocketMessageType.Close) { }
        return;
    }
    if (p.StartsWith("/lol-game-data/assets/") && !p.EndsWith(".json"))
    {
        if (p.Contains("/v1/champion-splashes/")) { c.Response.StatusCode = 400; return; } // gerçek LoL bu adresi kaldırdı
        p = p.Replace("/ASSETS/deneme/", "/v1/champion-splashes/");
        var r = await http.GetAsync("https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/default" + p["/lol-game-data/assets".Length..].ToLowerInvariant());
        c.Response.StatusCode = (int)r.StatusCode; c.Response.ContentType = r.Content.Headers.ContentType?.ToString();
        await c.Response.Body.WriteAsync(await r.Content.ReadAsByteArrayAsync()); return;
    }
    JsonNode body = null;
    var text = await new StreamReader(c.Request.Body).ReadToEndAsync();
    if (text.Length > 0) body = JsonNode.Parse(text);
    if (m != "GET") log.Enqueue($"{m} {p} {text}");
    string output = null; int code = 200;
    lock (gate)
    {
        JsonNode res = null;
        void Fail(int s, string msg) { code = s; res = new JsonObject { ["message"] = msg }; }
        switch (m + " " + p)
        {
            case "GET /lol-gameflow/v1/gameflow-phase": res = phase; break;
            case "GET /lol-game-data/assets/v1/champion-summary.json": res = champs; break;
            case "GET /lol-game-data/assets/v1/summoner-spells.json": res = spells; break;
            case "GET /lol-perks/v1/styles": res = styles; break;
            case "GET /lol-perks/v1/perks": res = perks; break;
            case "GET /lol-game-queues/v1/queues": res = queues; break;
            case "GET /lol-lobby/v2/lobby": if (lobby is null) Fail(404, "LOBBY_NOT_FOUND"); else res = lobby; break;
            case "POST /lol-lobby/v2/lobby":
                phase = "Lobby";
                if (body["customGameLobby"] is { } custom)
                {
                    bool tr = (int?)body["queueId"] == 3140; if (((string)custom["lobbyName"]).Contains("oyun ")) { Fail(437, "INVALID_LOBBY_NAME"); break; } if (!tr && (int?)body["queueId"] != 3110 || (string)custom["configuration"]["gameMode"] != (tr ? "PRACTICETOOL" : "CLASSIC") || (int)custom["configuration"]["mapId"] != 11) { Fail(400, "INVALID_LOBBY"); break; }
                    lobby = new JsonObject { ["canStartActivity"] = true, ["members"] = Members(1), ["invitations"] = new JsonArray(), ["localMember"] = new JsonObject { ["puuid"] = "p0", ["isLeader"] = true, ["allowedInviteOthers"] = true, ["firstPositionPreference"] = "TOP", ["secondPositionPreference"] = "JUNGLE" }, ["gameConfig"] = new JsonObject { ["queueId"] = tr ? 3140 : 3110, ["isCustom"] = true, ["gameMode"] = tr ? "PRACTICETOOL" : "CLASSIC", ["showPositionSelector"] = !tr, ["maxTeamSize"] = 5, ["maxLobbySize"] = 14, ["customTeam100"] = Members(1), ["customTeam200"] = new JsonArray() } };
                    res = lobby; break;
                }
                int q = (int)body["queueId"];
                lobby = new JsonObject { ["canStartActivity"] = q == 450, ["members"] = Members(q == 420 ? 1 : q == 440 ? 3 : 5), ["localMember"] = new JsonObject { ["puuid"] = "p0", ["isLeader"] = true, ["allowedInviteOthers"] = true, ["firstPositionPreference"] = "UNSELECTED", ["secondPositionPreference"] = "UNSELECTED" }, ["gameConfig"] = new JsonObject { ["queueId"] = q, ["showPositionSelector"] = q != 450, ["maxLobbySize"] = q == 420 ? 2 : 5 } };
                if (q == 480)
                {
                    lobby["members"] = Members(2); lobby["gameConfig"]["showQuickPlaySlotSelection"] = true; lobby["gameConfig"]["showPositionSelector"] = false; lobby["gameConfig"]["gameMode"] = "SWIFTPLAY"; lobby["gameConfig"]["premadeSizeAllowed"] = true;
                    lobby["scarcePositions"] = new JsonArray("UTILITY", "JUNGLE"); lobby["popularChampions"] = new JsonArray(157);
                    lobby["localMember"]["playerSlots"] = new JsonArray(Slot(103, "MIDDLE", 103000, 14, 4, Perks), Slot(86, "TOP", 86000, 12, 4, Perks)); Judge();
                }
                res = lobby; break;
            case "PUT /lol-lobby/v1/lobby/members/localMember/player-slots": if (body.AsArray().Count != 2) { Fail(400, "BAD_SLOTS"); break; } lobby["localMember"]["playerSlots"] = body.DeepClone(); Judge(); code = 204; break;
            case "PUT /lol-lobby/v2/lobby/quickplayMemberData": lobby["localMember"]["memberData"] = body.DeepClone(); lobby["members"].AsArray().First(x => (string)x["puuid"] == "p0")["memberData"] = body.DeepClone(); code = 204; break;
            case "POST /lol-lobby/v2/eligibility/party": res = asked ?? new JsonArray(); break;
            case "GET /lol-settings/v1/account/champ-select": res = new JsonObject { ["schemaVersion"] = 1, ["data"] = new JsonObject { ["skins"] = new JsonObject { ["103"] = 103015 } } }; break;
            case "GET /lol-settings/v2/account/LCUPreferences/lol-quick-play": res = quickSaved ?? new JsonObject { ["schemaVersion"] = 1, ["data"] = new JsonObject { ["slots"] = new JsonArray(), ["slotsByQueueId"] = new JsonObject { ["490"] = new JsonArray() } } }; break;
            case "PUT /lol-settings/v2/account/LCUPreferences/lol-quick-play": quickSaved = body.DeepClone(); code = 204; break;
            case "GET /lol-client-config/v3/client-config/operational.champions.globallyDisabledChampions": res = new JsonObject { ["SWIFTPLAY"] = new JsonArray(266) }; break;
            case string x when x.StartsWith("GET /lol-champions/v1/inventories/900/480/"): res = new JsonArray(champs.AsArray().Where(k => (int)k["id"] is > 0 and < 3000).Select((k, i) => (JsonNode)new JsonObject { ["id"] = (int)k["id"], ["freeToPlay"] = i % 9 == 0, ["ownership"] = new JsonObject { ["owned"] = i % 4 != 1 || (int)k["id"] is 86 or 157, ["rental"] = new JsonObject { ["rented"] = false } } }).ToArray()); break;
            case string x when x.StartsWith("GET /lol-champions/v1/inventories/900/champions/") && x.EndsWith("/skins"):
                JsonObject Own(bool on) => new() { ["owned"] = on, ["rental"] = new JsonObject { ["rented"] = false } };
                if (!x.Contains("/103/")) { int only = int.Parse(p.Split('/')[6]); res = new JsonArray(new JsonObject { ["id"] = only * 1000, ["name"] = "Ana", ["isBase"] = true, ["ownership"] = Own(false), ["splashPath"] = $"/lol-game-data/assets/v1/champion-splashes/{only}/{only}000.jpg", ["chromas"] = new JsonArray() }); break; }
                res = new JsonArray(ahri["skins"].AsArray().Select((k, i) => (JsonNode)new JsonObject { ["id"] = (int)k["id"], ["name"] = (string)k["name"], ["isBase"] = i == 0, ["ownership"] = Own(i % 3 == 0), ["chromaPath"] = (string)k["chromaPath"], ["splashPath"] = (string)k["splashPath"], ["tilePath"] = (string)k["tilePath"],
                    ["chromas"] = new JsonArray((k["chromas"]?.AsArray() ?? []).Select((ch, j) => (JsonNode)new JsonObject { ["id"] = (int)ch["id"], ["name"] = (string)ch["name"], ["chromaPath"] = (string)ch["chromaPath"], ["colors"] = ch["colors"].DeepClone(), ["ownership"] = Own(i % 3 == 0 && j < 3) }).ToArray()) }).ToArray()); break;
            case string x when x.StartsWith("GET /lol-perks/v1/quick-play-selections/champion/"): res = JsonValue.Create(Perks.Replace("8112", "8128")); break;
            case "POST /lol-lobby/v1/lobby/custom/start-champ-select":
                if (lobby?["gameConfig"]?["isCustom"] is null) { Fail(400, "NOT_CUSTOM"); break; }
                phase = "ChampSelect"; session = Session("BAN_PICK"); session["actions"] = new JsonArray(new JsonArray(new JsonObject { ["id"] = 1, ["actorCellId"] = 2, ["type"] = "pick", ["championId"] = 0, ["completed"] = false, ["isInProgress"] = true, ["isAllyAction"] = true }));
                foreach (var k in new[] { "pickOrderSwaps", "positionSwaps", "theirTeam" }) session[k] = new JsonArray();
                session["myTeam"] = new JsonArray(session["myTeam"][2].DeepClone()); session["queueId"] = -1; session["isCustomGame"] = true;
                res = new JsonObject { ["success"] = true, ["failedPlayers"] = new JsonArray() }; break;
            case "GET /lol-lobby/v2/lobby/custom/available-bots": res = new JsonArray(new[] { 1, 3, 11, 22, 51, 53, 64, 86, 99, 103, 122, 412 }.Select(i => (JsonNode)new JsonObject { ["id"] = i, ["active"] = i != 53, ["name"] = "" + i }).ToArray()); break;
            case "POST /lol-lobby/v1/lobby/custom/bots":
                if ((string)body["teamId"] is not ("100" or "200") || !((string)body["botDifficulty"]).StartsWith("RS")) { Fail(400, "BAD_BOT"); break; }
                var gc = lobby["gameConfig"].AsObject(); var t200 = gc["customTeam" + (string)body["teamId"]].AsArray();
                if (t200.Count >= 5) { Fail(400, "TEAM_FULL"); break; }
                t200.Add(new JsonObject { ["isBot"] = true, ["botUuid"] = Guid.NewGuid().ToString(), ["botChampionId"] = (int)body["championId"], ["botDifficulty"] = (string)body["botDifficulty"], ["botPosition"] = (string)body["position"], ["summonerInternalName"] = "" });
                code = 204; break;
            case "POST /lol-lobby/v2/lobby/team/TEAM1": case "POST /lol-lobby/v2/lobby/team/TEAM2":
                string to = p[^1] == '1' ? "100" : "200"; var from = lobby["gameConfig"]["customTeam" + (to == "100" ? "200" : "100")].AsArray(); var mine = from.FirstOrDefault(x => (string)x["puuid"] == "p0");
                if (mine is not null) { from.Remove(mine); lobby["gameConfig"]["customTeam" + to].AsArray().Add(mine); } code = 204; break;
            // sohbet: Poyraz ve Defne ile yazışılmış, öbürleriyle hiç; Kapalı'ya yazmak için önce sohbet açılmalı
            case "GET /lol-chat/v1/conversations":
                res = new JsonArray(talks.Where(t => t.Key != "lobi" || lobby is not null).Select(t => (JsonNode)new JsonObject { ["id"] = t.Key == "lobi" ? "oda1@lol-parties.eu1.pvp.net" : t.Key, ["pid"] = t.Key == "lobi" ? "oda1@lol-parties.eu1.pvp.net" : t.Key, ["type"] = t.Key == "lobi" ? "customGame" : "chat", ["isMuted"] = false, ["unreadMessageCount"] = t.Value.Count(x => (string)x["fromPuuid"] != "p0" && !(bool)x["isHistorical"]), ["lastMessage"] = t.Value.LastOrDefault()?.DeepClone() }).ToArray()); break;
            case "POST /lol-chat/v1/conversations": talks[(string)body["pid"]] = new(); res = body.DeepClone(); break;
            case string x when x.Contains(" /lol-chat/v1/conversations/") && x.EndsWith("/messages"):
                var cid = Uri.UnescapeDataString(p.Split('/')[4]); if (cid.StartsWith("oda1")) cid = "lobi";
                if (!talks.TryGetValue(cid, out var talk)) { Fail(404, "RPC_ERROR"); break; }
                if (m == "POST") { if ((string)body["body"] == "hata") { Fail(500, "RPC_ERROR"); break; } talk.Add(Msg("p0", (string)body["body"], 0)); res = talk[^1].DeepClone(); }
                else res = new JsonArray(talk.Select(t => t.DeepClone()).ToArray());
                break;
            case "GET /lol-chat/v1/friends":
                JsonNode Fr(int id, string n, int ic, string av, string gs, string pr = "league_of_legends") => new JsonObject { ["summonerId"] = id, ["puuid"] = "f" + id, ["pid"] = "f" + id + "@eu1.pvp.net", ["gameName"] = n, ["icon"] = ic, ["availability"] = av, ["product"] = pr, ["lol"] = new JsonObject { ["gameStatus"] = gs } };
                res = new JsonArray(Fr(71, "Poyraz", 588, "dnd", "inGame"), Fr(72, "Defne", 3150, "chat", "outOfGame"), Fr(73, "ÇokUzunİsimliArkadaşım", 907, "away", "outOfGame"), Fr(74, "Telefondaki", 29, "mobile", ""), Fr(75, "Kapalı", 29, "offline", "", ""), Fr(76, "Bora", 4568, "chat", "hosting_NORMAL")); break;
            case "POST /lol-lobby/v2/lobby/invitations":
                lobby["invitations"] ??= new JsonArray(); foreach (var iv in body.AsArray()) lobby["invitations"].AsArray().Add(new JsonObject { ["toPuuid"] = "f" + (int)iv["toSummonerId"], ["state"] = "Pending" }); res = lobby["invitations"]; break;
            case "DELETE /lol-lobby/v2/lobby": lobby = null; phase = "None"; break;
            case "PUT /lol-lobby/v2/lobby/members/localMember/position-preferences":
                lobby["localMember"]["firstPositionPreference"] = (string)body["firstPreference"]; lobby["localMember"]["secondPositionPreference"] = (string)body["secondPreference"]; lobby["canStartActivity"] = true;
                foreach (var k in new[] { "first", "second" }) lobby["members"].AsArray().First(x => (string)x["puuid"] == "p0")[k + "PositionPreference"] = (string)body[k + "Preference"];
                break;
            case string x when x.StartsWith("GET /lol-summoner/v2/summoners/puuid/p"):
                int who = x[^1] - '0'; res = new JsonObject { ["gameName"] = new[] { "Deneme Sihirdar", "Kuzey", "ÇokUzunİsimliOyuncu", "Mira", "Ada" }[who], ["tagLine"] = "TR1", ["profileIconId"] = new[] { 4568, 588, 29, 3150, 907 }[who], ["summonerLevel"] = new[] { 312, 47, 128, 501, 30 }[who] }; break;
            case string x when x.StartsWith("GET /lol-regalia/v2/summoners/90"):
                int r = x["GET /lol-regalia/v2/summoners/90".Length] - '0'; if (r == 4) { Fail(404, "yok"); break; }
                res = new JsonObject { ["crestType"] = r is 1 or 3 ? "ranked" : "prestige", ["selectedPrestigeCrest"] = r == 0 ? 17 : 0, ["highestRankedEntry"] = new JsonObject { ["tier"] = r == 1 ? "GOLD" : "CHALLENGER" } }; break;
            case "POST /lol-lobby/v2/lobby/matchmaking/search": phase = "Matchmaking"; break;
            case "DELETE /lol-lobby/v2/lobby/matchmaking/search": phase = "Lobby"; break;
            case "GET /lol-matchmaking/v1/search": if (phase == "Matchmaking") res = new JsonObject { ["isCurrentlyInQueue"] = true, ["timeInQueue"] = 5.0, ["estimatedQueueTime"] = 95.0, ["errors"] = new JsonArray() }; else Fail(404, "none"); break;
            case "GET /lol-matchmaking/v1/ready-check": res = ready; break;
            case "POST /lol-matchmaking/v1/ready-check/accept": ready["playerResponse"] = "Accepted"; if (fast) _ = Task.Delay(280).ContinueWith(_ => new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }).GetAsync($"https://127.0.0.1:{port}/mock/mayhem")); code = 204; break;
            case "POST /lol-matchmaking/v1/ready-check/decline": ready["playerResponse"] = "Declined"; code = 204; break;
            case "GET /lol-champ-select/v1/session": if (session is null) Fail(404, "No active delegate"); else res = session; break;
            case "GET /lol-champ-select/v1/pickable-champion-ids": res = new JsonArray(champs.AsArray().Select(x => (int)x["id"]).Where(i => i > 0 && i < 3000).Select(i => (JsonNode)i).ToArray()); break;
            case "GET /lol-lobby-team-builder/champ-select/v1/subset-champion-list": if (session is null || cards.Length == 0) Fail(404, "No pickable subset"); else res = new JsonArray(cards.Select(i => (JsonNode)i).ToArray()); break;
            case "GET /lol-champ-select/v1/disabled-champion-ids": res = new JsonArray(266); break;
            case "GET /lol-champ-select/v1/bannable-champion-ids": res = new JsonArray(-1); break; // gerçek istemci "hepsi" için böyle diyor
            case "GET /lol-champ-select/v1/skin-carousel-skins":
                int cur = (int)Me()["championId"];
                res = cur != 103 ? new JsonArray() : new JsonArray(ahri["skins"].AsArray().Select((k, i) => (JsonNode)new JsonObject
                {
                    ["id"] = (int)k["id"], ["championId"] = 103, ["name"] = (string)k["name"], ["unlocked"] = i % 3 == 0, ["disabled"] = false, ["isBase"] = i == 0, ["chromaPreviewPath"] = (string)k["chromaPath"], ["splashPath"] = (string)k["splashPath"], ["tilePath"] = (string)k["tilePath"],
                    ["childSkins"] = new JsonArray((k["chromas"]?.AsArray() ?? []).Select((ch, j) => (JsonNode)new JsonObject { ["id"] = (int)ch["id"], ["championId"] = 103, ["name"] = (string)ch["name"], ["chromaPreviewPath"] = (string)ch["chromaPath"], ["colors"] = ch["colors"].DeepClone(), ["unlocked"] = i % 3 == 0 && j < 3 }).ToArray())
                }).ToArray()); break;
            case "GET /lol-champ-select/v1/session/my-selection": if (session is null) Fail(404, "NO_SESSION"); else res = Me(); break;
            case "PATCH /lol-champ-select/v1/session/my-selection": foreach (var kv in body.AsObject()) Me()[kv.Key] = kv.Value.DeepClone(); code = 204; break;
            case "POST /lol-champ-select/v1/session/my-selection/reroll": session["rerollsRemaining"] = 0; code = 204; break;
            case "GET /lol-perks/v1/pages": res = pages; break;
            case "GET /lol-summoner/v1/current-summoner": res = new JsonObject { ["puuid"] = "p0", ["summonerId"] = 900, ["gameName"] = "Deneme Sihirdar", ["profileIconId"] = 4568, ["summonerLevel"] = 312 }; break;
            case "GET /lol-game-data/assets/v1/items.json": res = items; break;
            case "GET /lol-replays/v1/rofls/path": res = Path.Combine(Path.GetDirectoryName(lockfile), "replays"); break;
            case "GET /lol-lobby/v2/received-invitations": res = invites; break;
            case "GET /lol-summoner/v1/summoners/72": res = new JsonObject { ["gameName"] = "Defne", ["profileIconId"] = 3150 }; break;
            case "GET /lol-match-history/v1/products/lol/current-summoner/matches": res = new JsonObject { ["games"] = new JsonObject { ["games"] = new JsonArray(Enumerable.Range(0, 20).Select(i => (JsonNode)Game(i, false)).ToArray()) } }; break;
            case "POST /lol-lobby-team-builder/champ-select/v1/session/quit": if (session?["isCustomGame"] is null) Fail(400, "Current champ select does not allow quitting"); else { session = null; phase = "Lobby"; code = 204; } break;
            case "POST /process-control/v1/process/quit": closed = true; File.Delete(lockfile); code = 204; break;
            case "GET /lol-gameflow/v1/session": res = new JsonObject { ["map"] = new JsonObject { ["properties"] = new JsonObject { ["suppressRunesMasteriesPerks"] = (int?)session?["queueId"] == 2400 }, ["name"] = "Sihirdar Vadisi", ["gameMode"] = "CLASSIC", ["assets"] = new JsonObject { ["ready-check-background"] = "lol-game-data/assets/content/src/leagueclient/gamemodeassets/classic_sru/img/ready-check-background.png", ["game-select-icon-hover"] = "lol-game-data/assets/content/src/leagueclient/gamemodeassets/classic_sru/img/game-select-icon-hover.png", ["game-select-icon-default"] = "lol-game-data/assets/content/src/leagueclient/gamemodeassets/classic_sru/img/game-select-icon-default.png" } }, ["gameData"] = new JsonObject { ["queue"] = new JsonObject { ["id"] = 450, ["type"] = "RANKED_SOLO_5x5", ["numPlayersPerTeam"] = 5 }, ["teamOne"] = foes.DeepClone(), ["teamTwo"] = team.DeepClone() } }; break;
            case "GET /lol-perks/v1/inventory": res = new JsonObject { ["canAddCustomPage"] = canAdd }; break;
            case "POST /lol-perks/v1/pages": if (!canAdd) { Fail(400, "Max pages reached"); break; } var np = body.DeepClone(); np["id"] = nextPage++; np["isEditable"] = true; np["isValid"] = true; np["current"] = false; pages.Add(np); res = np; break;
            case "PUT /lol-perks/v1/currentpage": foreach (var x in pages) x["current"] = (int)x["id"] == (int)body; code = 204; break;
            case var x when x.StartsWith("GET /lol-game-data/assets/v1/champions/"):
                var chId = int.Parse(Path.GetFileNameWithoutExtension(p));
                res = chId == 103 ? ahri.DeepClone() : new JsonObject { ["skins"] = new JsonArray(Enumerable.Range(0, 40).Select(n => (JsonNode)new JsonObject { ["id"] = chId * 1000 + n, ["splashPath"] = $"/lol-game-data/assets/ASSETS/deneme/{chId}/{chId * 1000 + n}.jpg" }).ToArray()) }; break;
            default:
                var s = p.Split('/');
                if (p.StartsWith("/lol-match-history/v1/games/")) res = Game((int)(long.Parse(s[^1]) - 9_100_000_000L), true);
                else if (p.StartsWith("/lol-lobby/v2/received-invitations/"))
                {
                    var iv = invites.FirstOrDefault(x => (string)x["invitationId"] == s[4]); if (iv is null) { Fail(404, "NO_INVITE"); break; }
                    invites.Remove(iv); code = 204;
                    if (s[5] == "accept") { phase = "Lobby"; lobby = new JsonObject { ["canStartActivity"] = false, ["members"] = Members(2), ["localMember"] = new JsonObject { ["puuid"] = "p1", ["isLeader"] = false, ["firstPositionPreference"] = "UNSELECTED", ["secondPositionPreference"] = "UNSELECTED" }, ["gameConfig"] = new JsonObject { ["queueId"] = 440, ["showPositionSelector"] = true, ["maxLobbySize"] = 5 } }; }
                }
                else if (p.Contains("-swaps/") && m == "POST")
                {
                    var w = session[p.Contains("champion-swaps") ? "trades" : p.Contains("pick-order") ? "pickOrderSwaps" : "positionSwaps"].AsArray().First(x => (int)x["id"] == int.Parse(s[5]));
                    var want = s[6] is "request" ? "AVAILABLE" : s[6] is "cancel" ? "SENT" : "RECEIVED";
                    if ((string)w["state"] != want) { Fail(500, "bad swap state"); break; }
                    w["state"] = s[6] == "request" ? "SENT" : "AVAILABLE"; code = 204;
                }
                else if (m == "DELETE" && p.StartsWith("/lol-lobby/v1/lobby/custom/bots/") && s.Length == 9)
                {
                    var bots = lobby["gameConfig"]["customTeam" + s[8]].AsArray(); var hit = bots.FirstOrDefault(x => (string)x["botUuid"] == s[7]);
                    if (hit is null) Fail(404, "NO_BOT"); else { bots.Remove(hit); code = 204; }
                }
                else if (p.StartsWith("/lol-champ-select/v1/session/actions/"))
                {
                    var a = Acts().First(x => (int)x["id"] == int.Parse(s[5]));
                    bool lockIn = body?["completed"] is { } done && (bool)done;
                    // Gerçek istemci .../complete çağrısını "lockIn championId: 0" yapıp sessizce yutuyor.
                    if (m != "PATCH") { code = 204; break; }
                    if (lockIn && !(bool)a["isInProgress"]) { Fail(500, "not in progress"); break; }
                    a["championId"] = (int)body["championId"];
                    if ((string)a["type"] == "pick") Me()["championPickIntent"] = (int)body["championId"];
                    if (lockIn && cards.Length > 0 && !cards.Contains((int)body["championId"])) { Fail(500, "not in subset"); break; }
                    if (lockIn && !stuck) { foreach (var x in cards.Where(x => x != (int)body["championId"])) session["benchChampions"].AsArray().Add(new JsonObject { ["championId"] = x, ["isPriority"] = false }); a["completed"] = true; a["isInProgress"] = false; if ((string)a["type"] == "pick") { int ch = (int)a["championId"]; Me()["championId"] = ch; Me()["selectedSkinId"] = ch * 1000; if (cards.Length == 0) session["timer"] = Timer("FINALIZATION", 30000); } }
                    code = 204;
                }
                else if (p.StartsWith("/lol-champ-select/v1/session/bench/swap/")) { if (cards.Length > 0 && (string)session["timer"]["phase"] == "BAN_PICK" && !cards.Contains(int.Parse(s[^1]))) { Fail(500, "wait for finalization"); break; } int old = (int)Me()["championId"]; Me()["championId"] = int.Parse(s[^1]); var bn = session["benchChampions"].AsArray(); int at = bn.IndexOf(bn.First(x => (int)x["championId"] == int.Parse(s[^1]))); bn[at] = new JsonObject { ["championId"] = old }; code = 204; }
                else if (p.StartsWith("/lol-perks/v1/pages/"))
                {
                    var pg = pages.First(x => (int)x["id"] == int.Parse(s[^1]));
                    if (m == "PUT") foreach (var kv in body.AsObject()) pg[kv.Key] = kv.Value.DeepClone();
                    res = pg;
                }
                else if (p.StartsWith("/lol-perks/v1/recommended-pages/")) res = new JsonArray(new JsonObject { ["primaryPerkStyleId"] = 8200, ["secondaryPerkStyleId"] = 8100, ["perks"] = new JsonArray(new[] { 8229, 8226, 8210, 8237, 8139, 8135, 5008, 5008, 5001 }.Select(i => (JsonNode)new JsonObject { ["id"] = i }).ToArray()) });
                else Fail(404, "unknown " + p);
                break;
        }
        if (code != 204) output = res?.ToJsonString() ?? "null";
    }
    c.Response.StatusCode = code;
    if (output is not null) { c.Response.ContentType = "application/json"; await c.Response.WriteAsync(output); }
});
File.WriteAllText(lockfile, $"LeagueClient:1234:{port}:{pass}:https");
app.Run();
