[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    $compiler = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw ".NET Framework の C# コンパイラーが見つかりません。"
}

$source = Join-Path $PSScriptRoot "source\CodexRateTray.cs"
$output = Join-Path $PSScriptRoot "CodexRateTray.exe"
& $compiler /nologo /target:winexe /optimize+ /platform:anycpu `
    "/out:$output" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    $source
if ($LASTEXITCODE -ne 0) {
    throw "ビルドに失敗しました（終了コード: $LASTEXITCODE）。"
}
Write-Host "ビルド完了: $output"

