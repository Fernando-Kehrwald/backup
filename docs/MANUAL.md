# Manual do Backup Escola

Sistema de backup e restauração centralizado para migrar os arquivos dos notebooks da escola para equipamentos novos.

* **Servidor.exe** fica no computador central. Ele comanda tudo e guarda os backups.
* **Cliente.exe** roda em cada notebook, direto do pendrive, sem instalar nada. Ele só obedece ao servidor.

> Nenhum arquivo dos notebooks é apagado ou alterado. O backup só **lê** os arquivos. A restauração só **cria** arquivos (e substitui um arquivo apenas se você escolher essa opção).

---

## 1. Preparação (uma vez)

### 1.1 Computador central (servidor)

1. Baixe o `Servidor.exe` em https://github.com/Fernando-Kehrwald/backup/releases/latest/download/Servidor.exe e coloque-o em uma pasta do computador central, por exemplo `C:\BackupEscola\`.
   * Ou instale com um comando: abra o PowerShell e execute `irm https://github.com/Fernando-Kehrwald/backup/releases/latest/download/instalar.ps1 | iex`, depois escolha **1**. O comando cria o atalho "Backup Escola - Servidor" na Área de Trabalho.
2. Ligue o HD externo ou escolha o disco que vai guardar os backups. Prefira um disco **NTFS** ou **exFAT**. Discos FAT32 não aceitam arquivos maiores que 4 GB.
3. Abra o `Servidor.exe`.
   * Enquanto não houver **pasta de destino**, aparece uma faixa amarela no topo com o botão **Escolher pasta**. Exemplo de destino: `E:\BACKUPS_ESCOLA`. Para trocar depois, clique no botão **Destino** no cabeçalho.
   * Se o Windows perguntar sobre o **Firewall**, marque **Redes privadas** e **Redes públicas** e clique em **Permitir**.
   * Se as regras do firewall não existirem, a faixa amarela oferece **Liberar firewall**. Também dá para fazer em **⚙ Configurações → Rede → Configurar firewall automaticamente**.
4. No topo da janela aparece o **IP deste computador**, por exemplo `192.168.0.10`. Anote esse número.

> Deixe o computador central ligado na tomada e com a suspensão desativada. Enquanto há backups em andamento, o servidor impede que o Windows entre em suspensão.

### 1.2 Pendrive

1. Baixe o `Cliente.exe` em https://github.com/Fernando-Kehrwald/backup/releases/latest/download/Cliente.exe e copie-o para o pendrive.
2. Opcional, mas recomendado em redes Wi-Fi: crie no pendrive um arquivo `servidor.txt` com o IP do servidor, por exemplo `192.168.0.10`. Há um modelo pronto em `servidor.txt.exemplo`.

---

## 2. Conectando os notebooks

1. Conecte o notebook à **mesma rede** do servidor. Use cabo se puder, porque é bem mais rápido.
2. Abra o `Cliente.exe` pelo pendrive e confirme a pergunta do Windows (**Sim**). O cliente precisa de permissão de administrador para ler os arquivos de todos os usuários.
3. O cliente procura o servidor sozinho. Quando conecta, a bolinha fica **verde** e aparece "Conectado ao servidor".
   * Se ele não encontrar o servidor, digite o IP no campo **IP do servidor** e clique em **Conectar**.
4. Em poucos segundos o notebook aparece na tabela do servidor, com o nome, o usuário, o IP, o fabricante, o modelo, o número de série, o sistema e os discos.

> Pode abrir o cliente em 20, 30 ou mais notebooks ao mesmo tempo. O servidor organiza a fila.
>
> Você pode tirar o pendrive depois que o cliente abrir? **Não.** O programa roda a partir do pendrive. Deixe o pendrive conectado até o backup terminar, ou copie o `Cliente.exe` para a Área de Trabalho do notebook e rode de lá (não é preciso instalar).

---

## 3. Identificando cada notebook

Clique no notebook na tabela e depois em **Identificação**, no painel da direita (ou dê dois cliques na linha). Preencha:

| Campo | Para que serve |
|---|---|
| Responsável | Nome do professor ou funcionário. Entra no nome da pasta. |
| Número de patrimônio | Aparece nos relatórios. |
| Setor / turma | Aparece nos relatórios e pode entrar no nome da pasta. |
| Observações | Anotações livres. |
| Nome da pasta | Opcional. Substitui o padrão para este notebook. |
| Limite de velocidade | Opcional. Limita a velocidade só deste notebook. |

A janela mostra como vai ficar o nome da pasta. Tudo é salvo no servidor, e na próxima vez que o notebook conectar os dados continuam lá.

O padrão do nome da pasta fica em **Configurações → Geral**. Exemplos:

* `{responsavel} - {computador}` → `Maria Silva - NOTEBOOK01` (padrão)
* `{setor} - {responsavel} - {patrimonio}` → `5º ano - Maria Silva - PAT-001`

---

## 4. Fazendo o backup

### 4.1 Modos

| Modo | O que copia |
|---|---|
| **Rápido** | Área de Trabalho, Documentos, Downloads, Imagens, Vídeos, Músicas, Favoritos, OneDrive e dados dos navegadores, de todos os usuários. |
| **Completo** (recomendado) | O perfil inteiro de cada usuário, menos AppData e arquivos de sistema. Também faz uma **varredura complementar** nos discos, que procura documentos, imagens, vídeos, planilhas etc. fora dos perfis (ex.: `C:\Material Escolar`, `D:\Fotos`). Pastas do Windows, Arquivos de Programas, temporários, caches, lixeira, `pagefile.sys` e `hiberfil.sys` são ignorados. |
| **Personalizado** | Você escolhe as pastas pessoais, se copia o restante do perfil, a varredura complementar e extensões adicionais. Também pode escolher pastas específicas de cada notebook (veja 4.4). |
| **Incremental** | Depois de um backup já feito, copia só arquivos **novos ou alterados**, na mesma pasta do último backup. Ideal para atualizar na véspera da troca dos notebooks. |

As pastas pessoais são encontradas mesmo quando foram **movidas** para outro disco ou **redirecionadas** para o OneDrive.

### 4.2 Iniciando

* **▶ Backup de todos**: inicia em todos os notebooks conectados, no modo padrão definido em Configurações.
* **▶ Backup do selecionado / dos selecionados**: clique em uma linha (ou marque as caixas de vários notebooks) e escolha o modo e as opções.
* **🔍 Analisar**: só conta os arquivos e o tamanho, sem copiar. Use para conferir se há espaço suficiente no destino. Depois da análise, o backup no **mesmo modo** aproveita a lista pronta. Se você clicar em backup enquanto a análise ainda roda, a cópia começa sozinha quando ela terminar.

Os botões ficam cinza quando não se aplicam (ex.: **Pausar** só acende com um backup em andamento).

No máximo **N** notebooks transferem ao mesmo tempo. O padrão é 5 e o número é ajustável em Configurações. Os outros aparecem como **Na fila** e começam sozinhos quando abre uma vaga.

### 4.3 Acompanhando

Os indicadores do topo mostram: computadores conectados, backups em andamento, na fila, concluídos, com erro, total de arquivos transferidos, volume transferido, velocidade total e **espaço livre no destino**.

Na tabela, cada notebook mostra o progresso, a velocidade, o tempo restante e a situação:

| Situação | Significado |
|---|---|
| Aguardando conexão | O notebook está desconectado. |
| Analisando | O cliente está listando os arquivos. |
| Na fila | Aguardando uma vaga para transferir. |
| Transferindo | Copiando. |
| Verificando | Conferindo quantidade, tamanho e SHA-256. |
| Concluído | Tudo copiado e conferido. |
| Concluído com pendências | Terminou, mas alguns arquivos não puderam ser copiados. Veja a aba "Erros". |
| Pausado / Interrompido | Parado. Continua do ponto em que parou. |
| Sem espaço | O destino ficou sem espaço. Libere espaço ou troque o destino e clique em Retomar. |
| Cancelado / Falhou | Encerrado. |

Clique em um notebook para ver os **detalhes** no painel à direita: arquivo atual, quantidade total e restante, tamanho, usuários, discos, pastas selecionadas e categorias de arquivos. As abas **Erros**, **Histórico** e **Registro** mostram os arquivos com erro, os backups anteriores e o registro geral do servidor. O painel também tem os botões **Identificação**, **Selecionar pastas**, **Restaurar aqui**, **Abrir pasta**, **Relatório** e **⋯** (mais opções). As mesmas opções aparecem ao clicar com o **botão direito** na linha.

### 4.4 Selecionando pastas de um notebook

Selecione um notebook conectado e clique em **Selecionar pastas**, no painel da direita. Aparece a árvore de pastas **do notebook**, lida pela rede:

* 👤 **Usuário marcado**: o perfil é copiado, de acordo com as opções da esquerda.
* 💽 **Disco marcado**: faz a varredura complementar nesse disco.
* 📁 **Pasta marcada dentro de algo desmarcado**: copia **todos** os arquivos dessa pasta.
* 📁 **Pasta desmarcada dentro de algo marcado**: essa pasta **não** é copiada.

Clique em **Salvar configuração** ou em **Salvar e iniciar backup**. A configuração fica gravada para esse notebook e é usada sempre que a opção "Usar a configuração individual" estiver marcada. Para voltar ao normal, clique em **Remover configuração individual**.

### 4.5 Controles

| Botão | Ação |
|---|---|
| ⏸ Pausar | Para a transferência. Nada se perde. |
| ⏵ Retomar | Continua de onde parou, inclusive no meio de um arquivo grande. |
| ✖ Cancelar | Encerra. O que já foi copiado continua no servidor. |
| ↻ Repetir erros | Tenta de novo apenas os arquivos que falharam (ex.: arquivo que estava aberto). |
| ⋯ → Prioridade | Alta, normal ou baixa. Os de prioridade alta saem da fila primeiro. |
| 📁 Abrir pasta | Abre a pasta do backup no Explorer. |
| 📄 Relatório | Abre o relatório individual. |
| 📊 Relatório geral | Gera e abre o relatório de todos os notebooks. |
| ⟳ Atualizar lista | Pede de novo os dados dos notebooks (usuários, discos, navegadores abertos). |
| ⋯ → Remover da lista | Tira da lista um notebook desconectado. Os backups não são apagados. |

### 4.6 Se algo der errado no meio

* **O notebook desligou, a rede caiu ou o cliente foi fechado**: a situação muda para "Interrompido". Abra o cliente de novo. O backup continua sozinho de onde parou, se a opção "Retomar automaticamente" estiver ligada (padrão).
* **O servidor foi fechado ou o computador central reiniciou**: abra o servidor de novo. Os trabalhos incompletos aparecem como interrompidos e continuam quando os notebooks reconectarem.
* **Arquivos em uso** (ex.: planilha aberta): o cliente tenta ler pela Cópia de Sombra do Windows (VSS). Se não der, o arquivo fica com erro. Feche o programa e use "Repetir erros".
* **Navegador aberto**: o servidor avisa. Peça para fechar o navegador antes do backup, para copiar favoritos e configurações com segurança.

---

## 5. Como os arquivos ficam organizados

```
E:\BACKUPS_ESCOLA\
├── Relatório Geral.html / .csv
└── Maria Silva - NOTEBOOK01\
    └── 15-03-2026_14-30\
        ├── Relatório.html / Relatório.csv
        ├── Maria\
        │   ├── Área de Trabalho\
        │   ├── Documentos\
        │   ├── Downloads\
        │   ├── Imagens\
        │   ├── Vídeos\
        │   ├── Músicas\
        │   ├── Favoritos\
        │   ├── OneDrive\
        │   ├── Navegadores\
        │   │   ├── Chrome\Default\  (favoritos, configurações, Favoritos para importar.html, Extensões instaladas.txt)
        │   │   ├── Edge\...
        │   │   ├── Firefox\...
        │   │   └── LEIA-ME - Senhas e migração.txt
        │   └── (outras pastas do perfil)
        ├── Professor\...
        └── Outros Arquivos\
            ├── Disco C\Material Escolar\...
            └── Disco D\Fotos\...
```

* Os arquivos ficam no **formato original**. Não existe formato proprietário: dá para abrir direto pelo Explorer.
* As datas de criação e de modificação são preservadas.
* Um arquivo encontrado duas vezes (ex.: por atalho ou junção) é copiado uma vez só.
* Arquivos do OneDrive que estão **só na nuvem** não são baixados. Eles aparecem no relatório como "somente na nuvem", porque já estão salvos na conta Microsoft do usuário.

---

## 6. Relatórios

O **Relatório.html** de cada backup tem a identificação do equipamento, os usuários, os discos, as quantidades, o tamanho, o tempo, as pastas incluídas, as categorias de arquivos, os arquivos com erro e os motivos, os arquivos ignorados, os arquivos somente na nuvem e o resultado da verificação (quantidade, tamanho e SHA-256). O **Relatório.csv** traz a lista de arquivos e abre no Excel.

O **Relatório Geral** lista todos os notebooks com o responsável, o patrimônio, a situação, a quantidade, o tamanho e a pasta.

---

## 7. Restauração no notebook novo

1. Ligue o notebook novo e **entre no Windows com cada usuário que vai receber arquivos** pelo menos uma vez. Isso cria a pasta do perfil.
2. Abra o `Cliente.exe` no notebook novo. Ele aparece na tabela do servidor.
3. Selecione o notebook novo e clique em **Restaurar aqui** (painel da direita).
4. Na janela:
   1. **Backup de origem**: escolha o backup na lista ou clique em "Procurar outra pasta de backup" (ex.: backup em outro HD).
   2. **Usuários**: diga para qual usuário do notebook novo vai cada usuário do backup. Escolha "(não restaurar)" para pular um usuário. O **usuário principal** recebe os "Outros Arquivos".
   3. **Se o arquivo já existir**:
      * *Manter ambos*: o restaurado recebe "(2)" no nome.
      * *Substituir*.
      * *Ignorar*.
      * *Substituir somente se o do backup for mais recente*.
   4. **Outros Arquivos**: no caminho original (ex.: `C:\Material Escolar`) ou dentro de `Documentos\Arquivos restaurados`.
   5. **O que restaurar**: desmarque pastas ou arquivos que não devem voltar.
5. Clique em **Iniciar restauração**.

Cada pasta volta para a pasta correspondente do Windows novo. A pasta "Documentos" do backup, por exemplo, vai para a pasta Documentos real do usuário, mesmo que ela esteja no OneDrive. Os favoritos do Chrome e do Edge são aplicados automaticamente quando o navegador do notebook novo ainda não tem favoritos. Caso contrário, use o arquivo `Favoritos para importar.html`. No fim, o servidor gera um **relatório de restauração** na pasta do backup.

Pode restaurar vários notebooks ao mesmo tempo, e as restaurações respeitam a mesma fila e os mesmos limites.

### Senhas dos navegadores

As senhas salvas nos navegadores são protegidas pelo Windows e **não podem** ser copiadas para outro computador. Antes do backup, use um destes caminhos:

* **Chrome/Edge**: entre com a conta Google ou Microsoft e ative a sincronização. Ou exporte as senhas em *Configurações → Senhas → Exportar* e, no notebook novo, *Importar*. Apague o arquivo exportado depois.
* **Firefox**: entre com a Conta Firefox e sincronize.

O arquivo `LEIA-ME - Senhas e migração.txt` dentro de `Navegadores` repete essas instruções.

---

## 8. Configurações

| Aba | Opções |
|---|---|
| Geral | Nome do servidor, modo padrão, padrão do nome da pasta, backups simultâneos, tentativas por arquivo, espaço mínimo livre, retomada automática, verificação extra (reler e conferir o SHA-256). |
| Arquivos | Pasta Pública, navegadores, histórico, Cópia de Sombra (VSS), extensões da varredura complementar, extensões adicionais, pastas e arquivos ignorados. |
| Rede | IPs do servidor, portas TCP/UDP, limite de velocidade global e por notebook, configuração do firewall. |

As configurações e o histórico ficam em `%LOCALAPPDATA%\BackupEscola\servidor.db`. Os erros inesperados ficam em `%LOCALAPPDATA%\BackupEscola\erros.log`. O cliente grava erros em `%TEMP%\BackupEscola\cliente-erros.log`.

---

## 9. Dicas para 20+ notebooks

* Use **rede cabeada** e um switch gigabit. Em Wi-Fi, use de 2 a 4 backups simultâneos.
* Grave em um disco rápido, como um SSD ou um HD externo USB 3.
* Faça um **Analisar** em todos antes e compare o total com o espaço livre do destino.
* Faça o backup **Completo** com antecedência e um **Incremental** no dia da troca.
* Confira os notebooks com "Concluído com pendências" e use **Repetir erros** depois de fechar os programas abertos.
* Guarde o HD com os backups até todos confirmarem que os arquivos estão no notebook novo.

Problemas de rede: veja [REDE_FIREWALL.md](REDE_FIREWALL.md). Limitações conhecidas: veja [LIMITACOES.md](LIMITACOES.md).
