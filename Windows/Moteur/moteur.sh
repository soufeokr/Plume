#!/usr/bin/env bash
# Compile le moteur de Plume (CEF) depuis les sources officielles, avec les codecs H.264 et AAC que les versions
# officielles laissent de côté (https://github.com/chromiumembedded/cef/issues/3559) : sans eux, les vidéos MP4 et HLS
# de beaucoup de sites ne se lancent pas. Même version, au commit près, que le moteur installé par CefSharp.
#
# Utilisé par .github/workflows/moteur.yml, où une compilation est une chaîne de jobs de 6 h au plus. Étapes :
#   prepare       place sur le disque, Visual Studio (chaque job)
#   sources       CEF et Chromium, correctifs de CEF, configuration (premier job)
#   reprise       déballe l'arbre laissé par le job précédent (jobs suivants)
#   compile       ninja, jusqu'à la fin ou presque du temps du job
#   verifie       les décodeurs H.264 et AAC ont bien été compilés
#   paquet        distribution « minimal » de CEF, son SHA-256 et ses options
#   emballe       arbre à moitié compilé, pour le job suivant
#   menage <nom>  supprime les artefacts de cette exécution qui commencent par <nom>
#
# Adapté de https://github.com/cllpse/brwsr-cef, lui-même tiré de monorepo-labs/dray-cef, KodeinKoders/BoCEFwPC,
# qinuoyun/bottreas-cef et dpfaffenbauer/OpenArch (licence MIT, voir LICENCE-MIT.txt). Seuls ces scripts en viennent :
# aucun fichier compilé par d'autres n'est téléchargé ni utilisé.
set -euo pipefail

# ───────── Version : à changer en même temps que CefSharp (Plume.csproj) ─────────
CEF_VERSION="154.0.34+g14c5a08+chromium-154.0.8037.98"
CEF_COMMIT="14c5a089e8452874cb1a556dc3fde26ed2d87723"
CEF_BRANCH="8037"
# depot_tools : la révision nommée par ce Chromium (DEPS). Les plus récentes refusent les correctifs de cette branche de CEF.
DEPOT_TOOLS="c101dcbe0489c455fce7c2247bfee19680b116c3"

# Options ajoutées à celles de CEF. Sans symboles : l'arbre passé d'un job à l'autre est plus petit.
GN_DEFINES="is_official_build=true proprietary_codecs=true ffmpeg_branding=Chrome symbol_level=0 treat_warnings_as_errors=false"
# make_distrib.py emballe aussi bootstrap.exe et bootstrapc.exe, que cefclient ne compile pas
CIBLES=(cefclient bootstrap bootstrapc)
# Sources de FFmpeg que seule la variante « Chrome » compile
CODECS="libavcodec/h264dec.c libavcodec/aac/aacdec_float.c"
# Données de test jamais compilées
INUTILES="third_party/blink/web_tests chrome/test/data content/test/data"

# Chemin court (ceux de Chromium sont longs), le même dans chaque job : les fichiers de compilation le contiennent
WORK="${CEF_WORK:-/c/cef}"
SRC="$WORK/chromium/src"
OUT="$SRC/out/Release_GN_x64"
NINJA="$SRC/third_party/ninja/ninja"
ETAT="${RUNNER_TEMP:-/tmp}/cef-etat"
PAQUET="${RUNNER_TEMP:-/tmp}/cef-paquet"
NOM="cef_binary_${CEF_VERSION}_windows64_minimal"
export PATH="$WORK/depot_tools:$PATH"
# Le Visual Studio de la machine, pas le paquet interne de Google
export DEPOT_TOOLS_WIN_TOOLCHAIN=0

sortie() { echo "$1"; if [[ -n "${GITHUB_OUTPUT:-}" ]]; then echo "$1" >> "$GITHUB_OUTPUT"; fi; }
rate() { echo "::error::$*" >&2; exit 1; }
disque() { df -h "$(dirname "$WORK")" | awk 'NR == 2 { print $4 " libres sur " $2 }'; }

# ───────── Machine ─────────

prepare() {
  local outil lettre=c
  # Outils de l'image dont Chromium n'a pas besoin : des dizaines de Go
  rm -rf /c/Android "/c/Program Files (x86)/Android" /c/ghcup /c/Strawberry /c/rtools* \
    "/c/Program Files/dotnet" "/c/Program Files/MongoDB" "/c/Program Files/PostgreSQL" \
    /c/msys64 /c/Miniconda /c/tools/php* 2> /dev/null || true
  for outil in "${RUNNER_TOOL_CACHE:-/c/hostedtoolcache/windows}"/*; do
    if [[ "$(basename "$outil")" != Python ]]; then rm -rf "$outil" 2> /dev/null || true; fi
  done
  # Le disque qui a le plus de place, aussi pour les fichiers temporaires
  if [[ -d /d ]] && (( $(df -k /d | awk 'NR == 2 { print $4 }') > $(df -k /c | awk 'NR == 2 { print $4 }') )); then lettre=d; fi
  WORK="/$lettre/cef"
  mkdir -p "/$lettre/tmp" "/$lettre/vpython"
  df -h /c /d 2> /dev/null || true
  {
    echo "CEF_WORK=$WORK"
    printf 'TEMP=%s:\\tmp\nTMP=%s:\\tmp\nVPYTHON_VIRTUALENV_ROOT=%s:\\vpython\n' "${lettre^^}" "${lettre^^}" "${lettre^^}"
  } >> "$GITHUB_ENV"
  git config --global core.longpaths true
  git config --global core.autocrlf false
  git config --global core.filemode false
  if ! command -v zstd > /dev/null; then choco install zstandard -y --no-progress; fi

  # Visual Studio : ses bibliothèques seulement, le compilateur est celui de Chromium
  local vswhere="/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe" vs majeur annee
  vs="$("$vswhere" -latest -products '*' -property installationPath | tr -d '\r')"
  majeur="$("$vswhere" -latest -products '*' -property installationVersion | tr -d '\r' | cut -d. -f1)"
  case "$majeur" in
    17) annee=2022 ;;
    18) annee=2026 ;;
    *) rate "Visual Studio $majeur inconnu de Chromium (build/vs_toolchain.py)." ;;
  esac
  echo "Visual Studio $annee : $vs"
  printf 'GYP_MSVS_VERSION=%s\nvs%s_install=%s\n' "$annee" "$annee" "$vs" >> "$GITHUB_ENV"
}

# Chromium demande une version précise du SDK Windows, avec ses outils de débogage (dbghelp.dll)
sdk_windows() {
  local kits="/c/Program Files (x86)/Windows Kits/10" version url
  version="$(sed -n "s/^SDK_VERSION = '\(.*\)'/\1/p" "$SRC/build/vs_toolchain.py" | tr -d '\r')"
  if [[ -d "$kits/Lib/$version/um/x64" && -f "$kits/Debuggers/x64/dbghelp.dll" ]]; then echo "SDK Windows $version : présent"; return; fi
  # https://learn.microsoft.com/windows/apps/windows-sdk/downloads
  case "$version" in
    10.0.28000.0) url="https://go.microsoft.com/fwlink/?linkid=2382519" ;;
    10.0.26100.0) url="https://go.microsoft.com/fwlink/?linkid=2382321" ;;
    *) rate "SDK Windows $version : adresse de l'installateur à ajouter dans sdk_windows." ;;
  esac
  echo "Installation du SDK Windows $version"
  curl -fsSL -o "$RUNNER_TEMP/winsdksetup.exe" "$url"
  "$RUNNER_TEMP/winsdksetup.exe" //features + //quiet //norestart //ceip off
  [[ -d "$kits/Lib/$version/um/x64" ]] || rate "Le SDK Windows $version ne s'est pas installé."
  [[ -f "$kits/Debuggers/x64/dbghelp.dll" ]] || rate "Les outils de débogage de Windows ne se sont pas installés."
}

# ───────── Sources ─────────

sources() {
  local reel source
  mkdir -p "$WORK"
  curl -fsSL -o "$WORK/automate-git.py" "https://raw.githubusercontent.com/chromiumembedded/cef/$CEF_COMMIT/tools/automate/automate-git.py"
  # Les branches plus récentes de CEF fixent depot_tools de cette façon ; celle-ci ne le fait pas encore
  sed -i "s/^build_compat_versions = get_build_compat_versions()\r\{0,1\}$/&\nbuild_compat_versions.setdefault('depot_tools_checkout', '$DEPOT_TOOLS')/" "$WORK/automate-git.py"
  grep -q "$DEPOT_TOOLS" "$WORK/automate-git.py" || rate "automate-git.py a changé : depot_tools n'est pas fixé."
  python "$WORK/automate-git.py" --download-dir="$WORK" --depot-tools-dir="$WORK/depot_tools" --branch="$CEF_BRANCH" \
    --checkout="$CEF_COMMIT" --no-chromium-history --with-pgo-profiles --x64-build --no-debug-build --no-build --no-distrib
  rm -rf "$WORK/cef" # src/cef en est une copie

  [[ "$(git -C "$SRC/cef" rev-parse HEAD)" == "$CEF_COMMIT" ]] || rate "Mauvais commit de CEF."
  reel="$(python "$SRC/cef/tools/cef_version.py" current | tr -d '\r')"
  [[ "$reel" == "$CEF_VERSION" ]] || rate "Les sources sont celles de CEF $reel, pas $CEF_VERSION."
  sdk_windows

  # Ce que fait automate-git.py avant de compiler : correctifs de CEF, args.gn, gn gen
  (cd "$SRC/cef" && env GN_DEFINES="$GN_DEFINES" GN_OUT_CONFIGS=Release_GN_x64 CEF_ENABLE_AMD64=1 python tools/gclient_hook.py)
  cat "$OUT/args.gn"
  grep -q 'proprietary_codecs *= *true' "$OUT/args.gn" || rate "args.gn : proprietary_codecs manque."
  grep -q 'ffmpeg_branding *= *"Chrome"' "$OUT/args.gn" || rate "args.gn : ffmpeg_branding manque."
  # Une erreur coûte une heure ici, une journée à la fin
  for source in $CODECS; do
    grep -rqsF --include='*.ninja' "third_party/ffmpeg/$source" "$OUT/obj/third_party/ffmpeg" || rate "FFmpeg ne compilerait pas $source."
    echo "Prévu : $source"
  done
  allege
  "$NINJA" -C "$OUT" -n "${CIBLES[@]}" > "$RUNNER_TEMP/plan.txt"
  echo "Étapes à compiler : $(grep -c '^\[' "$RUNNER_TEMP/plan.txt" || true)" | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
  echo "Disque : $(disque)"
}

# Retire les données de test, sauf si la compilation en lit
allege() {
  local corbeille="$WORK/corbeille" dossier
  for dossier in $INUTILES; do
    [[ -d "$SRC/$dossier" ]] || continue
    if grep -qF "../../$dossier/" "$OUT/build.ninja.d"; then continue; fi
    mkdir -p "$corbeille/$(dirname "$dossier")"
    mv "$SRC/$dossier" "$corbeille/$dossier"
  done
  if ! "$NINJA" -C "$OUT" -n "${CIBLES[@]}" > /dev/null; then
    echo "::warning::La compilation lit des données de test : gardées."
    for dossier in $INUTILES; do if [[ -d "$corbeille/$dossier" ]]; then mv "$corbeille/$dossier" "$SRC/$dossier"; fi; done
  fi
  rm -rf "$corbeille"
}

# ───────── Compilation ─────────

compile() {
  export DEPOT_TOOLS_UPDATE=0
  local reste arrete="$RUNNER_TEMP/ninja-arrete" pid garde image rc=0
  reste=$(( ${DEBUT:?} + ${MINUTES:-300} * 60 - $(date +%s) ))
  rm -f "$arrete"
  if (( reste < 600 )); then sortie "etat=en-cours"; return; fi
  echo "Compilation pendant $(( reste / 60 )) min au plus. Disque : $(disque)"
  NINJA_STATUS="[%p %f/%t %e] " "$NINJA" -C "$OUT" -j "${NUMBER_OF_PROCESSORS:-4}" "${CIBLES[@]}" &
  pid=$!
  # Temps écoulé : ninja est arrêté, celui du job suivant ne refait que les étapes non finies
  (
    sleep "$reste"
    kill -0 "$pid" || exit 0
    touch "$arrete"
    kill -TERM "$pid"
    # Le kill de Git Bash n'atteint ni ninja.exe ni ses compilateurs
    taskkill //F //T //IM ninja.exe > /dev/null 2>&1 || true
    for image in clang-cl.exe lld-link.exe; do taskkill //F //IM "$image" > /dev/null 2>&1 || true; done
    sleep 600
    kill -KILL "$pid"
  ) 2> /dev/null &
  garde=$!
  wait "$pid" || rc=$?
  kill "$garde" 2> /dev/null || true
  wait "$garde" 2> /dev/null || true
  echo "Disque : $(disque)"
  if [[ -f "$arrete" ]]; then sortie "etat=en-cours"
  elif (( rc == 0 )); then sortie "etat=fini"
  else rate "ninja a échoué (code $rc)."; fi
}

verifie() {
  local source objet
  for source in $CODECS; do
    objet="$(find "$OUT/obj/third_party/ffmpeg" -name "$(basename "$source" .c).obj" | head -n 1)"
    [[ -n "$objet" ]] || rate "FFmpeg compilé sans $source."
    echo "Compilé : ${objet#"$OUT/"}"
  done
}

paquet() {
  export DEPOT_TOOLS_UPDATE=0
  local dossier="$WORK/distrib"
  rm -rf "$dossier" "$PAQUET"
  mkdir -p "$dossier" "$PAQUET"
  (cd "$SRC/cef/tools" && CEF_ARCHIVE_FORMAT=tar.bz2 python make_distrib.py --output-dir="$dossier" --ninja-build --x64-build --minimal --no-symbols --no-docs)
  [[ -f "$dossier/$NOM.tar.bz2" ]] || rate "Paquet $NOM.tar.bz2 attendu, trouvé : $(ls "$dossier")"
  mv "$dossier/$NOM.tar.bz2" "$PAQUET/"
  cp "$OUT/args.gn" "$PAQUET/$NOM.args.gn"
  (cd "$PAQUET" && sha256sum "$NOM.tar.bz2" > "$NOM.tar.bz2.sha256" && cat "$NOM.tar.bz2.sha256" | tee -a "$GITHUB_STEP_SUMMARY")
}

# ───────── D'un job à l'autre ─────────

# Parts de 1 Go. Chaque fichier est supprimé dès qu'il est emballé : l'arbre et son archive ne tiennent pas ensemble sur le disque.
emballe() {
  local tout="$ETAT/cef.tar.zst"
  rm -rf "$ETAT"
  mkdir -p "$ETAT"
  tar -C "$(dirname "$WORK")" --remove-files -cf - "$(basename "$WORK")" | zstd -q -T0 -10 --long=27 -o "$tout"
  split -b 1024m "$tout" "$tout.part-"
  rm "$tout"
  (cd "$ETAT" && sha256sum cef.tar.zst.part-* > SHA256SUMS)
  du -sh "$ETAT"
}

reprise() {
  local tout="$ETAT/cef.tar.zst" part erreurs rc=0
  erreurs="$(mktemp)"
  (cd "$ETAT" && sha256sum -c SHA256SUMS) || rate "Arbre abîmé."
  for part in "$tout".part-*; do cat "$part" >> "$tout"; rm "$part"; done
  zstd -d -q --long=27 -c "$tout" | tar -C "$(dirname "$WORK")" -xf - 2> "$erreurs" || rc=$?
  rm -f "$tout"
  if (( rc != 0 )); then liens "$erreurs" "$(dirname "$WORK")"; fi
  [[ -d "$OUT" ]] || rate "L'arbre déballé n'a pas $OUT."
  sdk_windows
  echo "Disque : $(disque)"
}

# Le tar de Git Bash rate les liens dont la cible vient plus loin dans l'archive : refaits une fois l'arbre complet
liens() {
  local ligne lien cible motif="^tar: (.+): Cannot create symlink to '(.+)': No such file or directory$"
  if grep -Ev "Cannot create symlink to|Exiting with failure status" "$1" | grep .; then rate "tar a échoué."; fi
  while IFS= read -r ligne; do
    [[ $ligne =~ $motif ]] || continue
    lien="$2/${BASH_REMATCH[1]}"
    cible=${BASH_REMATCH[2]}
    rm -rf "$lien"
    (
      cd "$(dirname "$lien")" || exit 0
      if MSYS=winsymlinks:nativestrict ln -s "$cible" "$(basename "$lien")" 2> /dev/null; then exit 0; fi
      if [[ -e $cible ]]; then cp -r "$cible" "$(basename "$lien")"; else echo "Lien sans cible : $lien"; fi
    )
  done < "$1"
}

menage() {
  local id
  gh api --paginate "repos/$GITHUB_REPOSITORY/actions/runs/$GITHUB_RUN_ID/artifacts" --jq ".artifacts[] | select(.name | startswith(\"${1:?}\")) | .id" |
    while read -r id; do gh api -X DELETE "repos/$GITHUB_REPOSITORY/actions/artifacts/$id"; done
}

case "${1:-}" in
  prepare | sources | reprise | compile | verifie | paquet | emballe | menage) "$@" ;;
  *) echo "Étape inconnue : ${1:-}" >&2; exit 2 ;;
esac
