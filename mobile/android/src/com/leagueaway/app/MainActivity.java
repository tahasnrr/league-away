package com.leagueaway.app;

import android.Manifest;
import android.app.Activity;
import android.content.Context;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Bundle;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONObject;

/** Bilgisayarı ağda bulur, kodla eşleşir ve arayüzünü tam ekran açar. */
public class MainActivity extends Activity {
    static final String CONNECT = "file:///android_asset/connect.html";
    static final int PORT = 8777;
    /** Bilgisayardaki QR: http://adres:port/#anahtar */
    static final Pattern LINK = Pattern.compile("http://(\\d{1,3}(?:\\.\\d{1,3}){3}:\\d{2,5})/#([0-9a-zA-Z]{8,64})");

    WebView web;
    SharedPreferences prefs;
    final ExecutorService worker = Executors.newSingleThreadExecutor();
    volatile int job;                 // yeni istek gelince eskisinin sonucu yok sayılır
    volatile String allowed = "";     // açılmasına izin verilen tek adres
    boolean skipSaved;
    Scanner scanner;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences("lot", MODE_PRIVATE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        web = new WebView(this);
        web.setBackgroundColor(0xff090e17);
        web.setOverScrollMode(WebView.OVER_SCROLL_NEVER);
        web.getSettings().setJavaScriptEnabled(true);
        web.getSettings().setDomStorageEnabled(true);
        web.getSettings().setTextZoom(100);
        web.addJavascriptInterface(new Bridge(), "LoTNative");
        web.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                Uri u = r.getUrl();
                return !(CONNECT.equals(u.toString()) || ("http".equals(u.getScheme()) && allowed.equals(u.getAuthority())));
            }
            /** Android belleği boşaltmak için sayfanın sürecini kapatırsa uygulama da kapanmasın, sayfa yeniden kurulsun. */
            @Override public boolean onRenderProcessGone(WebView v, android.webkit.RenderProcessGoneDetail d) { job++; recreate(); return true; }
            @Override public void onReceivedError(WebView v, WebResourceRequest r, WebResourceError e) {
                if (r.isForMainFrame()) showConnect(true);
            }
        });
        setContentView(web);
        web.loadUrl(CONNECT);
    }

    @Override public void onBackPressed() { if (scanner != null) scanner.finish(null); else moveTaskToBack(true); }

    /** Uygulama arkaya geçince maç bildirimi için dinlemeye başla, öne gelince bırak. */
    @Override protected void onStop() {
        super.onStop();
        if (!isFinishing() && !allowed.isEmpty() && !prefs.getString("token", "").isEmpty()) try { WatchService.start(this); } catch (RuntimeException ignored) { }
    }
    @Override protected void onStart() { super.onStart(); WatchService.stop(); }

    @Override protected void onPause() { super.onPause(); if (scanner != null) scanner.finish(null); }

    @Override protected void onDestroy() { job++; worker.shutdownNow(); web.destroy(); super.onDestroy(); }

    class Bridge {
        @JavascriptInterface public void post(String json) {
            try {
                JSONObject m = new JSONObject(json);
                String cmd = m.optString("cmd");
                runOnUiThread(() -> {
                    switch (cmd) {
                        case "ready": if (skipSaved || prefs.getString("token", "").isEmpty()) event("code", false); else resume(); break;
                        case "code": withCode(m.optString("code"), m.optString("host")); break;
                        case "scan": scan(true); break;
                        case "start": showConnect(false); break;
                        case "reset": prefs.edit().remove("token").apply(); showConnect(true); break;
                        case "buzz": buzz(m.optBoolean("strong")); break;
                    }
                });
            } catch (org.json.JSONException ignored) { }
        }
    }

    void scan(boolean ask) {
        if (scanner != null) return;
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            if (ask) requestPermissions(new String[]{Manifest.permission.CAMERA}, 1); else event("nocamera", false);
            return;
        }
        scanner = new Scanner(this, text -> {
            Scanner old = scanner; scanner = null;
            web.post(() -> ((ViewGroup) old.getParent()).removeView(old));
            if ("".equals(text)) event("nocamera", false);
            Matcher m = text == null ? null : LINK.matcher(text);
            if (m == null || !m.matches() || !isPrivate(m.group(1))) return;
            buzz(false);
            prefs.edit().putString("host", m.group(1)).putString("token", m.group(2)).apply();
            resume();
        });
        addContentView(scanner, new ViewGroup.LayoutParams(-1, -1));
    }

    @Override public void onRequestPermissionsResult(int code, String[] names, int[] results) {
        if (code == 1 && results.length > 0) scan(false);
    }

    void showConnect(boolean skip) { job++; skipSaved = skip; web.loadUrl(CONNECT); }

    void event(String state, boolean saved) { web.evaluateJavascript("lotEvent('" + state + "'," + saved + ")", null); }

    /** Kayıtlı bilgisayara dön; adresi değişmişse ağda yeniden ara. */
    void resume() {
        int id = ++job;
        String token = prefs.getString("token", ""), host = prefs.getString("host", "");
        event("searching", true);
        worker.execute(() -> {
            String body = "{\"token\":\"" + token + "\"}";
            boolean refused = false;
            for (int round = 0; round < 3 && id == job; round++) {
                List<String> hosts = new ArrayList<>();
                if (round == 0 && isPc(host, 2500)) hosts.add(host); else hosts.addAll(search());
                for (String h : hosts) {
                    int code = request(h, "/api/pair", body, 4000).code;
                    if (code == 204) { open(id, h, token); return; }
                    if (code == 401) refused = true;
                }
                if (refused) break;
            }
            if (refused) prefs.edit().remove("token").apply();
            finish(id, refused ? "code" : "notfound");
        });
    }

    void withCode(String code, String manual) {
        if (!code.matches("\\d{6}")) return;
        int id = ++job;
        event("searching", false);
        worker.execute(() -> {
            List<String> hosts = new ArrayList<>();
            if (!manual.isEmpty()) { String h = manual.contains(":") ? manual : manual + ":" + PORT; if (h.matches("[0-9.]+:\\d+") && isPrivate(h) && isPc(h, 3000)) hosts.add(h); }
            else for (int round = 0; round < 3 && hosts.isEmpty() && id == job; round++) hosts.addAll(search());
            boolean wrong = false;
            for (String h : hosts) {
                Reply r = request(h, "/api/code", "{\"code\":\"" + code + "\"}", 6000);
                if (r.code == 200) try { open(id, h, new JSONObject(r.text).getString("token")); return; } catch (org.json.JSONException ignored) { }
                if (r.code == 401) wrong = true;
            }
            finish(id, wrong ? "wrong" : "notfound");
        });
    }

    void open(int id, String host, String token) {
        runOnUiThread(() -> {
            if (id != job || !token.matches("[0-9a-zA-Z]+")) return;
            prefs.edit().putString("host", host).putString("token", token).apply();
            allowed = host; skipSaved = false;
            web.loadUrl("http://" + host + "/#" + token);
            WatchService.channels(this);
            if (android.os.Build.VERSION.SDK_INT >= 33 && !prefs.getBoolean("asked", false) && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                prefs.edit().putBoolean("asked", true).apply();
                requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 2);
            }
        });
    }

    void finish(int id, String state) { runOnUiThread(() -> { if (id == job) event(state, false); }); }

    // ---------- ağ ----------

    /** Ev ağı ve VPN (100.64/10, ör. Tailscale) adresleri. Sahte bir QR telefonu internetteki bir sunucuya götüremesin. */
    static boolean isPrivate(String hostPort) {
        String ip = hostPort.contains(":") ? hostPort.substring(0, hostPort.indexOf(':')) : hostPort;
        String[] o = ip.split("\\.");
        if (o.length != 4) return false;
        try {
            for (String x : o) { int n = Integer.parseInt(x); if (n < 0 || n > 255) return false; }
            int a = Integer.parseInt(o[0]), b = Integer.parseInt(o[1]);
            return a == 10 || (a == 192 && b == 168) || (a == 172 && b >= 16 && b <= 31) || (a == 100 && b >= 64 && b <= 127);
        } catch (NumberFormatException e) { return false; }
    }

    static class Reply { int code; String text = ""; }

    static Reply request(String host, String path, String body, int timeout) {
        Reply r = new Reply();
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new URL("http://" + host + path).openConnection();
            c.setConnectTimeout(timeout); c.setReadTimeout(timeout); c.setUseCaches(false); c.setInstanceFollowRedirects(false);
            if (body != null) { c.setRequestMethod("POST"); c.setDoOutput(true); c.getOutputStream().write(body.getBytes(StandardCharsets.UTF_8)); }
            r.code = c.getResponseCode();
            if (r.code == 200) {
                InputStream in = c.getInputStream(); ByteArrayOutputStream out = new ByteArrayOutputStream(); byte[] buf = new byte[1024]; int n;
                while ((n = in.read(buf)) > 0 && out.size() < 4096) out.write(buf, 0, n);
                r.text = out.toString("UTF-8");
            }
        } catch (IOException | RuntimeException e) { r.code = 0; }
        finally { if (c != null) c.disconnect(); }
        return r;
    }

    static boolean isPc(String host, int timeout) { return !host.isEmpty() && request(host, "/api/hello", null, timeout).text.contains("league-away"); }

    /** Telefonun bulunduğu yerel ağdaki 254 adresi aynı anda yoklar. */
    static List<String> search() {
        List<String> found = Collections.synchronizedList(new ArrayList<>());
        ExecutorService pool = Executors.newFixedThreadPool(64);
        try {
            for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!n.isUp() || n.isLoopback() || n.isPointToPoint() || n.getName().startsWith("rmnet")) continue;
                for (InterfaceAddress a : n.getInterfaceAddresses()) {
                    InetAddress ip = a.getAddress();
                    if (!(ip instanceof Inet4Address) || !ip.isSiteLocalAddress()) continue;
                    String self = ip.getHostAddress(), net = self.substring(0, self.lastIndexOf('.') + 1);
                    for (int i = 1; i < 255; i++) { String h = net + i + ":" + PORT; pool.execute(() -> { if (isPc(h, 900)) found.add(h); }); }
                }
            }
        } catch (java.net.SocketException ignored) { }
        pool.shutdown();
        try { pool.awaitTermination(9, TimeUnit.SECONDS); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
        pool.shutdownNow();
        return new ArrayList<>(found);
    }

    void buzz(boolean strong) {
        Vibrator v = (Vibrator) getSystemService(Context.VIBRATOR_SERVICE);
        if (v == null) return;
        long[] p = strong ? new long[]{0, 400, 150, 400, 150, 400} : new long[]{0, 200, 100, 200};
        if (android.os.Build.VERSION.SDK_INT >= 26) v.vibrate(VibrationEffect.createWaveform(p, -1)); else v.vibrate(p, -1);
    }
}
