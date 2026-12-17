# Instalador do Backup Escola.
# Uso (PowerShell):  irm https://github.com/Fernando-Kehrwald/backup/releases/latest/download/instalar.ps1 | iex
# Baixa o Servidor.exe e/ou o Cliente.exe da ultima versao publicada no GitHub,
# cria atalhos na Area de Trabalho e abre o programa. Nao precisa de .NET instalado.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }

$repo = 'Fernando-Kehrwald/backup'
$base = "https://github.com/$repo/releases/latest/download"
$dest = Join-Path $env:LOCALAPPDATA 'Programs\BackupEscola'

Write-Host ''
Write-Host '  ==============================================' -ForegroundColor Cyan
Write-Host '   Backup Escola - instalacao'                    -ForegroundColor Cyan
Write-Host '  ==============================================' -ForegroundColor Cyan
Write-Host ''
Write-Host '   1) Servidor  (computador central)'
Write-Host '   2) Cliente   (notebook que sera copiado/restaurado)'
Write-Host '   3) Os dois'
Write-Host ''

$opcao = $env:BACKUP_ESCOLA_APP
if (-not $opcao) { $opcao = Read-Host '  Escolha 1, 2 ou 3 (Enter = 1)' }
switch -Regex ($opcao) {
    '^\s*(2|c)' { $apps = @('Cliente') }
    '^\s*(3|a|o)' { $apps = @('Servidor', 'Cliente') }
    default { $apps = @('Servidor') }
}

New-Item -ItemType Directory -Force -Path $dest | Out-Null
$desktop = [Environment]::GetFolderPath('Desktop')
$shell = New-Object -ComObject WScript.Shell

foreach ($app in $apps) {
    $exe = Join-Path $dest "$app.exe"
    Write-Host ''
    Write-Host "  Baixando $app.exe (cerca de 60 MB)..." -ForegroundColor Yellow
    $running = Get-Process -Name $app -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "  O $app esta aberto. Feche-o e execute a instalacao de novo." -ForegroundColor Red
        continue
    }
    Invoke-WebRequest -Uri "$base/$app.exe" -OutFile "$exe.download" -UseBasicParsing
    Move-Item -Force "$exe.download" $exe
    Unblock-File $exe -ErrorAction SilentlyContinue

    $lnk = $shell.CreateShortcut((Join-Path $desktop "Backup Escola - $app.lnk"))
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $dest
    $lnk.IconLocation = "$exe,0"
    $lnk.Save()
    Write-Host "  OK: $exe" -ForegroundColor Green
    Write-Host "  Atalho criado na Area de Trabalho: 'Backup Escola - $app'" -ForegroundColor Green
}

try { Invoke-WebRequest -Uri "$base/Manual.html" -OutFile (Join-Path $dest 'Manual.html') -UseBasicParsing } catch { }

Write-Host ''
Write-Host "  Instalado em: $dest" -ForegroundColor Cyan
if ($apps -contains 'Cliente') {
    Write-Host '  Dica: para usar pelo pendrive, copie o Cliente.exe dessa pasta para o pendrive.' -ForegroundColor Cyan
}

$abrir = $apps[0]
$exeAbrir = Join-Path $dest "$abrir.exe"
if (Test-Path $exeAbrir) {
    Write-Host "  Abrindo o $abrir..." -ForegroundColor Cyan
    Start-Process -FilePath $exeAbrir -WorkingDirectory $dest
}
Write-Host ''
