[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
param(
    [switch]$Force
)

$localAppData = [IO.Path]::GetFullPath(
    [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
).TrimEnd([IO.Path]::DirectorySeparatorChar)
$dataPath = [IO.Path]::GetFullPath(
    [IO.Path]::Combine($localAppData, 'MailDigitalEmployee')
).TrimEnd([IO.Path]::DirectorySeparatorChar)

$actualParent = [IO.Path]::GetDirectoryName($dataPath)
$actualName = [IO.Path]::GetFileName($dataPath)
if (-not [string]::Equals($actualParent, $localAppData, [StringComparison]::OrdinalIgnoreCase) -or
    -not [string]::Equals($actualName, 'MailDigitalEmployee', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Safety check failed: unexpected data path.'
}

Write-Host ''
if ((Test-Path -LiteralPath (Join-Path $dataPath 'promotion-access.bin')) -or
    (Test-Path -LiteralPath (Join-Path $dataPath 'Backups'))) {
    Write-Warning 'Password-protected workspace. Use Settings > Data Management in Mail Assistant.'
    if (-not $Force) { Read-Host 'Press Enter to close' }
    exit 1
}
Write-Host 'Mail Digital Employee - Reset Configuration' -ForegroundColor Cyan
Write-Host "Target: $dataPath"
Write-Host ''
Write-Host 'This removes:'
Write-Host '  - Mail and model settings'
Write-Host '  - Microsoft To Do sign-in token'
Write-Host '  - Processed-message deduplication state'
Write-Host '  - Synced/ignored history and local logs'
Write-Host '  - ALL built-in tasks, reports and recently deleted tasks (cannot be recovered)'
Write-Host ''

if (-not $Force) {
    $answer = Read-Host 'Type RESET to continue'
    if ($answer -cne 'RESET') {
        Write-Host 'Cancelled. Nothing was changed.' -ForegroundColor Yellow
        exit 0
    }
}

if ($PSCmdlet.ShouldProcess($dataPath, 'Stop the app and delete all local application data')) {
    Get-Process -Name 'MailDigitalEmployee.App' -ErrorAction SilentlyContinue |
        Stop-Process -Force -ErrorAction SilentlyContinue

    if (Test-Path -LiteralPath $dataPath -PathType Container) {
        $files = @(Get-ChildItem -LiteralPath $dataPath -File -Recurse -Force -ErrorAction SilentlyContinue)
        $fileCount = $files.Count
        $byteCount = ($files | Measure-Object -Property Length -Sum).Sum
        Remove-Item -LiteralPath $dataPath -Recurse -Force -ErrorAction Stop
        Write-Host "Reset complete. Removed $fileCount files ($byteCount bytes)." -ForegroundColor Green
    }
    else {
        Write-Host 'Nothing to remove. The app is already in first-run state.' -ForegroundColor Green
    }
}

if (-not $Force) {
    Write-Host ''
    Read-Host 'Press Enter to close'
}
