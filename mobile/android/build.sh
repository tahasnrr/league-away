#!/usr/bin/env bash
# Gradle'sız küçük derleme. Gerekenler: ANDROID_HOME, JDK 17+, KS (keystore yolu), KS_PASS
set -euo pipefail
cd "$(dirname "$0")"
BT=$(ls -d "$ANDROID_HOME"/build-tools/3[4-9]*.0.? | sort -V | tail -1)
JAR=$(ls -d "$ANDROID_HOME"/platforms/android-3[4-9]/android.jar | sort -V | head -1)
echo "$BT $JAR"
rm -rf out && mkdir -p out/classes out/assets out/gen
ZX=out/zxing.jar # QR çözücü (Apache 2.0)
curl -fsSL -o $ZX https://repo1.maven.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar
echo "8d8064c1636fdaef7189dd9055c7d59950a8940a12f2293956446ec3c109fd82  $ZX" | sha256sum -c -
cp ../shared/connect.html out/assets/
"$BT/aapt2" compile --dir res -o out/res.zip
"$BT/aapt2" link -o out/base.apk -I "$JAR" --manifest AndroidManifest.xml -A out/assets --min-sdk-version 24 --target-sdk-version 34 --version-code "${VERSION_CODE:-2}" --version-name 1.5.3 --java out/gen out/res.zip
javac -encoding UTF-8 -Xlint:-options -source 11 -target 11 -classpath "$JAR:$ZX" -d out/classes $(find src out/gen -name '*.java')
"$BT/d8" --release --min-api 24 --lib "$JAR" --output out $ZX $(find out/classes -name '*.class')
(cd out && zip -q base.apk classes.dex)
"$BT/zipalign" -f -p 4 out/base.apk out/aligned.apk
"$BT/apksigner" sign --ks "$KS" --ks-pass env:KS_PASS --out out/LeagueAway.apk out/aligned.apk
"$BT/apksigner" verify --print-certs out/LeagueAway.apk | head -2
