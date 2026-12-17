# Backup Escola

Sistema **centralizado** de backup e restauração para migrar os arquivos de 20 ou mais notebooks escolares (Windows 10/11) para equipamentos novos, controlado a partir de um único computador.

* **Servidor.exe**: painel no computador central. Recebe as conexões, inicia e acompanha os backups, guarda os arquivos organizados por responsável, computador, data e usuário, verifica a integridade (quantidade, tamanho e SHA-256), gera relatórios HTML/CSV e comanda as restaurações.
* **Cliente.exe**: programa portátil, sem instalação, que roda do pendrive em cada notebook. Encontra o servidor sozinho na rede, informa o equipamento e espera ordens. Nunca inicia um backup por conta própria.

## ⬇ Download (sem compilar nada)

| | Link direto |
|---|---|
| **Servidor** (computador central) | [**Baixar Servidor.exe**](https://github.com/Fernando-Kehrwald/backup/releases/latest/download/Servidor.exe) |
| **Cliente** (cada notebook / pendrive) | [**Baixar Cliente.exe**](https://github.com/Fernando-Kehrwald/backup/releases/latest/download/Cliente.exe) |
| Tudo junto, com manual | [BackupEscola.zip](https://github.com/Fernando-Kehrwald/backup/releases/latest/download/BackupEscola.zip) |

Baixe e dê dois cliques. Não há instalação e o .NET não é necessário. Se o Windows mostrar **"O Windows protegeu o computador"**, clique em **Mais informações → Executar assim mesmo**.

### Ou instale com um comando

Abra o **PowerShell** (tecla Windows, digite *PowerShell*, Enter), cole a linha abaixo e tecle Enter:

```powershell
irm https://github.com/Fernando-Kehrwald/backup/releases/latest/download/instalar.ps1 | iex
```

Ele pergunta se é o Servidor ou o Cliente, baixa a versão mais recente, cria um atalho na Área de Trabalho e abre o programa. Para atualizar, rode o mesmo comando de novo.

Os executáveis são gerados automaticamente pelo GitHub (aba [Actions](https://github.com/Fernando-Kehrwald/backup/actions)) a cada alteração do código, e ficam em [Releases](https://github.com/Fernando-Kehrwald/backup/releases).

## Destaques

* Modos **Rápido**, **Completo**, **Personalizado** e **Incremental**, com configuração geral ou por notebook (árvore de pastas remota).
* Encontra as pastas pessoais **reais**: redirecionadas, no OneDrive, de todos os usuários, pastas personalizadas do perfil e arquivos pessoais espalhados pelos discos (varredura complementar que ignora o sistema).
* **Chrome, Edge e Firefox**: favoritos, configurações, lista de extensões, histórico (opcional) e orientação oficial para senhas.
* **20+ notebooks** ao mesmo tempo, com fila, prioridade, limite de simultâneos e limite de velocidade global e por notebook.
* **Retomada** do ponto exato após queda de rede, desligamento do notebook ou reinício do servidor (estado em SQLite). Repetição só dos arquivos com erro.
* Arquivos em uso lidos via **Cópia de Sombra (VSS)**. Arquivos somente na nuvem (OneDrive) listados sem baixar.
* **Restauração** pelo mesmo cliente, com mapeamento de usuários, seleção de pastas e arquivos e tratamento de conflitos (manter ambos, substituir, ignorar, substituir se mais recente).
* Nunca apaga nada dos notebooks. Os arquivos ficam no formato original, com as datas preservadas.

## Início rápido

1. Baixe os executáveis (links acima). Para compilar você mesmo, veja [docs/COMPILACAO.md](docs/COMPILACAO.md).
2. Abra o `Servidor.exe` no computador central e escolha a pasta de destino.
3. Abra o `Cliente.exe` (pendrive) em cada notebook.
4. No servidor, clique em **Iniciar backup de todos**.

## Documentação

| Documento | Conteúdo |
|---|---|
| [docs/MANUAL.md](docs/MANUAL.md) | Manual de uso completo, em português |
| [docs/REDE_FIREWALL.md](docs/REDE_FIREWALL.md) | Portas, firewall, descoberta, desempenho |
| [docs/COMPILACAO.md](docs/COMPILACAO.md) | Como compilar e a estrutura do código |
| [docs/ARQUITETURA.md](docs/ARQUITETURA.md) | Arquitetura, protocolo, fluxos e banco de dados |
| [docs/TESTES.md](docs/TESTES.md) | Testes automatizados e roteiro de validação |
| [docs/LIMITACOES.md](docs/LIMITACOES.md) | Limitações conhecidas |

## Tecnologia

C# / .NET 10, WPF (servidor), Windows Forms (cliente), SQLite, TCP/UDP próprios, SHA-256, WMI e VSS. Os executáveis são arquivos únicos autocontidos para Windows x64: não precisam do .NET instalado.
