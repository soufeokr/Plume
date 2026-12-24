#!/bin/bash
# Banc de test Android (workflow « Build », only=android) : émulateur, PlumeTest, puis l'APK publié (R8) lancé pour de vrai.
apk=$(realpath "$1"); cd "$(dirname "$0")"
image="system-images;android-35;google_apis;x86_64"
sdk="$ANDROID_HOME/cmdline-tools/latest/bin"
export PATH="$ANDROID_HOME/platform-tools:$ANDROID_HOME/emulator:$sdk:$PATH"
export ANDROID_AVD_HOME="$HOME/.android/avd"; mkdir -p "$ANDROID_AVD_HOME"
sudo chmod 666 /dev/kvm
yes | sdkmanager --licenses >/dev/null 2>&1
sdkmanager emulator platform-tools "$image" >/dev/null || exit 1
echo no | avdmanager create avd -n plume -k "$image" -d pixel_6 --force >/dev/null || exit 1
emulator -avd plume -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader_indirect -memory 4096 -cores 4 >/tmp/emu.log 2>&1 &
timeout 420 adb wait-for-device shell 'while [ -z "$(getprop sys.boot_completed)" ]; do sleep 2; done' || { tail -30 /tmp/emu.log; exit 1; }
adb shell settings put global window_animation_scale 0; adb shell settings put global transition_animation_scale 0; adb shell settings put global animator_duration_scale 0
adb logcat -G 64M; adb logcat -c

./gradlew installDebug installDebugAndroidTest --no-daemon -q || exit 1
timeout 900 adb shell am instrument -w -e class com.plume.browser.PlumeTest com.plume.browser.test/androidx.test.runner.AndroidJUnitRunner | tee /tmp/ins.txt
adb logcat -d -v raw -s BANC:I | sed 's/^/BANC /'
adb logcat -d -v raw -s CAPTURE:I | sed 's/^/CAPTURE /'
adb logcat -d -v brief '*:E' | grep -iE "plume|AndroidRuntime|chromium" | head -60 | sed 's/^/ERREUR /'

echo "===== APK publié ====="
adb uninstall com.plume.browser >/dev/null; adb uninstall com.plume.browser.test >/dev/null; adb logcat -c
adb install -r "$apk"
photo() { adb exec-out screencap -p > /tmp/s.png; python3 - "$1" <<'PY'
import base64, sys
d = base64.b64encode(open('/tmp/s.png', 'rb').read()).decode()
for i in range(0, len(d), 3000): print('CAPTURE', sys.argv[1], i // 3000, d[i:i + 3000])
PY
}
adb shell am start -W -n com.plume.browser/.MainActivity; sleep 6; photo release-accueil
adb shell am start -a android.intent.action.VIEW -d https://fr.wikipedia.org/wiki/Plume com.plume.browser; sleep 14; photo release-wiki
adb shell dumpsys meminfo com.plume.browser | grep -E "TOTAL PSS|TOTAL:" | sed 's/^/BANC mémoire /'
adb logcat -d -v brief | grep -A25 "FATAL EXCEPTION" | sed 's/^/ERREUR /'

echo "===== Mise à jour depuis l'appli ====="
# Deux versions signées avec la même clé, et un faux serveur de versions : le vrai parcours, touché à l'écran
adb uninstall com.plume.browser >/dev/null; mkdir -p /tmp/maj
compile() { PLUME_RELEASES_URL=http://10.0.2.2:8099/versions.json PLUME_VERSION_NAME=$1 PLUME_VERSION_CODE=$2 ./gradlew assembleRelease --no-daemon -q && cp app/build/outputs/apk/release/app-release.apk "/tmp/maj/$3"; }
compile 0.0.1 1 ancien.apk && compile 99.0.0 999999 Plume-99.0.0-android.apk || exit 1
python3 - <<'PY'
import hashlib, json
d = open('/tmp/maj/Plume-99.0.0-android.apk', 'rb').read()
json.dump([{"tag_name": "v99.0.0", "draft": False, "prerelease": False, "assets": [{"name": "Plume-99.0.0-android.apk", "size": len(d),
  "browser_download_url": "http://10.0.2.2:8099/Plume-99.0.0-android.apk", "digest": "sha256:" + hashlib.sha256(d).hexdigest()}]}], open('/tmp/maj/versions.json', 'w'))
PY
(cd /tmp/maj && python3 -m http.server 8099 >/tmp/http.log 2>&1 &)
# touche <expression> : attend un texte à l'écran et le touche
touche() {
  for _ in $(seq 1 25); do
    adb shell uiautomator dump /sdcard/u.xml >/dev/null 2>&1; adb exec-out cat /sdcard/u.xml > /tmp/u.xml
    p=$(python3 - "$1" <<'PY'
import re, sys
for n in re.findall(r'<node [^>]*>', open('/tmp/u.xml', encoding='utf-8', errors='replace').read()):
    t = re.search(r' text="([^"]*)"', n); b = re.search(r'bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"', n)
    if t and b and re.fullmatch(sys.argv[1], t[1], re.I):
        x0, y0, x1, y1 = map(int, b.groups()); print((x0 + x1) // 2, (y0 + y1) // 2); break
PY
)
    if [ -n "$p" ]; then adb shell input tap $p; echo "BANC touché : $1"; return 0; fi
    sleep 1.5
  done
  echo "BANC ECHEC texte absent : $1"; photo "maj-bloque"; return 1
}
version() { adb shell dumpsys package com.plume.browser | grep -m1 versionName | tr -d ' \r'; }
adb logcat -c; adb install /tmp/maj/ancien.apk
adb shell am start -W -a android.intent.action.VIEW -d https://example.com/ com.plume.browser >/dev/null
echo "BANC avant : $(version)"
sleep 11; photo maj-1-proposee
touche "Mettre à jour" && sleep 1 && photo maj-2-accord && touche "Ouvrir le réglage" && sleep 2 && photo maj-3-reglage &&
touche "Allow from this source" && sleep 1 && adb shell input keyevent BACK && sleep 5 && photo maj-4-android && touche "Update"
sleep 12; v=$(version); echo "BANC après : $v"; photo maj-5
adb shell am start -W -n com.plume.browser/.MainActivity >/dev/null; sleep 5; photo maj-6-relance
adb logcat -d -v brief | grep -A25 "FATAL EXCEPTION" | sed 's/^/ERREUR /'
if [ "$v" = "versionName=99.0.0" ]; then echo "BANC OK mise à jour depuis l'appli"; else echo "BANC ECHEC mise à jour depuis l'appli"; exit 1; fi
grep -q "^OK (" /tmp/ins.txt
