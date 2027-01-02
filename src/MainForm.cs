using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using QRCoder;

namespace LeagueAway;

/// <summary>
/// QR'ı, kodu ve durumu gösteren pencere. Arayüzü gömülü panel.html; ağa hiç açılmaz,
/// yalnızca bu pencerenin içinde "panel.local" adresinden verilir.
/// </summary>
sealed class MainForm : Form
{
    const string Rule = "League Away", Origin = "https://panel.local/";
    readonly Store _store; readonly Hub _hub; readonly int _port;
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(9, 14, 23) };
    readonly NotifyIcon _tray;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    bool _quit, _told, _ready, _wall = true;
    string _address = "", _sent = "", _qrUrl = "", _qrSvg = "";

    public MainForm(Store store, Hub hub, int port)
    {
        (_store, _hub, _port) = (store, hub, port);
        Text = "League Away";
        BackColor = Color.FromArgb(9, 14, 23);
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new(96, 96); ClientSize = new(940, 560);
        using (var ms = new MemoryStream(Program.Resource("app.ico")))
            Icon = new Icon(ms, 64, 64);
        Controls.Add(_web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Göster", null, (_, _) => Reveal());
        menu.Items.Add("Çıkış", null, (_, _) => { _quit = true; Close(); });
        _tray = new NotifyIcon { Icon = new Icon(Icon, SystemInformation.SmallIconSize), Text = "League Away", Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => Reveal();

        NetworkChange.NetworkAddressChanged += OnNetwork;
        _timer.Tick += (_, _) => Push();
        LoadAddress(); _ = CheckFirewall(); _ = StartWeb();
        _timer.Start();
    }

    // ---------- arayüz ----------

    async Task StartWeb()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_store.Dir, "pencere"));
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or DllNotFoundException or UnauthorizedAccessException) { Fallback(); return; }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsNonClientRegionSupportEnabled = true; // üst kısımdan sürüklenebilsin
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Serve;
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) => OnMessage(e.TryGetWebMessageAsString());
        core.Navigate(Origin);
    }

    async void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var wait = e.GetDeferral();
        var env = _web.CoreWebView2.Environment;
        var uri = new Uri(e.Request.Uri);
        (byte[] data, string type)? file = null;
        if (uri.AbsolutePath == "/") file = (Program.Resource("panel.html"), "text/html; charset=utf-8");
        else if (uri.AbsolutePath == "/icon.png") file = (Program.Resource("icon.png"), "image/png");
        else if (uri.AbsolutePath == "/bg.jpg") file = (Program.Resource("bg.jpg"), "image/jpeg");
        else if (uri.AbsolutePath == "/img" && uri.Query.StartsWith("?p=", StringComparison.Ordinal)) file = await _hub.Image(Uri.UnescapeDataString(uri.Query[3..]));
        e.Response = file is { } f
            ? env.CreateWebResourceResponse(new MemoryStream(f.data), 200, "OK", "Content-Type: " + f.type)
            : env.CreateWebResourceResponse(null, 404, "Not Found", "");
    }

    void OnMessage(string cmd)
    {
        switch (cmd)
        {
            case "ready": _ready = true; _sent = ""; break;
            case "min": WindowState = FormWindowState.Minimized; break;
            case "close": Close(); break;
            case "wall": AllowFirewall(); break;
            case "renew": _store.NewToken(); _hub.DropPhones(); break;
        }
        Push();
    }

    void Push()
    {
        if (!_ready || _web.CoreWebView2 is null) return;
        var url = _address.Length > 0 ? $"http://{_address}/#{_store.Token}" : "";
        if (url != _qrUrl) (_qrUrl, _qrSvg) = (url, url.Length > 0 ? Qr(url) : "");
        var state = JsonNode.Parse(_hub.State);
        int champ = Num(state?["cs"]?["champion"]);
        if (champ == 0 && state?["cs"]?["mode"]?.ToString() != "ban") champ = Num(state?["cs"]?["selected"]);
        var name = champ == 0 ? null : (_hub.Static?["champions"] as JsonArray)?.FirstOrDefault(c => Num(c?["id"]) == champ)?["name"]?.ToString();
        var json = new JsonObject
        {
            ["code"] = _store.Code, ["qr"] = _qrSvg, ["address"] = _address, ["wall"] = _wall, ["phones"] = _hub.PhoneCount,
            ["lol"] = _hub.LolConnected, ["phase"] = state?["phase"]?.ToString(), ["champ"] = champ, ["name"] = name
        }.ToJsonString();
        if (json == _sent) return;
        _sent = json;
        _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    static int Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? (int)d : 0;

    // Anahtar # işaretinden sonra: tarayıcı bu kısmı ağ üzerinden göndermez.
    static string Qr(string url)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(4, "#0b1320", "#f1ece0", true, SvgQRCode.SizingMode.ViewBoxAttribute);
    }

    /// <summary>WebView2 yoksa (çok eski Windows) bağlanmak için gereken en az bilgi.</summary>
    void Fallback()
    {
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        Controls.Clear();
        Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 28), Text = _store.Code + "\n" + _address });
    }

    // ---------- ağ ----------

    void OnNetwork(object? s, EventArgs e) { if (IsHandleCreated && !IsDisposed) BeginInvoke(LoadAddress); }

    void LoadAddress()
    {
        // Ağ geçidi olan bağlantı (gerçek Wi-Fi/Ethernet) sanal adaptörlerin önüne geçsin.
        var ip = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties())
            .SelectMany(p => p.UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !u.Address.ToString().StartsWith("169.254."))
                .Select(u => (Ip: u.Address.ToString(), Gate: p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))))
            .OrderByDescending(x => x.Gate).Select(x => x.Ip).FirstOrDefault();
        _address = ip is null ? "" : $"{ip}:{_port}";
        Push();
    }

    async Task CheckFirewall()
    {
        var output = await Task.Run(() =>
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{Rule}\" verbose")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return text;
            }
            catch (Win32Exception) { return ""; }
        });
        if (IsDisposed) return;
        _wall = output.Contains(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        Push();
    }

    async void AllowFirewall()
    {
        var exe = Application.ExecutablePath;
        // Windows'un kendi sorusuna "iptal" denmişse bu exe için bir engelleme kuralı oluşur; önce onu kaldırıyoruz.
        var cmd = $"/c \"netsh advfirewall firewall delete rule name=all dir=in program=\"{exe}\" & " +
                  $"netsh advfirewall firewall add rule name=\"{Rule}\" dir=in action=allow program=\"{exe}\" protocol=TCP remoteip=localsubnet profile=any\"";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", cmd) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            if (p is not null) await p.WaitForExitAsync();
        }
        catch (Win32Exception) { return; } // yönetici izni verilmedi
        await CheckFirewall();
    }

    // ---------- pencere ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2, line = 0x503A2A; // yuvarlak köşe, ince çerçeve (BGR)
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        _ = DwmSetWindowAttribute(Handle, 34, ref line, sizeof(int));
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ClientSize = new(940 * DeviceDpi / 96, 560 * DeviceDpi / 96);
        CenterToScreen();
    }

    // Çerçevesiz pencerede gölge ve görev çubuğundan küçültme.
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ClassStyle |= 0x20000; p.Style |= 0x20000; return p; }
    }

    void Reveal() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!_told) { _told = true; _tray.ShowBalloonTip(4000, "League Away açık", "Kapatmak için simgeye sağ tıkla.", ToolTipIcon.Info); }
            return;
        }
        NetworkChange.NetworkAddressChanged -= OnNetwork;
        _timer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosing(e);
    }
}
