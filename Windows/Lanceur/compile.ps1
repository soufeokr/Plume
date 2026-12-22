# Compile Plume.exe (lanceur en C++, voir Plume.cpp) et le pose dans le dossier publié, à la place du lanceur de .NET.
param([string]$Out = 'publish', [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$Out = (Resolve-Path $Out).Path

# En-têtes et bibliothèques de CEF : exactement la version du moteur que CefSharp installe
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$engine = Get-ChildItem $packages -Directory -Filter 'chromiumembeddedframework.runtime*' | ForEach-Object { Get-ChildItem $_.FullName -Directory } | Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $engine) { throw 'Paquet du moteur introuvable' }
$cef = $engine.Name
Write-Output "CEF $cef"
$tmp = Join-Path ([IO.Path]::GetTempPath()) "cef-sdk-$cef"
if (-not (Test-Path $tmp)) {
  Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/cef.sdk/$cef/cef.sdk.$cef.nupkg" -OutFile "$tmp.zip"
  Expand-Archive "$tmp.zip" $tmp
}
$include = (Get-ChildItem $tmp -Recurse -Filter cef_app.h | Where-Object { $_.Directory.Name -eq 'include' } | Select-Object -First 1).Directory.Parent.FullName
Select-String -Path (Join-Path $include 'include\cef_version.h') -Pattern 'define CEF_VERSION "' | ForEach-Object { Write-Output $_.Line }
$libcef = Get-ChildItem $tmp -Recurse -Filter libcef.lib | Where-Object { $_.FullName -match 'x64' } | Select-Object -First 1
$wrapper = Get-ChildItem $tmp -Recurse -Filter libcef_dll_wrapper.lib | Where-Object { $_.FullName -match 'x64' -and $_.FullName -notmatch 'Debug' } | Sort-Object FullName | Select-Object -Last 1
Write-Output "En-têtes : $include", "libcef : $($libcef.FullName)", "wrapper : $($wrapper.FullName)"

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual C++ introuvable' }
$build = Join-Path ([IO.Path]::GetTempPath()) 'plume-lanceur'
New-Item -ItemType Directory -Force $build | Out-Null
$n = $Version -replace '\.', ','
@"
@echo off
call "$vs\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "$here"
rc /nologo /DPLUME_VERSION_N=$n /DPLUME_VERSION=\"$Version\" /fo "$build\Plume.res" Plume.rc || exit /b 1
cl /nologo /std:c++20 /EHsc /O1 /GL /MD /W3 /utf-8 /Zc:__cplusplus /DUNICODE /D_UNICODE /DNOMINMAX /DWIN32_LEAN_AND_MEAN /DNDEBUG /I "$include" /Fo"$build\\" Plume.cpp /link /LTCG /OUT:"$build\Plume.exe" /SUBSYSTEM:WINDOWS /STACK:0x800000 /GUARD:CF /OPT:REF /OPT:ICF "$build\Plume.res" "$($wrapper.FullName)" "$($libcef.FullName)" delayimp.lib /DELAYLOAD:libcef.dll /MANIFEST:NO user32.lib kernel32.lib || exit /b 1
"@ | Set-Content "$build\go.cmd" -Encoding oem
& cmd /c "$build\go.cmd"
if ($LASTEXITCODE -ne 0) { throw 'Compilation du lanceur ratée' }
Copy-Item "$build\Plume.exe" (Join-Path $Out 'Plume.exe') -Force
Write-Output ("Plume.exe : {0:N0} Ko" -f ((Get-Item "$build\Plume.exe").Length / 1KB))
