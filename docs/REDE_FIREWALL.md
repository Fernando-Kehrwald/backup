# Rede e Firewall

## Portas usadas

| Porta | Protocolo | Direção (no servidor) | Uso |
|---|---|---|---|
| **45800** | TCP | Entrada | Comandos e transferência de arquivos (uma conexão por notebook). |
| **45801** | UDP | Entrada | Descoberta automática. O cliente envia um broadcast e o servidor responde. |

As portas podem ser alteradas em **Configurações → Rede**. A mudança vale depois de reabrir o servidor. Se a porta TCP mudar, informe no cliente `IP:porta`, por exemplo `192.168.0.10:46000`. O cliente procura o servidor pela porta UDP padrão (45801).

Os notebooks **não precisam** de nenhuma porta de entrada liberada. Só o computador central precisa.

## Configuração automática do firewall

No servidor, abra **⚙ Configurações → Rede → 🛡 Configurar firewall automaticamente** e confirme o pedido de administrador. São criadas três regras de entrada, válidas para todos os perfis de rede:

* `Backup Escola - Servidor TCP` (TCP 45800)
* `Backup Escola - Descoberta UDP` (UDP 45801)
* `Backup Escola - Servidor.exe` (o programa)

## Configuração manual

Abra o **Prompt de Comando como administrador** no computador central e execute:

```bat
netsh advfirewall firewall add rule name="Backup Escola - Servidor TCP" dir=in action=allow protocol=TCP localport=45800 profile=any
netsh advfirewall firewall add rule name="Backup Escola - Descoberta UDP" dir=in action=allow protocol=UDP localport=45801 profile=any
```

Para remover depois:

```bat
netsh advfirewall firewall delete rule name="Backup Escola - Servidor TCP"
netsh advfirewall firewall delete rule name="Backup Escola - Descoberta UDP"
netsh advfirewall firewall delete rule name="Backup Escola - Servidor.exe"
```

Se houver um antivírus com firewall próprio (Kaspersky, ESET, Avast etc.), libere o `Servidor.exe` também nele.

## Quando a descoberta automática não funciona

A descoberta usa broadcast UDP, que só funciona **dentro da mesma sub-rede**. Ela falha quando:

* o Wi-Fi tem **isolamento de clientes** (comum em redes de visitantes ou de alunos);
* os notebooks e o servidor estão em **VLANs ou sub-redes diferentes**;
* o roteador bloqueia broadcast.

Soluções, da mais simples para a mais trabalhosa:

1. Digite o IP do servidor no Cliente (campo **IP do servidor**) e clique em **Conectar**.
2. Crie um arquivo `servidor.txt` com o IP do servidor ao lado do `Cliente.exe` no pendrive. Todos os notebooks vão usar esse IP sem digitar nada.
3. Execute `Cliente.exe 192.168.0.10` por um atalho.

A conexão TCP funciona entre sub-redes, desde que haja rota entre elas e o firewall permita.

## Testando a conexão

No notebook, abra o PowerShell e execute (troque pelo IP do servidor):

```powershell
Test-NetConnection 192.168.0.10 -Port 45800
```

`TcpTestSucceeded : True` indica que a rede e o firewall estão corretos.

No servidor, para ver o IP:

```bat
ipconfig
```

Procure o "Endereço IPv4" do adaptador conectado à rede dos notebooks. O IP também aparece no topo do `Servidor.exe`.

## Desempenho

| Rede | Velocidade típica total | Simultâneos sugeridos |
|---|---|---|
| Cabo gigabit | 60–110 MB/s | 4 a 8 |
| Cabo 100 Mbit | 9–11 MB/s | 2 a 4 |
| Wi-Fi 5/6 | 10–40 MB/s | 2 a 4 |

* A velocidade total é dividida entre os notebooks transferindo.
* O limite global e o limite por notebook (Configurações → Rede, ou Editar identificação) evitam que o backup derrube a rede da escola durante as aulas.
* O disco de destino também limita. Um HD externo USB 2.0 grava cerca de 30 MB/s.
* Muitos arquivos pequenos são mais lentos que poucos arquivos grandes. O sistema agrupa os pedidos em lotes para reduzir esse efeito.

## Segurança

* O sistema foi feito para uso em **rede interna** durante a migração. Não exponha as portas para a internet.
* O tráfego não é criptografado. Em redes compartilhadas com alunos, prefira fazer os backups em uma rede ou VLAN separada, ou fora do horário de aula.
* Feche o Servidor e o Cliente quando terminar a migração.
