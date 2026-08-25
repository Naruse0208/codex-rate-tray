[CmdletBinding()]
param(
    [string]$CodexVersion = "0.145.0",
    [switch]$NoStartup,
    [switch]$NoLaunch,
    [string]$CliSourceDirectory
)

$ErrorActionPreference = "Stop"

function Write-Step {
    param([string]$Message)
    Write-Host ""
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Assert-SafeInstallPath {
    param([string]$Path)
    $localAppData = [System.IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\')
    $resolved = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $expected = Join-Path $localAppData "CodexRateTray"
    if (-not [string]::Equals($resolved, $expected, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "安全のため、想定外のインストール先は使用できません: $resolved"
    }
}

$sourceExe = Join-Path $PSScriptRoot "CodexRateTray.exe"
$sourceUninstaller = Join-Path $PSScriptRoot "Uninstall-CodexRateTray.ps1"
if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw "CodexRateTray.exe が見つかりません。ZIP をすべて展開してから Install.cmd を実行してください。"
}

$installDir = Join-Path $env:LOCALAPPDATA "CodexRateTray"
$installExe = Join-Path $installDir "CodexRateTray.exe"
$cliDir = Join-Path $installDir "cli"
$cliPackageDir = Join-Path $cliDir "node_modules\@openai\codex-win32-x64"
$cliExe = Join-Path $cliPackageDir "vendor\x86_64-pc-windows-msvc\bin\codex.exe"
$versionFile = Join-Path $installDir "codex-cli-version.txt"
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$appShortcut = Join-Path $startMenuDir "Codex Rate Tray.lnk"
$uninstallShortcut = Join-Path $startMenuDir "Codex Rate Tray をアンインストール.lnk"

Assert-SafeInstallPath -Path $installDir

Write-Step "既存のアプリを終了しています"
Get-Process -Name "CodexRateTray" -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($installDir, [System.StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force

Write-Step "アプリ本体をインストールしています"
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item -LiteralPath $sourceExe -Destination $installExe -Force
if (Test-Path -LiteralPath $sourceUninstaller -PathType Leaf) {
    Copy-Item -LiteralPath $sourceUninstaller -Destination (Join-Path $installDir "Uninstall-CodexRateTray.ps1") -Force
}

$installedVersion = ""
if (Test-Path -LiteralPath $versionFile -PathType Leaf) {
    $installedVersion = (Get-Content -LiteralPath $versionFile -Raw).Trim()
}

if (-not (Test-Path -LiteralPath $cliExe -PathType Leaf) -or $installedVersion -ne $CodexVersion) {
    Write-Step "Codex CLI $CodexVersion を準備しています（初回のみ数分かかる場合があります）"

    if (Test-Path -LiteralPath $cliDir) {
        $resolvedCli = [System.IO.Path]::GetFullPath($cliDir)
        $expectedCli = [System.IO.Path]::GetFullPath((Join-Path $installDir "cli"))
        if (-not [string]::Equals($resolvedCli, $expectedCli, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "安全のため、想定外の CLI フォルダーは削除できません: $resolvedCli"
        }
        Remove-Item -LiteralPath $cliDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $cliPackageDir -Force | Out-Null

    if ($CliSourceDirectory) {
        $resolvedSource = [System.IO.Path]::GetFullPath($CliSourceDirectory)
        $sourceNativeExe = Join-Path $resolvedSource "vendor\x86_64-pc-windows-msvc\bin\codex.exe"
        if (-not (Test-Path -LiteralPath $sourceNativeExe -PathType Leaf)) {
            throw "指定された Codex CLI コピー元が正しくありません: $resolvedSource"
        }
        Copy-Item -Path (Join-Path $resolvedSource "*") -Destination $cliPackageDir -Recurse -Force
    }
    else {
        $archive = Join-Path $env:TEMP "codex-$CodexVersion-win32-x64.tgz"
        $downloadUrl = "https://registry.npmjs.org/@openai/codex/-/codex-$CodexVersion-win32-x64.tgz"
        try {
            Invoke-WebRequest -Uri $downloadUrl -OutFile $archive -UseBasicParsing
            & tar.exe -xzf $archive -C $cliPackageDir --strip-components 1
            if ($LASTEXITCODE -ne 0) {
                throw "Codex CLI の展開に失敗しました（終了コード: $LASTEXITCODE）。"
            }
        }
        finally {
            if (Test-Path -LiteralPath $archive -PathType Leaf) {
                Remove-Item -LiteralPath $archive -Force
            }
        }
    }

    if (-not (Test-Path -LiteralPath $cliExe -PathType Leaf)) {
        throw "Codex CLI の実行ファイルを準備できませんでした。"
    }
    Set-Content -LiteralPath $versionFile -Value $CodexVersion -Encoding ASCII
}
else {
    Write-Step "既存の Codex CLI $installedVersion を使用します"
}

Write-Step "スタートメニューと自動起動を設定しています"
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($appShortcut)
$shortcut.TargetPath = $installExe
$shortcut.WorkingDirectory = $installDir
$shortcut.Description = "Codex のレート制限残量を通知領域に表示"
$shortcut.Save()

$installedUninstaller = Join-Path $installDir "Uninstall-CodexRateTray.ps1"
if (Test-Path -LiteralPath $installedUninstaller -PathType Leaf) {
    $shortcut = $shell.CreateShortcut($uninstallShortcut)
    $shortcut.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$installedUninstaller`""
    $shortcut.WorkingDirectory = $installDir
    $shortcut.Description = "Codex Rate Tray をアンインストール"
    $shortcut.Save()
}

if ($NoStartup) {
    Remove-ItemProperty -Path $runKeyPath -Name "CodexRateTray" -ErrorAction SilentlyContinue
}
else {
    New-Item -Path $runKeyPath -Force | Out-Null
    Set-ItemProperty -Path $runKeyPath -Name "CodexRateTray" -Value "`"$installExe`" --startup"
}

if (-not $NoLaunch) {
    Write-Step "Codex Rate Tray を起動しています"
    Start-Process -FilePath $installExe -WorkingDirectory $installDir
}

Write-Host ""
Write-Host "インストールが完了しました。" -ForegroundColor Green
Write-Host "通知領域のオレンジが5時間枠、緑が週枠の残量です。左クリックまたは右クリックで詳細を確認できます。"
if (-not $NoStartup) {
    Write-Host "Windows 起動時の自動起動も有効にしました。"
}
