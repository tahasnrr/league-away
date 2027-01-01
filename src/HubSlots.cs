using System.Text.Json.Nodes;

namespace LeagueAway;

/// <summary>Tam Gaz'da sıraya girmeden yapılan iki seçim ve lobideki "sıraya giremezsin" uyarıları. Kurallar LoL istemcisinin kendi lobi kodundan.</summary>
public sealed partial class Hub
{
    // ---------- Tam Gaz seçimleri ----------
    const int Flash = 4, Ghost = 6, Heal = 7, Smite = 11;
    static readonly Dictionary<string, int> LaneSpell = new() { ["TOP"] = 12, ["JUNGLE"] = Smite, ["MIDDLE"] = 14, ["BOTTOM"] = Heal, ["UTILITY"] = 3 };

    int _poolFor; long _poolUntil; JsonArray? _pool;
    readonly Dictionary<int, (long until, JsonArray list)> _ownSkins = new();

    static IEnumerable<JsonNode> Ids(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonNode>();

    async Task<JsonObject> QuickState(Lcu lcu, JsonNode lobby)
    {
        var skins = new JsonObject();
        var slots = new JsonArray();
        foreach (var s in Ids(lobby["localMember"]?["playerSlots"]))
        {
            int champ = I(s, "championId");
            if (champ > 0 && !skins.ContainsKey(champ.ToString())) skins[champ.ToString()] = (await OwnSkins(lcu, champ))?.DeepClone();
            slots.Add(new JsonObject
            {
                ["champion"] = champ, ["pos"] = S(s, "positionPreference"), ["skin"] = I(s, "skinId"),
                ["spells"] = new JsonArray(I(s, "spell1"), I(s, "spell2")), ["runes"] = Runes(S(s, "perks"))
            });
        }
        return new JsonObject { ["slots"] = slots, ["skins"] = skins, ["pool"] = (await Pool(lcu, lobby))?.DeepClone(), ["hot"] = lobby["popularChampions"]?.DeepClone() };
    }

    static JsonObject? Runes(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject p && p["perkIds"] is JsonArray { Count: > 0 } ids
                ? new JsonObject { ["primary"] = I(p, "perkStyle"), ["sub"] = I(p, "perkSubStyle"), ["perks"] = ids.DeepClone() } : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    static bool Entitled(JsonNode? x)
    {
        var o = x?["ownership"];
        return o is null || B(o, "owned") || B(o["rental"], "rented") || B(o, "loyaltyReward") || B(o, "xboxGPReward") || B(x, "freeToPlay");
    }

    async Task<string> SummonerId(Lcu lcu)
    {
        if (S(_me, "summonerId").Length == 0) _me = await lcu.TryGet("/lol-summoner/v1/current-summoner");
        return S(_me, "summonerId");
    }

    /// <summary>Bu sırada oynayabildiğin şampiyonlar; alınamazsa null (telefon hepsini gösterir, son sözü LoL söyler).</summary>
    async Task<JsonArray?> Pool(Lcu lcu, JsonNode lobby)
    {
        int queue = I(lobby["gameConfig"], "queueId");
        if (_poolFor == queue && _poolUntil > Environment.TickCount64) return _pool;
        var all = await lcu.TryGet($"/lol-champions/v1/inventories/{await SummonerId(lcu)}/{queue}/champions-minimal-per-queue") as JsonArray;
        var type = S((await lcu.TryGet("/lol-gameflow/v1/session"))?["gameData"]?["queue"], "type");
        var off = await lcu.TryGet("/lol-client-config/v3/client-config/operational.champions.globallyDisabledChampions");
        var gone = new[] { S(lobby["gameConfig"], "gameMode"), type }.Where(k => k.Length > 0).SelectMany(k => Ids(off is JsonObject ? off[k] : null)).Select(x => x.ToString()).ToHashSet();
        var ids = Ids(all).Where(Entitled).Select(c => I(c, "id")).Where(i => i is > 0 and < 3000 && !gone.Contains(i.ToString())).ToList();
        _poolFor = queue; _poolUntil = Environment.TickCount64 + (ids.Count > 0 ? 300_000 : 5_000);
        return _pool = ids.Count > 0 ? new JsonArray(ids.Select(i => (JsonNode)i).ToArray()) : null;
    }

    /// <summary>Şampiyonun hesapta olan kostümleri ve renkleri, seçim ekranındakiyle aynı biçimde.</summary>
    async Task<JsonArray?> OwnSkins(Lcu lcu, int champ)
    {
        if (_ownSkins.TryGetValue(champ, out var had) && had.until > Environment.TickCount64) return had.list;
        if (await lcu.TryGet($"/lol-champions/v1/inventories/{await SummonerId(lcu)}/champions/{champ}/skins") is not JsonArray { Count: > 0 } all) return null;
        var list = new JsonArray(all.Where(k => !B(k, "disabled")).Select(k =>
        {
            var o = Copy(k, "id", "name", "splashPath", "tilePath");
            o["unlocked"] = B(k, "isBase") || Entitled(k);
            o["chromaPreviewPath"] = k!["chromaPath"]?.DeepClone();
            o["chromas"] = new JsonArray(Ids(k["chromas"]).Where(c => !B(c, "disabled") && Entitled(c)).Select(c =>
            {
                var x = Copy(c, "id", "name", "shortName", "colors");
                x["unlocked"] = true; x["chromaPreviewPath"] = c["chromaPath"]?.DeepClone();
                return (JsonNode)x;
            }).ToArray());
            return (JsonNode)o;
        }).Where(o => B(o, "unlocked") || Ids(o["chromas"]).Any()).ToArray());
        if (_ownSkins.Count > 40) _ownSkins.Clear();
        _ownSkins[champ] = (Environment.TickCount64 + 300_000, list);
        return list;
    }

    /// <summary>İki seçimden birini değiştirir: şampiyon, koridor, kostüm, büyüler, rün ya da ikisinin yerini.</summary>
    async Task SetSlot(Lcu lcu, JsonObject a)
    {
        var lobby = await lcu.Get("/lol-lobby/v2/lobby");
        if (!B(lobby?["gameConfig"], "showQuickPlaySlotSelection")) throw new LcuException(409, "Bu modda önceden seçim yapılmıyor.");
        if ((await lcu.Get("/lol-gameflow/v1/gameflow-phase"))?.ToString() != "Lobby") throw new LcuException(409, "Seçimi değiştirmek için aramayı durdur.");
        var slots = Ids(lobby!["localMember"]?["playerSlots"]).Select(s => (JsonObject)s.DeepClone()).ToList();
        while (slots.Count < 2)
            slots.Add(new JsonObject { ["championId"] = 0, ["positionPreference"] = "UNSELECTED", ["skinId"] = 0, ["spell1"] = 0, ["spell2"] = 0, ["perks"] = "" });
        int at = I(a, "at");
        if (at is not (0 or 1)) throw new FormatException();
        var me = slots[at]; var other = slots[1 - at];
        var was = new JsonArray(slots.Select(s => (JsonNode)s.DeepClone()).ToArray()).ToJsonString();

        if (B(a, "swap")) slots.Reverse();
        else if (I(a, "champion") is > 0 and var champ && champ != I(me, "championId"))
        {
            // Çok tercih edilen şampiyon iki seçimde birden olamaz; LoL de böyle durumda ikisinin yerini değiştiriyor.
            if (champ == I(other, "championId") && Ids(lobby["popularChampions"]).Any(x => x.ToString() == champ.ToString())) slots.Reverse();
            else
            {
                me["championId"] = champ;
                var last = I((await lcu.TryGet("/lol-settings/v1/account/champ-select"))?["data"]?["skins"], champ.ToString());
                me["skinId"] = last / 1000 == champ ? last : champ * 1000;
                // LoL bu şampiyon ve koridor için son kullanılan ya da önerilen rünü kendisi veriyor.
                if (Lanes.Contains(S(me, "positionPreference")))
                    me["perks"] = await lcu.TryGet($"/lol-perks/v1/quick-play-selections/champion/{champ}/position/{S(me, "positionPreference")}") switch
                    { JsonValue v => v.ToString(), JsonObject o => o.ToJsonString(), _ => "" };
                if (I(me, "spell1") == 0 || I(me, "spell2") == 0) { me["spell1"] = Flash; me["spell2"] = LaneSpell.GetValueOrDefault(S(me, "positionPreference"), Heal); }
            }
        }
        else if (S(a, "pos") is { Length: > 0 } pos)
        {
            if (!Lanes.Contains(pos)) throw new FormatException();
            if (S(other, "positionPreference") == pos) other["positionPreference"] = S(me, "positionPreference");
            me["positionPreference"] = pos;
            foreach (var s in slots) FixSmite(s);
        }
        else if (I(a, "skin") is > 0 and var skin) me["skinId"] = skin;
        else if (I(a, "spell1") > 0 && I(a, "spell2") > 0)
        {
            if (S(me, "positionPreference") == "JUNGLE" && I(a, "spell1") != Smite && I(a, "spell2") != Smite) throw new LcuException(409, "Ormanda Çarp zorunlu.");
            me["spell1"] = I(a, "spell1"); me["spell2"] = I(a, "spell2");
        }
        else if (a["perks"] is JsonArray)
        {
            var r = RuneBody(a);
            me["perks"] = new JsonObject { ["perkIds"] = r["selectedPerkIds"]!.DeepClone(), ["perkStyle"] = I(a, "primary"), ["perkSubStyle"] = I(a, "sub") }.ToJsonString();
        }

        var body = new JsonArray(slots.Select(s => (JsonNode)s).ToArray());
        if (body.ToJsonString() == was) return;
        await lcu.Send(HttpMethod.Put, "/lol-lobby/v1/lobby/members/localMember/player-slots", body);
        await Remember(lcu, I(lobby["gameConfig"], "queueId"), body);
    }

    static void FixSmite(JsonObject s)
    {
        int a = I(s, "spell1"), b = I(s, "spell2");
        bool jungle = S(s, "positionPreference") == "JUNGLE";
        if (jungle && a != Smite && b != Smite) s[a == Flash ? "spell2" : "spell1"] = Smite;
        else if (!jungle && (a == Smite || b == Smite))
            s[a == Smite ? "spell1" : "spell2"] = new[] { LaneSpell.GetValueOrDefault(S(s, "positionPreference"), Heal), Heal, Flash, Ghost }.First(x => x != a && x != b);
    }

    /// <summary>LoL son seçimini hesap ayarlarında tutup yeni lobide hazır getiriyor; telefondan seçince de öyle olsun.</summary>
    static async Task Remember(Lcu lcu, int queue, JsonArray slots)
    {
        const string path = "/lol-settings/v2/account/LCUPreferences/lol-quick-play";
        try
        {
            if (await lcu.Get(path) is not JsonObject had || had["data"] is not JsonObject old) return; // ayar okunamadıysa üstüne yazma
            var data = (JsonObject)old.DeepClone();
            if (data["slotsByQueueId"] is not JsonObject per) data["slotsByQueueId"] = per = new JsonObject();
            per[queue.ToString()] = slots.DeepClone();
            await lcu.Send(HttpMethod.Put, path, new JsonObject { ["schemaVersion"] = I(had, "schemaVersion") is > 0 and var v ? v : 1, ["data"] = data });
        }
        catch (Exception e) when (e is LcuException or HttpRequestException or OperationCanceledException) { } // seçim yapıldı, hatırlanması şart değil
    }

    static bool Ready(JsonNode? m) => S(m?["memberData"], "isPlayerReady").Equals("true", StringComparison.OrdinalIgnoreCase);
    static Task SetReady(Lcu lcu, bool on) => lcu.Send(HttpMethod.Put, "/lol-lobby/v2/lobby/quickplayMemberData", new JsonObject { ["isPlayerReady"] = on ? "true" : null });

    /// <summary>Tam Gaz'da arkadaşlarla sıraya girerken lider de kendini hazır işaretliyor; öbür modlarda doğrudan aranır.</summary>
    static async Task Search(Lcu lcu)
    {
        var lobby = await lcu.TryGet("/lol-lobby/v2/lobby");
        if (B(lobby?["gameConfig"], "showQuickPlaySlotSelection") && Ids(lobby!["members"]).Count() > 1) { await SetReady(lcu, true); await Task.Delay(1000); }
        await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/lobby/matchmaking/search");
    }

    static async Task StopSearch(Lcu lcu)
    {
        await lcu.Send(HttpMethod.Delete, "/lol-lobby/v2/lobby/matchmaking/search");
        var lobby = await lcu.TryGet("/lol-lobby/v2/lobby");
        if (B(lobby?["gameConfig"], "showQuickPlaySlotSelection") && Ready(lobby!["localMember"])) await SetReady(lcu, false);
    }

    // ---------- sıraya girmeyi engelleyenler ----------
    string _askedKey = ""; long _askedUntil; JsonArray? _asked;

    /// <summary>LoL'ün lobide gösterdiği uyarı; sıraya girmeye engel yoksa null.</summary>
    async Task<string?> Blocker(Lcu lcu, JsonNode lobby)
    {
        var cfg = lobby["gameConfig"];
        if (B(cfg, "isCustom")) return null;
        var members = Ids(lobby["members"]).ToList();
        var my = S(lobby["localMember"], "puuid");
        bool quick = B(cfg, "showQuickPlaySlotSelection"), roles = B(cfg, "showPositionSelector") && !quick, can = B(lobby, "canStartActivity");
        static bool None(JsonNode? m) => S(m, "firstPositionPreference") is "" or "UNSELECTED";

        async Task<string> Names(Func<JsonNode, bool> which)
        {
            var list = new List<string>();
            foreach (var m in members.Where(which)) if (S(await Person(lcu, m), "name") is { Length: > 0 } n) list.Add(n);
            return string.Join(", ", list);
        }

        var found = Ids(lobby["restrictions"]).ToList();
        // Derece farkı lobi kaydında yazmazsa istemci gibi sorulur; grup aynı kaldıkça bir kez.
        int queue = I(cfg, "queueId");
        if (!can && found.Count == 0 && members.Count > 1 && queue is 420 or 440)
        {
            var key = queue + ":" + string.Join(",", members.Select(m => S(m, "puuid") + S(m, "firstPositionPreference") + S(m, "secondPositionPreference")).Order());
            if (key != _askedKey || _askedUntil < Environment.TickCount64)
            {
                _askedKey = key; _askedUntil = Environment.TickCount64 + 5_000;
                try { _asked = await lcu.Send(HttpMethod.Post, "/lol-lobby/v2/eligibility/party") as JsonArray; } catch (LcuException) { _asked = null; }
            }
            found = Ids(Ids(_asked).FirstOrDefault(e => I(e, "queueId") == queue && !B(e, "eligible"))?["restrictions"]).ToList();
        }

        if (roles && !found.Any(r => Rank(S(r, "restrictionCode")) == 1))
        {
            if (None(lobby["localMember"])) return null; // tuşta zaten "Rol seç" yazıyor
            if (!can && await Names(None) is { Length: > 0 } idle) return idle + " daha rol seçmedi.";
        }

        foreach (var r in found.OrderBy(r => Rank(S(r, "restrictionCode"))))
        {
            var hit = Ids(r["summonerIds"]).Concat(Ids(r["puuids"])).Select(x => x.ToString()).ToHashSet();
            bool Hit(JsonNode m) => hit.Contains(S(m, "summonerId")) || hit.Contains(S(m, "puuid"));
            bool mine = hit.Count == 0 || members.Any(m => S(m, "puuid") == my && Hit(m));
            var who = await Names(Hit); var args = r["restrictionArgs"];
            string Each(string me, string them) => mine ? me : who + " " + them;
            return S(r, "restrictionCode").ToLowerInvariant() switch
            {
                "teamdivisionrestriction" => "Aranızdaki derece farkı çok fazla, birlikte sıraya giremezsiniz.",
                "teamskillrestriction" => "Gruptan birinin beceri düzeyi birlikte oynamak için fazla yüksek.",
                "uniqueprimarypositionrestriction" or "qpnonuniqueprimaryslotrestriction" or "qpnonuniqueprimaryslotpositionrestriction" or "qppartypositioncoveragerestriction"
                    => "Birinci koridorlarınız aynı, farklı koridor seçin.",
                "qpnonuniqueprimaryslotchampionrestriction" or "qppartychampioncoveragerestriction" => "Birinci şampiyonlarınız aynı, farklı şampiyon seçin.",
                "qpplayerscarcepositioncoveragerestriction" => Each("En az bir öncelikli koridor seç.", "öncelikli koridor seçmeli."),
                "qpinsufficientplayerchampioncoveragepopularchampion" => Each("Bu şampiyon çok tercih ediliyor, diğer seçimin farklı olmalı.", "iki farklı şampiyon seçmeli."),
                "qpplayerpositioncoveragerestriction" => Each("İki seçimin koridoru farklı olmalı.", "iki farklı koridor seçmeli."),
                "qpplayerchampioncoveragerestriction" => Each("İki seçimin şampiyonu farklı olmalı.", "iki farklı şampiyon seçmeli."),
                "qpinvalidchampionselectionrestriction" => Each("Seçtiğin şampiyon şu an oynanamıyor.", "oynanabilir bir şampiyon seçmeli."),
                "qpinvalidpositionselectionrestriction" or "qpinvalidnumberofplayerslotsrestriction" => quick ? Each("Şampiyonunu ve koridorunu seç.", "daha seçim yapmadı.") : "Herkes koridorunu seçmeli.",
                "qpscarcepositionsnotavailablerestriction" => "LoL’ün Tam Gaz bağlantısı koptu, lobiyi yeniden kur.",
                "teammaxsizerestriction" or "teamhighmmrmaxsizerestriction" or "teamsizerestriction" => "Bu mod için grubunuz uygun büyüklükte değil.",
                "teamminsizerestriction" => $"Bu mod için en az {args?["teamMinSizeRestriction"]} kişi gerekiyor.",
                "playerminlevelrestriction" or "playerlevelrestriction" => Each("Seviyen bu mod için yetmiyor.", "bu mod için yeterli seviyede değil."),
                "playeravailablechampionrestriction" => Each("Bu mod için yeterli şampiyonun yok.", "yeterli şampiyona sahip değil."),
                "playerbannedrestriction" or "playertimedrestriction" or "playerqueuesuspendedrestriction" or "playerrankedsuspensionrestriction"
                    or "playergamebasedrankrestriction" or "playertimebasedrankrestriction" => Each("Hesabındaki kısıtlama yüzünden bu modu oynayamazsın.", "kısıtlama yüzünden bu modu oynayamıyor."),
                "gameversionmismatch" or "gameversionmissing" or "gameversionnotsupported" => Each("Oyunun sürümü güncel değil.", "oyununu güncellemeli."),
                "queuedisabled" or "queueunsupported" => "Bu mod şu an kapalı.",
                _ => who.Length > 0 && !mine ? who + " bu modda sıraya giremiyor." : "LoL şu an sıraya girmenize izin vermiyor."
            };
        }

        if (cfg?["premadeSizeAllowed"] is JsonValue && !B(cfg, "premadeSizeAllowed"))
            return Ids(cfg["allowablePremadeSizes"]).Select(x => x.ToString()).ToList() is ["5"] ? "Bu mod için 5 kişi olmalısınız." : $"{members.Count} kişilik grupla bu moda girilmiyor.";
        if (quick && B(lobby["localMember"], "isLeader") && await Names(m => S(m, "puuid") != my && !Ready(m)) is { Length: > 0 } late) return late + " daha hazır değil.";
        if (!can && roles) return B(cfg, "shouldForceScarcePositionSelection") ? "Birinci koridorlarınız aynı, farklı koridor seçin." : "Takımda daha farklı koridorlar seçmelisiniz.";
        return null;
    }

    static int Rank(string code) => code.StartsWith("QP", StringComparison.OrdinalIgnoreCase) ? 0 : code.Equals("TeamDivisionRestriction", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
}
