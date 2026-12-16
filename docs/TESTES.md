# Testes

## 1. Testes automatizados

```bash
dotnet test tests/BackupEscola.Tests -c Release
```

Os testes sobem um **servidor real** e **clientes reais**, que conversam por TCP na máquina local. O ambiente Windows dos notebooks é simulado por `FakeEnvironment`, com perfis, pastas redirecionadas, OneDrive, discos e navegadores.

| Teste | O que verifica |
|---|---|
| `CompleteBackup_OrganizesVerifiesAndReports` | Modo Completo: organização em pastas em português, Documentos redirecionados, outros usuários, varredura complementar (ignora Windows, Program Files, pastas de programas e pagefile), navegadores (favoritos HTML, LEIA-ME), datas preservadas, SHA-256, Relatório.html/.csv e Relatório Geral. |
| `QuickMode_CopiesOnlyMainFolders_AndAnalyzeThenStartReusesScan` | Modo Rápido não copia o restante do perfil nem faz a varredura complementar. Analisar e depois iniciar reaproveita a lista. |
| `InterruptedTransfer_ResumesFromPartialFile` | O cliente é encerrado no meio de um arquivo grande, reconecta e **continua do byte em que parou**, com hash correto. |
| `PauseAndResume_ThenCancelKeepsReceivedFiles` | Pausar interrompe a transferência, retomar continua e cancelar mantém o que já foi recebido. |
| `Incremental_CopiesOnlyNewOrModifiedFiles` | O incremental copia só arquivos novos ou alterados, na mesma pasta. |
| `Queue_RespectsConcurrencyLimitAndPriority` | Limite de simultâneos e prioridade na fila. |
| `Restore_MapsUsersAndAppliesConflictPolicies` | Restauração com mapeamento de usuário, "Manter ambos", "Ignorar", Outros Arquivos e favoritos do Chrome. |
| `ServerRestart_ResumesIncompleteBackup` | O servidor reinicia no meio e o backup é retomado a partir do banco SQLite. |
| `FolderBrowsingAndCustomSelection_FromServer` | Navegação remota nas pastas e configuração individual (pasta extra, exclusões, usuário não selecionado). |
| `TreeSelection_UncheckedKnownFolderAndPublicAreSkipped` | Pasta conhecida desmarcada na árvore e pasta Pública desmarcada não são copiadas. |
| `LockedOrMissingFiles_AreReportedWithoutStoppingBackup` | Arquivo que some entre a análise e a cópia: o backup continua, o erro aparece e "Repetir com erro" resolve. |
| `TwentyFiveLaptops_AllCompleteWithQueueAndManySmallFiles` | **25 notebooks simultâneos**, limite de 8 transferindo e 150 arquivos pequenos + 1 arquivo grande cada. Todos concluem com hash conferido. |
| Unitários | Caminhos seguros (sem `..`), nomes de pasta, curingas, padrão de nome, limitador de velocidade, favoritos HTML, deduplicação e links simbólicos, mapeamento da restauração, regra de seleção da restauração. |

## 2. Roteiro de validação em notebooks reais

Antes de usar nos 20+ notebooks, faça este roteiro em **um ou dois** notebooks de teste.

### Preparação
- [ ] Servidor aberto no computador central, destino em HD externo NTFS.
- [ ] Firewall configurado (Configurações → Rede).
- [ ] No notebook de teste, crie arquivos conhecidos: um na Área de Trabalho, um em Documentos, uma foto em Imagens, uma pasta `C:\Teste Escola\aula.docx`, um vídeo de mais de 1 GB e um arquivo aberto no Word.
- [ ] Crie um segundo usuário local com um arquivo em Documentos.
- [ ] No Chrome/Edge, crie alguns favoritos.

### Backup
- [ ] Cliente aberto pelo pendrive: pede administrador e encontra o servidor sozinho.
- [ ] O notebook aparece com fabricante, modelo, série, usuários e discos corretos.
- [ ] Editar identificação: o nome da pasta segue o padrão.
- [ ] Analisar: a quantidade e o tamanho fazem sentido.
- [ ] Backup Completo: conclui. Confira no Explorer a estrutura `Responsável - PC\data\Usuário\Documentos...`.
- [ ] `C:\Teste Escola\aula.docx` está em `Outros Arquivos\Disco C\Teste Escola`.
- [ ] O arquivo aberto no Word foi copiado (VSS) ou aparece em "Arquivos com erro".
- [ ] Desconecte o cabo de rede durante o vídeo grande, reconecte: o backup continua do ponto em que parou.
- [ ] Feche o servidor no meio de um backup e abra de novo: o backup continua.
- [ ] Relatório.html abre e mostra os dados corretos.
- [ ] Datas de modificação preservadas (compare em Propriedades).

### Restauração
- [ ] No notebook novo (ou no mesmo, com outro usuário), entre com o usuário de destino uma vez.
- [ ] Iniciar restauração: escolha o backup e mapeie os usuários.
- [ ] Os arquivos voltam para Área de Trabalho, Documentos, Imagens etc. do usuário certo.
- [ ] Restaure de novo com "Manter ambos": aparecem cópias "(2)" só para arquivos diferentes. Os idênticos são pulados.
- [ ] Os favoritos aparecem no Chrome/Edge novo, ou são importados pelo `Favoritos para importar.html`.
- [ ] O relatório de restauração é gerado na pasta do backup.

### Carga
- [ ] 5 notebooks ao mesmo tempo, com limite de 3 simultâneos: a fila funciona e todos concluem.
- [ ] A velocidade total e o espaço livre aparecem nos indicadores.
