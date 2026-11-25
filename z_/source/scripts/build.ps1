param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$RunChecks,
    [string]$RcloneForChecks
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    dotnet build rcloneWinLE.slnx --configuration $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen.' }
    if ($RunChecks) {
        $checkArgs = @('run', '--project', 'tests/rcloneWinLE.Checks', '--configuration', $Configuration, '--no-build')
        if ($RcloneForChecks) { $checkArgs += @('--', '--rclone', $RcloneForChecks) }
        & dotnet @checkArgs
        if ($LASTEXITCODE -ne 0) { throw 'Prüfungen fehlgeschlagen.' }
    }
}
finally { Pop-Location }
