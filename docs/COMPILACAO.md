# Compilação

## Compilação automática no GitHub

O arquivo `.github/workflows/release.yml` compila tudo em uma máquina Windows do GitHub a cada envio de código. No branch principal, ele também publica uma Release com `Servidor.exe`, `Cliente.exe`, `BackupEscola.zip` e `instalar.ps1`. Assim ninguém precisa compilar: basta baixar pelos links do README. Para gerar de novo sem alterar código, use **Actions → Gerar executáveis → Run workflow**.

## Requisitos

* **.NET SDK 10** (gratuito): https://dotnet.microsoft.com/download/dotnet/10.0
* Windows 10/11 (recomendado) ou Linux/macOS. A compilação cruzada para Windows funciona porque `EnableWindowsTargeting` está ativado em `Directory.Build.props`.
* Opcional: Visual Studio 2026 ou VS Code com C# Dev Kit, para abrir `BackupEscola.sln`.

O primeiro build precisa de internet para baixar os pacotes NuGet e o runtime do Windows.

## Gerando os executáveis

### Windows

Clique duas vezes em `build\build.cmd` ou, no PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

Para pular os testes:

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1 -SkipTests
```

### Linux/macOS

```bash
./build/build.sh
```

```bash
./build/build.sh --skip-tests
```

### Resultado

```
dist\
├── Servidor.exe          (~60 MB, autocontido, não precisa do .NET instalado)
├── Cliente.exe           (~50 MB, autocontido, roda do pendrive)
├── Manual.html / Manual.md
├── REDE_FIREWALL.md / LIMITACOES.md
└── servidor.txt.exemplo
```

Os executáveis são *single-file* (arquivo único), *self-contained* (com o runtime do .NET embutido) e comprimidos. Na primeira execução, o Windows pode levar alguns segundos para abrir porque descompacta o runtime em memória.

## Comandos manuais

```bash
dotnet build BackupEscola.sln -c Release
```

```bash
dotnet test tests/BackupEscola.Tests -c Release
```

```bash
dotnet publish src/Servidor/Servidor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/Servidor
```

```bash
dotnet publish src/Cliente/Cliente.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/Cliente
```

## Estrutura do código

```
BackupEscola.sln
├── src/
│   ├── BackupEscola.Shared/      protocolo, mensagens, transferência, utilitários (multiplataforma)
│   ├── BackupEscola.ClientCore/  lógica do cliente: coleta de informações, varredura, navegadores, restauração
│   ├── BackupEscola.ServerCore/  lógica do servidor: SQLite, fila, jobs, verificação, relatórios
│   ├── Cliente/                  interface do Cliente.exe (Windows Forms)
│   └── Servidor/                 interface do Servidor.exe (WPF)
├── tests/BackupEscola.Tests/     testes unitários e ponta a ponta (xUnit)
├── build/                        scripts de compilação
├── assets/                       ícone
└── docs/                         documentação
```

A lógica fica nas bibliotecas `*Core`, que não dependem de interface. Por isso ela é testável em qualquer sistema. O acesso ao Windows (WMI, registro, VSS) fica isolado em `WindowsEnvironment`, atrás da interface `IClientEnvironment`. Os testes usam um `FakeEnvironment` que simula perfis, pastas redirecionadas, discos e navegadores.

Detalhes do projeto: [ARQUITETURA.md](ARQUITETURA.md).

## Manual em HTML

`docs/Manual.html`, aberto pelo botão **Ajuda** do servidor, é gerado a partir de `docs/MANUAL.md`:

```bash
pip install markdown
```

```bash
python build/gerar_manual.py
```

## Assinatura digital (opcional)

Executáveis sem assinatura podem disparar o aviso do SmartScreen ("O Windows protegeu o computador"). Clique em **Mais informações → Executar assim mesmo**. Para evitar o aviso, assine com um certificado de assinatura de código:

```powershell
signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /a dist\Servidor.exe dist\Cliente.exe
```
