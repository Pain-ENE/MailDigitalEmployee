[CmdletBinding()]
param([switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'
$productRegistry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MailDigitalEmployee'
$actualDirectory = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
$rootPrefix = $actualDirectory + [IO.Path]::DirectorySeparatorChar
$dataDirectory = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MailDigitalEmployee')).TrimEnd([IO.Path]::DirectorySeparatorChar)
if ($actualDirectory -eq [IO.Path]::GetPathRoot($actualDirectory).TrimEnd('\') -or
    $actualDirectory -eq $dataDirectory -or $actualDirectory.StartsWith($dataDirectory + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $dataDirectory.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw '卸载目录范围不安全，已停止。' }
$manifestPath = Join-Path $actualDirectory 'installed-files.json'
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw '缺少安装文件清单，已停止卸载。请重新安装后再卸载。' }
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.Product -ne 'MailDigitalEmployee' -or
    -not [string]::Equals([IO.Path]::GetFullPath([string]$manifest.InstallDirectory).TrimEnd('\'), $actualDirectory, [StringComparison]::OrdinalIgnoreCase)) { throw '安装清单与当前目录不一致，已停止。' }
$files = @($manifest.Files)
if ($files.Count -eq 0 -or $files.Count -gt 100000 -or
    $files -notcontains 'MailDigitalEmployee.App.exe' -or $files -notcontains 'Uninstall.ps1' -or $files -notcontains 'installed-files.json') { throw '安装文件清单不完整，已停止。' }
$targets = [Collections.Generic.List[string]]::new()
$directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($relative in $files) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '[:*?"<>|]' -or
        @($relative -split '[\\/]' | Where-Object { $_ -eq '..' -or $_ -eq '.' -or $_ -eq '' }).Count -gt 0) { throw '安装文件清单包含不安全的相对路径，已停止。' }
    $target = [IO.Path]::GetFullPath((Join-Path $actualDirectory $relative))
    if (-not $target.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw '卸载文件超出安装目录，已停止。' }
    if (Test-Path -LiteralPath $target -PathType Container) { throw '文件清单包含目录，已停止。' }
    if ((Test-Path -LiteralPath $target) -and ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '文件清单包含链接，已停止。' }
    $directory = [IO.Path]::GetDirectoryName($target)
    while ($directory -and ($directory -eq $actualDirectory -or $directory.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase))) {
        if ((Test-Path -LiteralPath $directory) -and ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '安装目录包含链接，已停止。' }
        [void]$directories.Add($directory)
        $directory = [IO.Path]::GetDirectoryName($directory)
    }
    $targets.Add($target)
}
if ($VerifyOnly) { Write-Output 'PASS: manifest and all uninstall targets validated; no files or registry changed.'; exit 0 }
$registeredDirectory = (Get-ItemProperty -LiteralPath $productRegistry -Name InstallLocation).InstallLocation
if (-not [string]::Equals([IO.Path]::GetFullPath($registeredDirectory).TrimEnd('\'), $actualDirectory, [StringComparison]::OrdinalIgnoreCase)) { throw '此目录不是当前登记的安装位置，已停止卸载。' }
if (Get-Process -Name 'MailDigitalEmployee.App' -ErrorAction SilentlyContinue) { Write-Host '请先从托盘退出邮箱助手，再运行卸载。'; Read-Host '按回车退出'; exit 1 }
if ((Read-Host '卸载邮箱助手（保留配置与待办记录）？输入 Y 确认') -ne 'Y') { exit }
# All paths were resolved and checked above. Delete only files owned by this installation, never the directory tree.
foreach ($target in $targets | Where-Object { $_ -ne $manifestPath -and $_ -ne $PSCommandPath }) {
    if (Test-Path -LiteralPath $target -PathType Leaf) { Remove-Item -LiteralPath $target -Force }
}
$exe = Join-Path $actualDirectory 'MailDigitalEmployee.App.exe'
$shell = New-Object -ComObject WScript.Shell
try {
    foreach ($shortcut in @((Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) '邮件数字员工.lnk'), (Join-Path ([Environment]::GetFolderPath('Programs')) '邮件数字员工\邮件数字员工.lnk'))) {
        if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
            $link = $shell.CreateShortcut($shortcut)
            try { if ([string]::Equals($link.TargetPath, $exe, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $shortcut } }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
        }
    }
} finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) '邮件数字员工'
if ((Test-Path -LiteralPath $menu) -and @(Get-ChildItem -LiteralPath $menu -Force).Count -eq 0) { Remove-Item -LiteralPath $menu }
$runRegistry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startup = (Get-ItemProperty -LiteralPath $runRegistry -Name MailDigitalEmployee -ErrorAction SilentlyContinue).MailDigitalEmployee
if ($startup -and ($startup.StartsWith('"' + $exe + '"', [StringComparison]::OrdinalIgnoreCase) -or $startup.StartsWith($exe + ' ', [StringComparison]::OrdinalIgnoreCase))) { Remove-ItemProperty -LiteralPath $runRegistry -Name MailDigitalEmployee }
Remove-Item -LiteralPath $productRegistry
Remove-Item -LiteralPath $manifestPath -Force
Remove-Item -LiteralPath $PSCommandPath -Force
foreach ($directory in $directories | Sort-Object Length -Descending) {
    if ((Test-Path -LiteralPath $directory -PathType Container) -and @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) { Remove-Item -LiteralPath $directory -Force }
}
Write-Host '已卸载。配置、微软登录和待办记录已保留；安装目录中的其他文件不会删除。'
