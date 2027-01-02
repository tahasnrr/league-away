<div align="center">

<img src="docs/simge.png" width="120" alt="">

# League Away

**Sıradayken masada beklemene gerek yok.**<br>
League of Legends istemcini telefonundan yönet.

<img src="docs/ekranlar.png" width="860" alt="Bağlanma, mod seçimi, maç kabulü, şampiyon seçimi ve takım ekranı">
<img src="docs/ekranlar2.png" width="860" alt="Tam Gaz seçimleri, arkadaş daveti, kapalı ve açılmış ARAM kartları">

</div>

## Neler yapabilirsin

- Mod seç, sıraya gir, maçı kabul et
- Arkadaşlarını davet et, gelen davete telefondan katıl
- Arkadaşlarınla ve lobidekilerle yazış
- Antrenman kur, bot ekle
- Maçı otomatik kabul et ya da telefonun kilitliyken gelen bildirimden yanıtla
- Son 20 maçına bak, oyundayken bile
- Bu maçta son 10 maçından tanıdık bir yabancı var mı, gör
- Şampiyon yasakla, seç ve takas et
- Rünlerini, büyülerini, kostümünü ve rengini ayarla

## Kurulum

Dosyaların hepsi [Sürümler](../../releases/latest) sayfasında.

| | |
|---|---|
| **Bilgisayar** | `LeagueAway.exe` dosyasını aç, sorarsa güvenlik duvarına izin ver. |
| **Android** | `LeagueAway.apk` dosyasını telefona kur. |
| **iPhone** | `LeagueAway.ipa` dosyasını [Sideloadly](https://sideloadly.io) ile kendi Apple hesabınla yükle. Ücretsiz hesapta 7 günde bir yenilenir. |

Telefonu bilgisayarla aynı Wi-Fi'a bağla, uygulamada **QR okut**'a bas. Bunu bir kez yapman yeterli.

> Bilgisayarda [.NET 11](https://dotnet.microsoft.com/download/dotnet/11.0) kurulu olmalı: Desktop Runtime ve ASP.NET Core Runtime.

## Güvenlik

Telefon ve bilgisayar yalnızca kendi ağında konuşur, araya bir sunucu girmez. LoL şifren istenmez, oyunun belleğine dokunulmaz.

<details>
<summary>Geliştiriciler için</summary>

- `src/`: bilgisayar programı (C#, WinForms, Kestrel) ve telefon arayüzü (`src/wwwroot`)
- `mobile/`: Android ve iPhone uygulamaları, GitHub Actions'ta derlenir
- `tests/MockLcu/`: maça girmeden denemek için sahte istemci

```
dotnet publish src -c Release -p:PublishSingleFile=true -o dist
```

Ayarlar `%APPDATA%\LeagueAway` klasöründe durur.

</details>

---

<sub>League Away, Riot Games tarafından onaylanmamıştır ve Riot Games'in ya da League of Legends'ın resmî görüşlerini yansıtmaz. League of Legends ve Riot Games, Riot Games, Inc.'in ticari markalarıdır.</sub>
