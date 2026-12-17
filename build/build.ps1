<#
.SYNOPSIS
  Compila o Backup Escola e gera dist\Servidor.exe e dist\Cliente.exe (executáveis únicos, sem instalação).
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\build.ps1
  powershell -ExecutionPolicy Bypass -File build\build.ps1 -SkipTests
#>
param(
    [switch]$SkipTests,
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host "O .NET SDK 10 não foi encontrado. Baixe em https://dotnet.microsoft.com/download/dotnet/10.0" -ForegroundColor Red
    exit 1
}
$sdk = (dotnet --version)
Write-Host "Usando .NET SDK $sdk"
if (-not $sdk.StartsWith("10.") -and -not $sdk.StartsWith("11.")) {
    Write-Host "Atenção: é necessário o .NET SDK 10 ou superior." -ForegroundColor Yellow
}

if (-not $SkipTests) {
    Write-Host "`n== Executando testes ==" -ForegroundColor Cyan
    dotnet test tests/BackupEscola.Tests -c $Configuration
    if ($LASTEXITCODE -ne 0) { Write-Host "Testes falharam." -ForegroundColor Red; exit 1 }
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

foreach ($app in @("Servidor", "Cliente")) {
    Write-Host "`n== Publicando $app ==" -ForegroundColor Cyan
    dotnet publish "src/$app/$app.csproj" -c $Configuration -r $Runtime --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -o "artifacts/$app"
    if ($LASTEXITCODE -ne 0) { Write-Host "Falha ao publicar $app." -ForegroundColor Red; exit 1 }
    Copy-Item "artifacts/$app/$app.exe" $dist
}

Copy-Item "docs/Manual.html" $dist -ErrorAction SilentlyContinue
Copy-Item "docs/MANUAL.md" (Join-Path $dist "Manual.md") -ErrorAction SilentlyContinue
Copy-Item "docs/REDE_FIREWALL.md", "docs/LIMITACOES.md" $dist -ErrorAction SilentlyContinue
Copy-Item "build/servidor.txt.exemplo" $dist -ErrorAction SilentlyContinue

Write-Host "`nPronto! Arquivos em: $dist" -ForegroundColor Green
Get-ChildItem $dist | Format-Table Name, @{n="Tamanho (MB)"; e={[math]::Round($_.Length / 1MB, 1)}}
