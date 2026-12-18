<#
Installe Alpha pour l'utilisateur courant, sans droits administrateur :
  %LOCALAPPDATA%\Alpha\Alpha.exe       l'application (fenêtre)
  %LOCALAPPDATA%\Alpha\Alpha.Cli.exe   la version console (mode manuel sans tosu, simulation...)
  %LOCALAPPDATA%\Alpha\alpha.json      les réglages (gardés d'une installation à l'autre)
  %LOCALAPPDATA%\Alpha\Alpha logs\     les logs
  %LOCALAPPDATA%\Alpha\tosu\           tosu, si -TosuDir est donné
et des raccourcis "Alpha" sur le Bureau et dans le menu Démarrer.

  powershell -ExecutionPolicy Bypass -File scripts\install.ps1 [-TosuDir <dossier de tosu.exe>] [-MigrateFrom <ancien dossier d'Alpha>]
#>
param(
    [string]$TosuDir = "",
    [string]$MigrateFrom = ""
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA 'Alpha'
$logs = Join-Path $dest 'Alpha logs'
$settings = Join-Path $dest 'alpha.json'

if (Get-Process -Name 'Alpha', 'Alpha.Cli' -ErrorAction SilentlyContinue) {
    throw "Ferme Alpha avant de l'installer."
}

# 1. Compilation (un seul fichier, sans dépendance à installer)
$pub = Join-Path $env:TEMP 'alpha-publish'
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue
$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '--nologo', '-v', 'q')
dotnet publish (Join-Path $root 'Alpha.App\Alpha.App.csproj') @common -o (Join-Path $pub 'app')
if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation de l'application." }
dotnet publish (Join-Path $root 'Alpha.Cli\Alpha.Cli.csproj') @common -o (Join-Path $pub 'cli')
if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation de la console." }

# 2. Copie
New-Item -ItemType Directory -Force $dest, $logs | Out-Null
Copy-Item (Join-Path $pub 'app\Alpha.exe') $dest -Force
Copy-Item (Join-Path $pub 'cli\Alpha.Cli.exe') $dest -Force
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue

# 3. Reprise d'une ancienne installation : réglages (s'il n'y en a pas déjà) et logs
if ($MigrateFrom) {
    $oldSettings = Join-Path $MigrateFrom 'alpha.json'
    if ((Test-Path $oldSettings) -and -not (Test-Path $settings)) { Copy-Item $oldSettings $settings }
    $oldLogs = Join-Path $MigrateFrom 'Alpha logs'
    if (Test-Path $oldLogs) { Copy-Item (Join-Path $oldLogs '*') $logs -Recurse -Force }
}

# 4. tosu à côté d'Alpha : Alpha le trouve tout seul (TosuPath vide)
if ($TosuDir) {
    $tosuDest = Join-Path $dest 'tosu'
    New-Item -ItemType Directory -Force $tosuDest | Out-Null
    Copy-Item (Join-Path $TosuDir '*') $tosuDest -Recurse -Force
    if (Test-Path $settings) {
        $json = Get-Content $settings -Raw | ConvertFrom-Json
        if ($json.PSObject.Properties.Name -contains 'TosuPath') { $json.TosuPath = '' }
        $json | ConvertTo-Json | Set-Content $settings -Encoding UTF8
    }
}

# 5. Raccourcis
$shell = New-Object -ComObject WScript.Shell
$targets = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Alpha.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Alpha.lnk')
)
foreach ($path in $targets) {
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = Join-Path $dest 'Alpha.exe'
    $lnk.WorkingDirectory = $dest
    $lnk.IconLocation = (Join-Path $dest 'Alpha.exe') + ',0'
    $lnk.Description = "Alpha : assistant de frappe pour osu! lazer"
    $lnk.Save()
}

"Alpha installé dans $dest"
"Raccourcis : $($targets -join ' ; ')"
