<#
.SYNOPSIS
    端到端验证一键脚本。

.DESCRIPTION
    1) 生成一张只给 127.0.0.1 用的自签证书（PFX，放在临时目录）
    2) 起两个假 S3 服务：明文 9000 + TLS 9443
    3) 跑 tools\e2etest 的两套用例（HTTP / HTTPS 对照）
    4) 收尾：停掉服务、删掉临时证书

.EXAMPLE
    pwsh -File tools\e2etest\run-e2e.ps1
#>
[CmdletBinding()]
param(
    [string] $Python = 'python',
    [int]    $HttpPort = 9000,
    [int]    $TlsPort = 9443,
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$mock = Join-Path $root 'tools\mocks3\mock_s3.py'
$proj = Join-Path $root 'tools\e2etest\e2etest.csproj'

if (-not (Test-Path $mock)) { throw "找不到假服务：$mock" }

$pfx = Join-Path $env:TEMP 'r2m-mocks3-local.pfx'
$certPem = Join-Path $env:TEMP 'r2m-mocks3-local-cert.pem'
$keyPem = Join-Path $env:TEMP 'r2m-mocks3-local-key.pem'
$pfxPassword = 'r2m-mocks3'

function Wait-Port([int] $Port, [int] $Seconds = 15) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $ok = Test-NetConnection -ComputerName 127.0.0.1 -Port $Port -InformationLevel Quiet -WarningAction SilentlyContinue
        if ($ok) { return $true }
        Start-Sleep -Milliseconds 400
    }
    return $false
}

# ---------------------------------------------------------------- 自签证书

Write-Host '==> 生成自签证书（CN=r2m-mocks3-local，仅 127.0.0.1）' -ForegroundColor Cyan

# 用 openssl 生成 PEM：
# .NET 导出的 PFX 里私钥是微软 CSP 格式，OpenSSL 3 读不了（key values mismatch），
# 而假服务用的是 Python 的 ssl（OpenSSL），所以这里统一走 PEM。
$openssl = Get-Command openssl -ErrorAction SilentlyContinue
if (-not $openssl) {
    $candidate = 'D:\Program Files\Git\usr\bin\openssl.exe'
    if (Test-Path $candidate) { $openssl = Get-Item $candidate }
}

if (-not $openssl) {
    throw '找不到 openssl，无法生成 TLS 证书（Git for Windows 自带：D:\Program Files\Git\usr\bin\openssl.exe）'
}

$opensslPath = if ($openssl -is [System.Management.Automation.ApplicationInfo]) { $openssl.Source } else { $openssl.FullName }

& $opensslPath req -x509 -newkey rsa:2048 -nodes `
    -keyout $keyPem -out $certPem -days 30 `
    -subj '/CN=r2m-mocks3-local' `
    -addext 'subjectAltName=IP:127.0.0.1' 2>$null

if ($LASTEXITCODE -ne 0) { throw 'openssl 生成自签证书失败' }

# ---------------------------------------------------------------- 起服务

$httpProc = $null
$tlsProc = $null

try {
    Write-Host "==> 启动假 S3：明文 $HttpPort / TLS $TlsPort" -ForegroundColor Cyan

    $httpProc = Start-Process -FilePath $Python -ArgumentList @($mock, "$HttpPort") -PassThru -WindowStyle Hidden

    $env:MOCK_S3_TLS_CERT = $certPem
    $env:MOCK_S3_TLS_KEY = $keyPem
    $tlsProc = Start-Process -FilePath $Python -ArgumentList @($mock, "$TlsPort") -PassThru -WindowStyle Hidden
    $env:MOCK_S3_TLS_CERT = $null
    $env:MOCK_S3_TLS_KEY = $null
    $env:MOCK_S3_TLS_PFX = $null
    $env:MOCK_S3_TLS_PASSWORD = $null

    if (-not (Wait-Port $HttpPort)) { throw "明文假服务没起来（端口 $HttpPort）" }
    if (-not (Wait-Port $TlsPort)) { throw "TLS 假服务没起来（端口 $TlsPort）" }

    if (-not $SkipBuild) {
        Write-Host '==> 编译测试工程' -ForegroundColor Cyan
        & dotnet build $proj -c Release --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw '测试工程编译失败' }
    }

    Write-Host '==> 跑端到端用例' -ForegroundColor Cyan
    $exe = Join-Path $root 'tools\e2etest\bin\Release\net10.0-windows\e2etest.exe'
    & $exe
    $code = $LASTEXITCODE
}
finally {
    if ($httpProc) { Stop-Process -Id $httpProc.Id -Force -ErrorAction SilentlyContinue }
    if ($tlsProc) { Stop-Process -Id $tlsProc.Id -Force -ErrorAction SilentlyContinue }
    foreach ($file in @($pfx, $certPem, $keyPem)) {
        if (Test-Path $file) { Remove-Item $file -Force -ErrorAction SilentlyContinue }
    }
}

if ($code -ne 0) { exit $code }
Write-Host '==> 端到端验证通过' -ForegroundColor Green
