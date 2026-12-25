<#
.SYNOPSIS
    Compila Anaquel en Release y prepara su distribucion para Windows x64 y/o ARM64: carpeta limpia e instalador (no hay version portable).

.DESCRIPTION
    Para cada arquitectura pedida:
    1. Compila src\Anaquel.App en Release con ese PlatformTarget (a dist\build\<arq>, sin tocar bin\).
    2. Copia a dist\stage\<arq>\Anaquel solo lo necesario: sin .pdb ni XML y solo los motores nativos de Whisper de esa
       arquitectura (x64: win-x64 y vulkan\win-x64; ARM64: win-arm64, que va por CPU porque no hay motor Vulkan para ARM).
    3. Si encuentra ISCC.exe (Inno Setup 6), genera dist\Anaquel-<version>-win-<arq>-setup.exe con installer\Anaquel.iss.

    La version sale de <Version> en src\Anaquel.App\Anaquel.App.csproj.

    La aplicacion es net10.0-windows y depende del runtime (no se incluye): el instalador comprueba el Windows Desktop Runtime 10 de la
    arquitectura del paquete y lo descarga si falta. Desde un equipo x64 se compila el paquete ARM64 sin problema, pero no se puede ejecutar
    aqui: probarlo en un equipo ARM64 (p. ej. Surface Pro 11).

.PARAMETER Arquitectura
    x64, arm64 o todas (por defecto).

.PARAMETER SinInstalador
    No genera el instalador aunque Inno Setup este instalado.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\Publish-Anaquel.ps1
    powershell -ExecutionPolicy Bypass -File .\tools\Publish-Anaquel.ps1 -Arquitectura arm64
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64', 'todas')][string]$Arquitectura = 'todas',
    [switch]$SinInstalador
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Anaquel.App\Anaquel.App.csproj'
$dist = Join-Path $root 'dist'

function Write-Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

# Tipo de maquina del ejecutable (cabecera PE): comprueba que cada paquete es de su arquitectura
function Get-PeMachine([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    switch ([BitConverter]::ToUInt16($bytes, $pe + 4)) { 0x8664 { 'x64' } 0xAA64 { 'arm64' } 0x14C { 'x86' } 0 { 'anycpu' } default { 'otro' } }
}

$version = ([xml](Get-Content -Raw -Encoding UTF8 $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No encuentro <Version> en Anaquel.App.csproj.' }
Write-Host "Anaquel $version"

$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

$architectures = if ($Arquitectura -eq 'todas') { @('x64', 'arm64') } else { @($Arquitectura) }
New-Item -ItemType Directory -Force $dist | Out-Null

foreach ($arch in $architectures) {
    $build = Join-Path $dist "build\$arch"
    $stage = Join-Path $dist "stage\$arch\Anaquel"

    Write-Step "[$arch] Compilando en Release"
    if (Test-Path $build) { [IO.Directory]::Delete($build, $true) }
    # --no-incremental: x64 y ARM64 comparten obj\ y no se pueden mezclar. -r da el ejecutable (apphost) de esa arquitectura; sin runtime incluido
    & dotnet build $project -c Release --no-incremental --nologo -v q -r "win-$arch" --no-self-contained "-p:PlatformTarget=$arch" -o $build
    if ($LASTEXITCODE -ne 0) { throw "La compilacion $arch fallo." }

    Write-Step "[$arch] Preparando la carpeta de distribucion"
    if (Test-Path $stage) { [IO.Directory]::Delete($stage, $true) }
    New-Item -ItemType Directory -Force $stage | Out-Null

    $keepRuntimes = if ($arch -eq 'arm64') { @('win-arm64') } else { @('win-x64', 'vulkan\win-x64') }
    Get-ChildItem $build -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($build.Length).TrimStart('\')
        if ($_.Extension -in '.pdb', '.xml') { return }
        if ($relative -like '*.exe.WebView2\*') { return }
        if ($relative -eq 'ggml-metal.metal') { return }
        if ($relative -like 'runtimes\*') {
            $inside = $relative.Substring('runtimes\'.Length)
            $keep = $false
            foreach ($k in $keepRuntimes) { if ($inside -like "$k\*") { $keep = $true } }
            if (-not $keep) { return }
        }
        $target = Join-Path $stage $relative
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $_.FullName $target
    }
    New-Item -ItemType Directory -Force (Join-Path $stage 'tools') | Out-Null
    Copy-Item (Join-Path $root 'tools\Install-AudioTools.ps1') (Join-Path $stage 'tools\Install-AudioTools.ps1') -Force
    Copy-Item (Join-Path $root 'extension') (Join-Path $stage 'extension') -Recurse -Force # browser extension (load unpacked in Edge/Chrome)

    $audioNote = if ($arch -eq 'arm64') {
        "En ARM64 Whisper va por CPU (no hay motor de GPU) y ffmpeg/deep-filter son x64, que Windows ejecuta emulados."
    } else { "Whisper usa la GPU por Vulkan si hay una; si no, la CPU." }
@"
Anaquel $version ($arch)

Requisitos: Windows 10 22H2 o Windows 11 ($arch), con el Windows Desktop Runtime de .NET 10 y el runtime de WebView2 (el instalador
descarga los que falten). Los datos (configuracion, indices, registro, claves) se guardan en %LOCALAPPDATA%\Anaquel.

Audio: ffmpeg, deep-filter y el modelo de Whisper no se incluyen. Se descargan desde Configuracion > Audio >
"Descargar herramientas...". $audioNote

El ejecutable no esta firmado: si Windows lo bloquea, en Propiedades del zip marca "Desbloquear" antes de extraerlo.
"@ | Set-Content -Encoding UTF8 (Join-Path $stage 'LEEME.txt')

    $machine = Get-PeMachine (Join-Path $stage 'Anaquel.exe')
    if ($machine -ne $arch) { throw "Anaquel.exe es $machine y se esperaba $arch." }
    $loader = Join-Path $stage 'WebView2Loader.dll'
    if ((Test-Path $loader) -and (Get-PeMachine $loader) -ne $arch) { throw "WebView2Loader.dll no es $arch." }
    # Whisper's native DLLs crash with a msvcp140.dll older than 14.40 (see Anaquel.Audio\CppRuntime.cs)
    if ($arch -eq 'x64') {
        $crt = Join-Path $stage 'msvcp140.dll'
        # The repository does not carry Microsoft's DLLs: without them Whisper uses the runtime installed in Windows
        if (-not (Test-Path $crt)) {
            Write-Host 'Sin assets\vcredist\x64: el paquete no lleva el runtime de Visual C++ y Whisper usara el instalado en Windows (14.40 o posterior).' -ForegroundColor Yellow
        } else {
        $crtVersion = (Get-Item $crt).VersionInfo
        if ($crtVersion.FileMajorPart -lt 14 -or ($crtVersion.FileMajorPart -eq 14 -and $crtVersion.FileMinorPart -lt 40)) { throw "msvcp140.dll $($crtVersion.FileVersion) es anterior a la 14.40." }
        if ((Get-PeMachine $crt) -ne 'x64') { throw 'msvcp140.dll no es x64.' }
        }
    }
    $size = [math]::Round(((Get-ChildItem $stage -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    Write-Host "Carpeta lista: $stage ($size MB, ejecutable $machine)"

    if ($SinInstalador) { continue }

    Write-Step "[$arch] Instalador (Inno Setup)"
    if (-not $iscc) {
        Write-Host 'No encuentro Inno Setup 6 (ISCC.exe): se omite el instalador.' -ForegroundColor Yellow
        Write-Host '   winget install JRSoftware.InnoSetup' -ForegroundColor Yellow
        continue
    }
    & $iscc "/DAppVersion=$version" "/DArch=$arch" "/DSourceDir=$stage" "/O$dist" (Join-Path $root 'installer\Anaquel.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup fallo.' }
}

Write-Host ''
Get-ChildItem $dist -Filter 'Anaquel-*' | Select-Object Name, @{ N = 'MB'; E = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
