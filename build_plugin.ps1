[CmdletBinding()]
param([string]$DistributionDirectory = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The Windows .NET Framework 4.x compiler is required for the DPS plugin.'
}
$dist = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DistributionDirectory)
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$sdk = Join-Path $PSScriptRoot 'plugin_sdk\PluginManifest.cs'
$localization = Join-Path $PSScriptRoot 'Localization'
$dll = Join-Path $dist 'AzurPromilia_Damage_Plugin.dll'
$icon = Join-Path $PSScriptRoot 'assets\AzurPromilia_Damage_Plugin.ico'
$iconPack = Join-Path $PSScriptRoot 'assets\icons.zip'
if (-not (Test-Path -LiteralPath $iconPack -PathType Leaf)) { throw 'The embedded artwork pack assets\icons.zip is missing.' }
$resources = @('combat_builds.py', 'combat_history.py', 'damage_packets.py', 'damage_encounters.py', 'dps_plugin.py', 'damage-names.json', 'damage-names.ja.json', 'build-labels.json', 'equipment-catalog.json', 'publisher-names.tsv', 'interface.tsv') |
    ForEach-Object { "/resource:$(Join-Path $PSScriptRoot $_),$_" }
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'desktop') -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName
$versionSource = Join-Path $PSScriptRoot 'release\Version.cs'
& $compiler /nologo /target:library /platform:x64 /optimize+ /warnaserror+ /codepage:65001 "/out:$dll" `
    "/win32icon:$icon" "/resource:$icon,plugin.ico" "/resource:$iconPack,icons.zip" `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll $versionSource `
    @resources @sources $sdk (Join-Path $localization 'LocalText.cs') `
    "/resource:$(Join-Path $localization 'local_text.py'),local_text.py"
if ($LASTEXITCODE -ne 0) { throw 'DPS plugin compilation failed.' }
Write-Output $dll
