# 让 Agent 安装邮箱助手

适用于能执行本机 PowerShell 的桌面 Agent。复制以下整段。它只负责安装和验证，不需要邮箱密码、令牌或扫码授权。

```text
请在当前用户的 Windows x64 电脑安装邮箱助手 MailDigitalEmployee 1.24.2。只安装，不启动程序，不配置或测试任何账号。无需管理员权限。

1. 检查操作系统架构为 x64，检查当前用户卸载项 HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\MailDigitalEmployee 的 DisplayVersion 和 InstallLocation。若已安装同版或更新版本且主程序存在，报告版本和路径后结束，不降级。若 MailDigitalEmployee.App 正在运行，提醒我从托盘退出，等我退出再继续，不强制结束进程。
2. 只从以下官方仓库的固定版本 Release 下载到新建的临时目录。不要下载源代码 ZIP，不要用第三方镜像或执行远程脚本。
https://github.com/Pain-ENE/MailDigitalEmployee/releases/download/v1.24.2/MailDigitalEmployee.Setup-1.24.2-win-x64.exe
3. 用 Get-FileHash -Algorithm SHA256 校验下载文件。期望值为
E4F3B7F56E8BADA84FAA7ED5A81692F046F8B0C5899B74DA1A566DB6BB5E6CD0
不匹配则停止，不执行。不能联网、磁盘不足或系统阻止运行时停止并说明原因，不绕过安全提示。
4. 使用 Start-Process -FilePath $exe -ArgumentList '--silent' -Wait -PassThru 安装。$exe 是刚刚校验的文件路径。不要加其他参数，不使用管理员权限。返回码非 0 时按下面的约定报告并停止。不能强制覆盖或删除目录。
5. 再读上述卸载项，核对 DisplayVersion 为 1.24.2，确认 InstallLocation 内存在 MailDigitalEmployee.App.exe 和 installed-files.json。核对主程序文件的 ProductVersion 以 1.24.2 为版本号。报告结果、安装路径、版本、SHA-256 及是否需要人工操作。不要启动主程序。
6. 全程不读取、上传、修改或清空邮箱助手的用户数据。不访问邮箱、聊天工具、微软账号或 Windows 凭据。不要求我在聊天中提供任何密钥。首次启动、密码设置和授权由我自己完成。
返回码 0 表示安装完成，2 表示参数错误，10 表示应用仍在运行，11 表示安装路径或已有安装不符合要求，12 表示安装未完成。
```

## 可复用的 PowerShell 安装步骤

以下代码可整体交给 Agent 执行。仅使用当前用户权限。覆盖安装前建议先在应用内备份历史。

```powershell
$ErrorActionPreference = 'Stop'
if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne 'X64' -or $env:OS -ne 'Windows_NT') {
    throw '需要 Windows x64'
}
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MailDigitalEmployee'
$version = [version]'1.24.2'
if (Test-Path -LiteralPath $key) {
    $old = Get-ItemProperty -LiteralPath $key
    if ([version]$old.DisplayVersion -ge $version) {
        if (!(Test-Path -LiteralPath (Join-Path $old.InstallLocation 'MailDigitalEmployee.App.exe') -PathType Leaf)) {
            throw '已有安装记录但缺少程序，请人工检查'
        }
        $old | Select-Object DisplayVersion, InstallLocation
        return
    }
}
if (Get-Process -Name 'MailDigitalEmployee.App' -ErrorAction SilentlyContinue) {
    throw '请先从系统托盘退出邮箱助手'
}
$dir = Join-Path ([IO.Path]::GetTempPath()) ('MailAssistant-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$exe = Join-Path $dir 'MailDigitalEmployee.Setup-1.24.2-win-x64.exe'
$url = 'https://github.com/Pain-ENE/MailDigitalEmployee/releases/download/v1.24.2/MailDigitalEmployee.Setup-1.24.2-win-x64.exe'
Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $exe
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
if ($hash -ne 'E4F3B7F56E8BADA84FAA7ED5A81692F046F8B0C5899B74DA1A566DB6BB5E6CD0') {
    throw '安装包哈希不匹配，停止执行'
}
$process = Start-Process -FilePath $exe -ArgumentList '--silent' -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "安装未完成，退出码 $($process.ExitCode)" }
$app = Get-ItemProperty -LiteralPath $key
$main = Join-Path $app.InstallLocation 'MailDigitalEmployee.App.exe'
$manifest = Join-Path $app.InstallLocation 'installed-files.json'
if ([version]$app.DisplayVersion -ne $version -or !(Test-Path -LiteralPath $main -PathType Leaf) -or
    !(Test-Path -LiteralPath $manifest -PathType Leaf) -or
    (Get-Item -LiteralPath $main).VersionInfo.ProductVersion -notmatch '^1\.24\.2($|[.+-])') {
    throw '安装后验证失败，请人工检查'
}
[pscustomobject]@{ Version = $app.DisplayVersion; Path = $app.InstallLocation; SHA256 = $hash }
```

静默安装沿用已登记的安装目录。首次安装默认在 `%LOCALAPPDATA%\Programs\MailDigitalEmployee`。如要选择其他路径，请改用图形安装器。静默安装阶段不启动邮箱助手，程序的首次配置与开机启动偏好在首次运行时处理。
