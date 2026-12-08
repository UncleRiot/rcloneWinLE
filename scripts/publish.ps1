param(
    [string]$Output = '',
    [string]$RcloneEngine = ''
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $projectRoot 'artifacts\win-x64' }
dotnet publish (Join-Path $projectRoot 'rcloneWinLE.csproj') `
    --configuration Release --runtime win-x64 --self-contained false `
    --output $Output --nologo -p:DeleteExistingFiles=false -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'Publish fehlgeschlagen.' }
if ($RcloneEngine) {
    if (-not (Test-Path -LiteralPath $RcloneEngine -PathType Leaf)) { throw 'Engine-Datei nicht gefunden.' }
    $engineFolder = Join-Path $Output 'Engine'
    New-Item -ItemType Directory -Path $engineFolder -Force | Out-Null
    Copy-Item -LiteralPath $RcloneEngine -Destination (Join-Path $engineFolder 'rclone.exe')
}
Write-Output "Windows-x64-Ausgabe: $Output"
