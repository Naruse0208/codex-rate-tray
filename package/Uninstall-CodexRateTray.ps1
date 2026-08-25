[CmdletBinding()]
param(
    [switch]$FromTemporary
)

$ErrorActionPreference = "Stop"
$installDir = Join-Path $env:LOCALAPPDATA "CodexRateTray"
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$appShortcut = Join-Path $startMenuDir "Codex Rate Tray.lnk"
$uninstallShortcut = Join-Path $startMenuDir "Codex Rate Tray をアンインストール.lnk"

if (-not $FromTemporary) {
    $temporaryScript = Join-Path $env:TEMP ("Uninstall-CodexRateTray-{0}.ps1" -f $PID)
    Copy-Item -LiteralPath $PSCommandPath -Destination $temporaryScript -Force
    Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
        -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$temporaryScript`"", "-FromTemporary") `
        -WindowStyle Hidden
    Write-Host "アンインストールを開始しました。"
    exit 0
}

Start-Sleep -Milliseconds 800

Get-Process -Name "CodexRateTray" -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($installDir, [System.StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force

Remove-ItemProperty -Path $runKeyPath -Name "CodexRateTray" -ErrorAction SilentlyContinue
Remove-Item -LiteralPath "HKCU:\Software\CodexRateTray" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $appShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $uninstallShortcut -Force -ErrorAction SilentlyContinue

$localAppData = [System.IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\')
$resolvedInstall = [System.IO.Path]::GetFullPath($installDir).TrimEnd('\')
$expectedInstall = Join-Path $localAppData "CodexRateTray"
if (-not [string]::Equals($resolvedInstall, $expectedInstall, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "安全のため、想定外のフォルダーは削除できません: $resolvedInstall"
}

if (Test-Path -LiteralPath $resolvedInstall) {
    Remove-Item -LiteralPath $resolvedInstall -Recurse -Force
}

# A tiny temporary copy of this script can remain in %TEMP%; Windows will
# eventually clean it up. The installed app, CLI, logs, shortcuts and startup
# entry have all been removed at this point.

