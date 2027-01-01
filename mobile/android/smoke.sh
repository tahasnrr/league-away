#!/usr/bin/env bash
set -eu
A=com.leagueaway.app
# Ekrandaki öğenin ortasına dokunur; konumu uygulamanın kendisinden okunur.
tap() { # desen, bulunamazsa x y
  local b i; for i in 1 2 3; do
    adb shell rm -f /sdcard/ui.xml; adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1 || true
    b=$(adb shell cat /sdcard/ui.xml 2>/dev/null | tr '>' '\n' | grep -E "$1" | grep -oE 'bounds="[^"]+"' | head -1 | grep -oE '[0-9]+' | tr '\n' ' ') || true
    [ -n "$b" ] && break; sleep 2
  done
  if [ -n "$b" ]; then set -- $b; echo "tap $((($1+$3)/2)) $((($2+$4)/2))"; adb shell input tap $((($1+$3)/2)) $((($2+$4)/2)); else echo "yedek $2 $3"; adb shell input tap $2 $3; fi
}
# Emülatör açılışını bitirsin: işlemci yükü düşmeden denemek donma uyarısı çıkarıyor.
adb shell settings put global hide_error_dialogs 1
for i in $(seq 1 24); do l=$(adb shell cat /proc/loadavg | cut -d. -f1); echo "yük $l"; [ "${l:-9}" -lt 3 ] && break; sleep 5; done
adb logcat -c || true
var() { for i in $(seq 1 "$2"); do grep -q "$1" pc.log && return 0; sleep 1; done; return 1; }
adb install -r mobile/android/out/LeagueAway.apk
adb shell pm grant $A android.permission.CAMERA
adb shell pm grant $A android.permission.POST_NOTIFICATIONS
adb shell am start -W -n $A/.MainActivity; sleep 10
adb exec-out screencap -p > android-1-kod.png
tap 'QR okut' 540 1215; sleep 5
adb exec-out screencap -p > android-2-qr.png
adb shell input keyevent BACK; sleep 2
for t in 1 2 3; do
  tap 'class="android.widget.EditText"' 540 1560; sleep 3; adb shell input text 135790
  var 'POST /api/code 200' 40 && break
  echo "kod denemesi $t olmadı"; adb exec-out screencap -p > android-hata-$t.png
  adb shell am force-stop $A; adb shell am start -W -n $A/.MainActivity; sleep 12
done
sleep 12
adb exec-out screencap -p > android-3-bagli.png
# arka plan: ana ekrana dön, ekranı kapat, bildirim gelsin, düğmesinden kabul et
adb shell input keyevent HOME; sleep 2; adb shell input keyevent POWER
var "known=ask" 90 || { echo "bildirim gelmedi"; cat pc.log; exit 1; }
adb shell input keyevent WAKEUP; sleep 2; adb exec-out screencap -p > android-5-kilit.png
adb shell wm dismiss-keyguard; sleep 1; adb shell cmd statusbar expand-notifications; sleep 3
adb exec-out screencap -p > android-6-bildirim.png
for t in 1 2 3 4; do tap "text=\"(Kabul et|KABUL ET)\"" 1 1; var "POST /api/do/accept 200" 8 && break; done
var "POST /api/do/accept 200" 1; adb shell cmd statusbar collapse
adb shell am force-stop $A; sleep 3; echo --- >> pc.log
adb shell am start -W -n $A/.MainActivity
for i in $(seq 1 60); do sed -n '/---/,$p' pc.log | grep -q 'GET / 200' && break; sleep 1; done; echo "yeniden açılış: $i sn"; sleep 8
adb exec-out screencap -p > android-4-tekrar.png
adb shell dumpsys activity activities | grep -E 'ResumedActivity' | head -3
adb logcat -d > kayit.txt
grep -E 'ANR in|FATAL EXCEPTION|Fatal signal|(Killing|Force stopping|died|crash).*leagueaway|lowmemorykiller' kayit.txt || echo 'donma ya da çökme yok'
grep -q 'POST /api/code 200' pc.log && grep -q 'GET / 200' pc.log && sed -n '/---/,$p' pc.log | grep -q 'POST /api/pair 204'
