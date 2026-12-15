# Prepara el paquete para usuarios: dist\BlasphemousCoopLocal.zip (instaladores + payload), dist\payload y dist\deps (para Inno Setup).
# dist\deps contiene BepInEx (Modding Tools oficiales) y el Modding API descargados ahora, para que el setup.exe instale todo sin internet.
# Uso: powershell -ExecutionPolicy Bypass -File installer\make-release.ps1 [-Version 1.0.0]
param([string]$Version = "1.0.0")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    dotnet build (Join-Path $root 'Blasphemous.CoopLocal.csproj') -c Release -p:SolutionDir="$root"
    if ($LASTEXITCODE -ne 0) { throw "Build fallido" }

    $publish = Join-Path $root 'publish\CoopLocal'
    $dist    = Join-Path $root 'dist'
    $pkg     = Join-Path $dist 'BlasphemousCoopLocal'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    New-Item -ItemType Directory -Path (Join-Path $dist 'payload') | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $pkg 'payload') | Out-Null
    Copy-Item "$publish\*" (Join-Path $dist 'payload') -Recurse
    Copy-Item "$publish\*" (Join-Path $pkg 'payload') -Recurse
    # Dependencias para el setup.exe (mismas fuentes oficiales que install.ps1)
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $deps = Join-Path $dist 'deps'
    $dl   = Join-Path $dist 'deps_download'
    New-Item -ItemType Directory -Force -Path $dl, (Join-Path $deps 'game'), (Join-Path $deps 'modding') | Out-Null
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/BrandenEK/Blasphemous.ModdingTools/raw/main/win64.zip' -OutFile (Join-Path $dl 'win64.zip')
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest/download/ModdingAPI.zip' -OutFile (Join-Path $dl 'ModdingAPI.zip')
    Expand-Archive -LiteralPath (Join-Path $dl 'win64.zip') -DestinationPath (Join-Path $deps 'game') -Force
    Expand-Archive -LiteralPath (Join-Path $dl 'ModdingAPI.zip') -DestinationPath (Join-Path $deps 'modding') -Force
    Remove-Item $dl -Recurse -Force
    if (-not (Test-Path (Join-Path $deps 'modding\plugins\ModdingAPI.dll'))) { throw 'ModdingAPI.zip no contiene plugins\ModdingAPI.dll' }
    if (-not (Test-Path (Join-Path $deps 'game\BepInEx\core\BepInEx.dll'))) { throw 'win64.zip no contiene BepInEx' }

    foreach ($f in 'install.ps1', 'install.bat', 'uninstall.bat', 'install.sh', 'INSTALL.md') { Copy-Item (Join-Path $PSScriptRoot $f) $pkg }

    $zip = Join-Path $dist "BlasphemousCoopLocal-$Version.zip"
    Compress-Archive -Path "$pkg\*" -DestinationPath $zip
    Write-Host "Paquete: $zip" -ForegroundColor Green
    $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
    if (-not $iscc) { foreach ($c in "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") { if (Test-Path $c) { $iscc = $c; break } } }
    if ($iscc) { & $iscc "/DAppVersion=$Version" (Join-Path $PSScriptRoot 'CoopLocal.iss') } else { Write-Host 'Inno Setup no encontrado: omito setup.exe (winget install JRSoftware.InnoSetup).' }
}
finally { Pop-Location }
