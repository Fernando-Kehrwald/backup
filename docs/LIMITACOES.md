# Limitações conhecidas

Este documento lista o que o sistema **não faz** ou faz com restrições, para que não haja surpresas na migração.

## Arquivos

* **Arquivos somente na nuvem (OneDrive "Arquivos sob Demanda")** não são baixados, para não lotar o disco nem a rede. Eles são listados no relatório. Esses arquivos já estão na conta Microsoft do usuário e voltam quando ele entrar no OneDrive do notebook novo.
* **Arquivos em uso**: o cliente tenta a Cópia de Sombra do Windows (VSS). O VSS só funciona em discos NTFS, com o cliente como administrador e com o serviço "Cópia de Sombra de Volume" disponível. Se falhar, o arquivo fica com erro e pode ser repetido depois de fechado o programa.
* **Arquivos protegidos por criptografia (EFS) ou com permissões especiais** podem não ser lidos. Eles aparecem com erro de acesso no relatório.
* **Caminhos muito longos** (> 260 caracteres) são suportados no Windows 10 1607 ou mais recente. Mesmo assim, alguns programas antigos podem não abrir esses arquivos no destino.
* **Discos FAT32 no destino** não aceitam arquivos de 4 GB ou mais. O servidor avisa e marca esses arquivos com erro.
* A **varredura complementar** procura por extensão, que é configurável. Um arquivo pessoal com extensão incomum, fora dos perfis, só é copiado se a extensão for adicionada ou se a pasta for marcada em "Selecionar pastas".
* Pastas que parecem de programas (muitos `.exe`/`.dll`) são ignoradas na varredura complementar. Se uma pasta pessoal for ignorada por engano, marque-a em "Selecionar pastas".
* **AppData** não é copiado, exceto os dados dos navegadores. Configurações de outros programas (ex.: assinaturas do Outlook, perfis de jogos) precisam ser migradas manualmente.
* **Arquivos .pst/.ost do Outlook** dentro de Documentos são copiados. Arquivos dentro de AppData não são.
* O modo **Incremental** grava na pasta do último backup e **substitui** a versão antiga de arquivos alterados. Ele não guarda versões anteriores. Arquivos apagados no notebook **não** são apagados do backup.

## Navegadores

* **Senhas salvas não podem ser copiadas**: o Windows as protege com a chave do usuário daquele computador (DPAPI). Use a sincronização da conta ou a exportação oficial do navegador (instruções no arquivo `LEIA-ME - Senhas e migração.txt`).
* **Extensões** não são reinstaladas automaticamente. O backup inclui a lista `Extensões instaladas.txt` com os nomes e os links da loja.
* O **histórico** é copiado como arquivo (opcional), mas não é mesclado automaticamente no navegador novo.
* Na restauração, os favoritos do Chrome/Edge só são aplicados automaticamente se o navegador novo ainda não tiver favoritos, para não sobrescrever. Os favoritos do Firefox são restaurados como arquivo, e a importação se faz pelo `Favoritos para importar.html`.
* Com o navegador **aberto**, os arquivos podem estar travados ou inconsistentes. O servidor avisa e o cliente tenta o VSS, mas o ideal é fechar o navegador.

## Usuários e perfis

* Para restaurar para um usuário, **o perfil precisa existir** no notebook novo. Entre no Windows com esse usuário uma vez antes.
* Contas do domínio, contas Microsoft e contas locais são tratadas pelo nome da pasta do perfil. O mapeamento na restauração é feito pelo técnico.
* Para ler as pastas redirecionadas de usuários que **não** estão conectados, o cliente carrega temporariamente o registro do usuário (`NTUSER.DAT`). Se ele estiver em uso por outra sessão, valem os caminhos padrão.
* Permissões NTFS (ACLs) dos arquivos não são copiadas. Os arquivos restaurados recebem as permissões padrão da pasta de destino.

## Operação

* O cliente precisa rodar **como administrador** para ler os perfis de todos os usuários. Sem isso, ele lê apenas o que o usuário atual consegue ler, e o painel mostra "sem administrador!".
* O cliente evita a suspensão do Windows durante a operação, mas **fechar a tampa** do notebook pode suspendê-lo, dependendo das configurações de energia. Nesse caso o backup fica "Interrompido" e continua quando o notebook voltar.
* A descoberta automática depende de broadcast UDP. Veja [REDE_FIREWALL.md](REDE_FIREWALL.md).
* O tráfego não é criptografado e não há autenticação entre cliente e servidor. O uso previsto é em rede interna controlada, durante a migração.
* O banco de dados do servidor (`%LOCALAPPDATA%\BackupEscola\servidor.db`) guarda o progresso e o histórico. Se ele for apagado, os backups em disco continuam válidos e podem ser restaurados com "Procurar outra pasta de backup", mas o histórico se perde.
* Requisitos: Windows 10 versão 1607 ou mais recente, ou Windows 11, em 64 bits (x64). Os executáveis são autocontidos e não precisam do .NET instalado.

## Sobre esta entrega

* Os executáveis foram **compilados de forma cruzada** (a partir de Linux, para Windows x64) e a lógica central foi testada automaticamente com um simulador de ambiente Windows (32 testes ponta a ponta e unitários, incluindo 25 notebooks simultâneos). As partes que dependem do Windows real (WMI, registro, VSS, pastas conhecidas, interface WPF/WinForms) **devem ser validadas em um notebook real antes do uso em larga escala**. Veja o roteiro em [TESTES.md](TESTES.md).
