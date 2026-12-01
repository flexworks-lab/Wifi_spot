param(
    [string]$OutputPath = (Join-Path $PSScriptRoot "FlexHotspot.ico")
)

$encodedPath = Join-Path $PSScriptRoot "FlexHotspot.ico.b64"
if (-not (Test-Path -LiteralPath $encodedPath)) {
    throw "Icon source file was not found: $encodedPath"
}

$encoded = (Get-Content -LiteralPath $encodedPath -Raw).Trim()
$bytes = [Convert]::FromBase64String($encoded)
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($OutputPath)) | Out-Null
[System.IO.File]::WriteAllBytes($OutputPath, $bytes)
Write-Host "Generated $OutputPath"
