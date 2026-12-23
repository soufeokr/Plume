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
grep -q "^OK (" /tmp/ins.txt
