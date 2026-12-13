param([string]$Dotnet = 'dotnet', [switch]$NoRestore)
$ErrorActionPreference = 'Stop'
$desktopRoot = Split-Path $PSScriptRoot -Parent
$appProject = Join-Path $desktopRoot 'src\MailDigitalEmployee.App\MailDigitalEmployee.App.csproj'
$projectXml = [xml](Get-Content -LiteralPath $appProject -Raw)
$version = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '主程序版本号无效。' }
$publishDirectory = Join-Path $desktopRoot ('publish\win-x64-' + $version)
$outputDirectory = Join-Path $desktopRoot 'dist'
if (Test-Path -LiteralPath $publishDirectory) {
    throw 'Use a clean publish directory for this version.'
}
$restoreArguments = @()
if ($NoRestore) { $restoreArguments += '--no-restore' }
& $Dotnet publish $appProject -c Release -r win-x64 --self-contained true -o $publishDirectory -m:1 -p:UseSharedCompilation=false -p:DebugSymbols=false -p:DebugType=None -p:IncludeSourceRevisionInInformationalVersion=false -p:NuGetAudit=false @restoreArguments
if ($LASTEXITCODE -ne 0) { throw '应用发布失败。' }
$payload = Join-Path $PSScriptRoot 'payload.zip'
Add-Type -AssemblyName System.IO.Compression
if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload }
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $payload)
& $Dotnet publish (Join-Path $PSScriptRoot 'MailDigitalEmployee.Setup.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -m:1 -p:UseSharedCompilation=false -p:DebugSymbols=false -p:DebugType=None -p:IncludeSourceRevisionInInformationalVersion=false -p:NuGetAudit=false -o $outputDirectory @restoreArguments
if ($LASTEXITCODE -ne 0) { throw '安装包发布失败。' }
Write-Host (Join-Path $outputDirectory 'MailDigitalEmployee.Setup.exe')
