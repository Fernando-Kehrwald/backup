# Arquitetura do Backup Escola

Este documento descreve como o sistema foi projetado: a arquitetura, as tecnologias escolhidas, a estrutura de diretórios e o fluxo de comunicação entre o cliente e o servidor.

## 1. Visão geral

```
            ┌──────────────────────── Rede local (sem internet) ────────────────────────┐
            │                                                                           │
  ┌─────────┴─────────┐   UDP 45801 (descoberta)    ┌──────────────────────────────────┐ │
  │  Cliente.exe      │ ──── broadcast ───────────► │  Servidor.exe (computador central)│ │
  │  (notebook, via   │ ◄─── resposta unicast ───── │                                  │ │
  │   pendrive)       │                             │  • painel WPF                     │ │
  │                   │   TCP 45800 (1 conexão      │  • fila / agendador               │ │
  │  agente passivo:  │   full-duplex por notebook) │  • gravação em disco              │ │
  │  executa comandos │ ◄══════════════════════════►│  • SQLite (progresso/histórico)   │ │
  └─────────┬─────────┘                             │  • relatórios HTML/CSV            │ │
            │                                       └──────────────┬───────────────────┘ │
            └──────────────────────────────────────────────────────┼─────────────────────┘
                                                                   ▼
                                                  D:\BACKUPS_ESCOLA\  (pasta, disco ou HD externo)
```

* **O servidor comanda tudo.** O cliente é um agente que se conecta, informa os dados do equipamento e espera ordens. Ele nunca começa um backup sozinho.
* **Uma conexão TCP por notebook** leva os comandos e os dados ao mesmo tempo, nos dois sentidos, em quadros (frames) binários.
* **O servidor pede os arquivos (modelo "pull").** O SQLite do servidor guarda a lista de arquivos de cada trabalho e a situação de cada um. Por isso o servidor sabe exatamente o que falta pedir. É isso que permite retomar, repetir só as falhas, controlar a velocidade e manter uma fila.

## 2. Tecnologias

| Item | Escolha | Motivo |
|---|---|---|
| Linguagem | C# 13 | gratuita, estável, fácil de manter |
| Plataforma | .NET 10 (LTS) | suporte ao Windows 10 (1607 ou mais recente) e ao Windows 11 |
| Interface do servidor | WPF | interface moderna, com DataGrid e bindings |
| Interface do cliente | Windows Forms | leve e simples, uma única janela |
| Banco de dados | SQLite (Microsoft.Data.Sqlite) | um único arquivo, sem serviço instalado |
| Comunicação | TCP/IP com quadros binários próprios | rápido e sem dependências |
| Descoberta | UDP broadcast | encontra o servidor sem digitar o IP |
| Integridade | SHA-256 incremental | calculado durante a transferência, sem reler o arquivo |
| Informações do hardware | WMI (System.Management) | fabricante, modelo e número de série |
| Arquivos em uso | VSS (cópia de sombra) como alternativa | lê arquivos bloqueados quando o cliente é administrador |
| Distribuição | executáveis únicos e autocontidos (`win-x64`) | não exigem instalar o .NET nem outros programas |

## 3. Estrutura de diretórios

```
BackupEscola.sln
Directory.Build.props              propriedades comuns de compilação
build/
  build.ps1 / build.cmd            compilação no Windows (gera dist\Servidor.exe e dist\Cliente.exe)
  build.sh                         compilação cruzada em Linux/macOS
src/
  BackupEscola.Shared/             código comum (protocolo, modelos, utilitários)
    Protocol/  FramedConnection, Messages, Discovery, FileTransfer
    Model/     MachineInfo, BackupPlan, RestoreOptions, enums
    Util/      RateLimiter, SpeedMeter, PathUtil, FolderNames, Formatting, FileClassifier
  BackupEscola.ClientCore/         lógica do cliente (multiplataforma, com partes só para Windows)
    AgentClient        laço de conexão, reconexão e despacho de comandos
    WindowsEnvironment usuários, pastas conhecidas (inclusive redirecionadas), discos e WMI
    Scanner            varredura recursiva, exclusões, OneDrive, duplicados
    BrowserBackup      Chrome, Edge e Firefox (favoritos, histórico, extensões)
    RestoreReceiver    gravação da restauração e política de conflitos
    ShadowCopy         VSS para arquivos em uso
  BackupEscola.ServerCore/         lógica do servidor (sem interface, por isso testável)
    BackupServer       escuta TCP e responde à descoberta UDP
    ClientSession      uma sessão por notebook
    JobManager         agendador, fila, prioridades e limites
    BackupJob          trabalho de backup (varredura, transferência, nova tentativa, verificação)
    RestoreJob         trabalho de restauração
    Database           persistência SQLite
    ReportGenerator    relatórios HTML e CSV
  Servidor/                        aplicativo WPF  -> Servidor.exe
  Cliente/                         aplicativo WinForms -> Cliente.exe
tests/
  BackupEscola.Tests/              testes automatizados (xUnit), inclusive backup e restauração ponta a ponta
docs/                              manuais
```

## 4. Protocolo

### 4.1 Quadro (frame)

```
┌──────────────┬───────────┬──────────────────────────────┐
│ tamanho (4B) │ tipo (1B) │ conteúdo (tamanho bytes)      │
└──────────────┴───────────┴──────────────────────────────┘
tipo 1 = mensagem JSON (polimórfica, campo "$t")
tipo 2 = bloco de dados: jobId (8B) + fileId (8B) + bytes (até 1 MiB)
```

### 4.2 Mensagens principais

| Sentido | Mensagem | Uso |
|---|---|---|
| C→S | `Hello` | identificação, dados do hardware, usuários, discos |
| S→C | `Welcome` | aceita a conexão |
| S→C | `ListDir` / C→S `DirListing` | navegar nas pastas do notebook a partir do servidor |
| S→C | `StartScan` | varredura com o plano de backup |
| C→S | `ScanProgress`, `ScanBatch` (lotes de 2000), `ScanDone` | lista de arquivos encontrados |
| S→C | `SendFiles` (lote de arquivos com deslocamento) | o servidor pede os arquivos |
| C→S | `FileBegin` → `Chunk`… → `FileEnd(sha256)` / `FileError` | envio em fluxo contínuo |
| C→S | `BatchDone` / `BatchAborted` | fim do lote |
| S→C | `AbortJob` | pausar ou cancelar |
| S→C | `RestoreBegin`, `RestorePrepare` / C→S `RestorePrepared` | restauração: o cliente decide, para cada arquivo, entre gravar, ignorar ou continuar de onde parou |
| S→C | `FileBegin` → `Chunk`… → `FileEnd` / C→S `RestoreFileResult` | dados da restauração |
| S→C | `RestoreEnd` / C→S `RestoreCompleted` | pós-processamento (favoritos) |
| S→C | `ClientStatus` | texto e progresso exibidos no notebook |
| ambos | `Ping` / `Pong` | detecção de queda (tempo limite de 45 s) |

### 4.3 Fluxo de um backup

```
Servidor                                   Cliente
  │  StartScan(plano)  ───────────────────►  │ resolve usuários, pastas conhecidas e redirecionamentos
  │                                          │ percorre as pastas (recursivo, com exclusões e sem duplicados)
  │  ◄──────────── ScanBatch × N, ScanDone   │
  │ grava o manifesto no SQLite              │
  │ (incremental: marca os inalterados)      │
  │ entra na fila → ganha uma vaga           │
  │  SendFiles(lote 1) ───────────────────►  │
  │  SendFiles(lote 2) ───────────────────►  │ (até 2 lotes em andamento = fluxo sem pausas)
  │  ◄─── FileBegin, Chunk…, FileEnd(sha)    │ lê o arquivo, calcula o SHA-256 e envia
  │ grava "arquivo.bkpart" e calcula o hash  │
  │ hashes iguais → renomeia e aplica datas  │
  │  ◄──────────────────────── BatchDone     │
  │ …                                        │
  │ fim da passada → repete as falhas        │
  │ verificação (quantidade, tamanho, hash)  │
  │ Relatório.html e .csv → libera a vaga    │
```

* **Arquivos pequenos:** vários arquivos seguem no mesmo lote, um atrás do outro, num buffer de 1 MiB, sem esperar confirmação a cada arquivo.
* **Arquivos grandes:** seguem em blocos de 1 MiB. Nunca se carrega o arquivo inteiro na memória.
* **Retomada:** o tamanho do `.bkpart` define a partir de qual byte continuar. Os dois lados recalculam o hash do trecho já transferido.
* **Controle de velocidade:** um balde de fichas (token bucket) por notebook e outro geral, aplicados na leitura do servidor. A contrapressão do TCP desacelera o cliente.

### 4.4 Fluxo de uma restauração

```
Servidor                                     Cliente (notebook novo)
  │ RestoreBegin(mapa de usuários, conflito) ►  │
  │ RestorePrepare(lote de caminhos lógicos) ►  │ calcula o destino real (pastas conhecidas do novo usuário)
  │  ◄────────── RestorePrepared(decisões)      │ aplica a política: manter ambos, substituir, ignorar ou só se mais recente
  │ FileBegin, Chunk…, FileEnd(sha) ─────────►  │ grava ".bkpart", confere o hash, renomeia, aplica as datas
  │  ◄────────────────────── RestoreFileResult  │
  │ RestoreEnd ──────────────────────────────►  │ aplica os favoritos (Chrome/Edge) se o navegador estiver fechado
  │  ◄─────────────────────── RestoreCompleted  │
  │ relatório da restauração                    │
```

## 5. Estados de um trabalho

```
AguardandoConexao ─► Analisando ─┬─► Analisado (só análise)
                                 └─► NaFila ─► Transferindo ─► Verificando ─► Concluído
                                                │    ▲                     └─► ConcluídoComPendências
                                     Pausado ◄──┤    │
                               Interrompido ◄───┘ (queda, servidor reiniciado: retoma sozinho ao reconectar)
                                    Cancelado / Falhou
```

## 6. Banco de dados (SQLite, `%LOCALAPPDATA%\BackupEscola\servidor.db`)

* `machines`: identificação editável (responsável, patrimônio, setor, observações, pasta, prioridade, limite de velocidade, plano individual) e os últimos dados do equipamento.
* `jobs`: cada backup ou restauração: tipo, modo, plano, estado, pasta de destino, totais e horários.
* `files`: manifesto de cada trabalho: caminho de origem, caminho lógico, tamanho, data, estado, tentativas, SHA-256 e erro.
* `issues`: ocorrências da varredura: somente na nuvem, inacessível, navegador aberto, etc.
* `job_log`: histórico de cada operação.
* `settings`: configurações.

O banco usa o modo WAL. As atualizações de estado dos arquivos são gravadas em transações agrupadas a cada 300 ms, o que garante desempenho e permite retomar depois de uma queda de energia.

## 7. Organização no disco do servidor

```
<Destino>\<padrão de nome>\<dd-MM-aaaa_HH-mm>\
    <Usuário>\Área de Trabalho | Documentos | Downloads | Imagens | Vídeos | Músicas | Favoritos | OneDrive | Navegadores | (demais pastas do perfil)
    Público\...
    Outros Arquivos\Disco C\..., Disco D\...
    Relatório.html   Relatório.csv   _info_backup.json
<Destino>\Relatório Geral.html / .csv
```

Os arquivos ficam no formato original e podem ser abertos direto pelo Explorador de Arquivos. O sistema não usa nenhum formato proprietário. O pequeno `_info_backup.json` permite restaurar mesmo sem o banco de dados, por exemplo depois de levar o HD externo para outro computador.
