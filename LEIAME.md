# Pitstop

O Pitstop centraliza processos de desenvolvimento que normalmente ficam espalhados entre IDE, terminais e scripts. Ele roda localmente em Windows e Linux x64 e pode ser usado pela **janela + bandeja**, pela **interface web** ou pelo comando **`pit`**.

## Perfis disponíveis

Você pode criar perfis para:

- Tomcat com projetos Maven;
- WAR pronto;
- aplicação Java com `main`;
- pacote Java `.zip`/`.jar`;
- script npm;
- **Comando** personalizado.

O perfil **Comando** aceita várias linhas, executa tudo em sequência na mesma sessão de shell e para no primeiro erro. Também pode usar `.env`, variáveis extras, pasta de trabalho, URL, porta, mensagem de prontidão, timeout e início automático.

## Instalar

### Windows 10/11 x64

Baixe:

`pitstop-<versão>-setup-win-x64.exe`

Abra o instalador e escolha a pasta. Ele pode configurar atalhos/PATH e preparar JDK, Maven, Tomcat e Node.js de forma opcional.

Se o Windows mostrar SmartScreen, isso ocorre porque o executável ainda pode estar sem assinatura Authenticode.

### Linux x64

Baixe:

`pitstop-<versão>-linux-x64.run`

Execute:

```sh
chmod +x pitstop-*-linux-x64.run
./pitstop-*-linux-x64.run
```

Ou:

```sh
sh pitstop-*-linux-x64.run
```

O destino padrão é `~/.local/share/pitstop` (minúsculo). Se a pasta escolhida não terminar em `pitstop`/`Pitstop` e não já contiver uma instalação (`app/Pitstop`), o instalador cria a subpasta `pitstop` dentro dela.

Os pacotes `.tar.xz` também ficam disponíveis para uso portátil.

## Atualizar

Abra **Ajustes → Atualizações** e clique em **Buscar atualização**. A consulta só acontece quando você pedir; o Pitstop não mantém verificação em segundo plano.

Se existir uma versão nova, use **Baixar e atualizar**. O Pitstop:

1. baixa o pacote oficial do GitHub Release;
2. confere o SHA-256 do arquivo;
3. salva um backup pequeno de `.env` e `config/`;
4. para os perfis em execução após sua confirmação;
5. fecha, atualiza os arquivos do programa e abre novamente.

Os dados locais são preservados:

- `.env`;
- `config/`;
- `cache/`;
- `logs/`;
- `bases/`.

Os backups mínimos ficam em `cache/update-backups/` e o Pitstop mantém apenas os três mais recentes.

Também continua sendo possível baixar uma versão nova e instalá-la manualmente por cima da existente.

## Dependências

O .NET necessário ao Pitstop já está incluído no instalador.

Ferramentas adicionais só são necessárias para os perfis que as usam:

| Perfil | Dependência |
|---|---|
| Tomcat / WAR | JDK + Tomcat |
| Build Maven / app Java | Maven |
| Java / pacote Java | JDK/JRE |
| npm | Node.js |
| Comando | apenas o shell/comando usado |

## Iniciar rápido e trabalhar sem Sync manual

Na janela ou interface web, clique **+ → Detectar projeto pela pasta** para escolher um projeto Maven ou npm. Na web, use os ícones de pasta para navegar pelos diretórios locais em vez de copiar caminhos.

Novos perfis **Tomcat de projeto** têm opções de **Preparar ao iniciar** e **Sync automático**. Na primeira vez, o Pitstop prepara o projeto com o comando Maven configurado. Nas próximas, pode reaproveitar a preparação se entradas e saídas continuarem iguais. Um erro de build impede a subida; durante o build, **Parar** cancela a operação.

Enquanto o Tomcat estiver no ar, o Sync observa as fontes configuradas e sincroniza recursos sem botão manual. Classes Java precisam ser compiladas por Maven/IDE para aparecerem em `target/classes`. **Build completo** e **Sincronizar agora** estão no menu `…`. Perfis Tomcat antigos continuam no modo manual até você habilitar as opções na aba Artefatos.

Em opções avançadas há o modo **Publicação direta**, que utiliza as classes e arquivos da pasta de origem quando o Tomcat suportar. É experimental em projetos complexos: usa uma montagem WAR anterior para as bibliotecas e volta ao modo convencional se os requisitos não forem encontrados. A recarga automática do contexto é opcional; pode aumentar o consumo de CPU e reiniciar a aplicação ao mudar classes. A URL opcional de prontidão espera uma resposta HTTP local para marcar a aplicação como pronta.

## Primeiros passos

1. Abra o Pitstop.
2. Na primeira execução, configure caminhos padrão se quiser.
3. Clique em **+**.
4. Escolha o tipo do perfil.
5. Configure e salve.
6. Use **Iniciar**, **Parar**, **Reiniciar** e **Log** conforme o perfil.

No perfil Comando você também pode abrir um terminal diretamente na pasta configurada.

### Condição antes de subir (`antesDeSubir`)

Qualquer perfil pode definir o campo opcional **`antesDeSubir`** (comando de linha única; vazio = desativado) pela janela, pela interface web ou diretamente no `config/perfis.json`:

- O comando roda antes de subir o serviço (e antes de `--build` / preparação de base), tanto pela tela/bandeja/API/MCP quanto pelo terminal (`pit up`/`start`/`restart`, em primeiro plano ou `--detach`).
- Se terminar com código **`0`**, a subida segue normalmente.
- Se retornar código diferente de `0`, falhar ao iniciar ou exceder o tempo limite de segurança (30 s), a subida é **bloqueada** sem iniciar o processo principal e a mensagem retornada pelo comando é exibida claramente ao usuário.
- Variáveis de contexto disponíveis para o comando: `PIT_PERFIL`, `PIT_BASE`, `PIT_PORTA`, `PIT_URL` e `JAVA_HOME` (quando preenchidas no perfil).

Exemplo genérico para conferir um arquivo de configuração local antes de iniciar:

```json
{
  "antesDeSubir": "grep -q \"ambiente=homologacao\" conf/aplicacao.properties || (echo \"Ajuste o arquivo para homologacao antes de subir\" >&2; exit 1)"
}
```

Fechar a janela não encerra os processos. Para encerrar o Pitstop de verdade, use **Parar e Sair**.

## Terminal

```text
pit ui [porta]                                 abre a interface web local (padrão 9999 / RUNNER_PORTA)
pit up|start <perfil> [--debug] [--build] [--sem-compilar] [--detach|-d]
                                               sobe o perfil no terminal atual (Ctrl+C para parar)
pit down|stop <perfil>                         para o perfil
pit down|stop --todos                          para todos os perfis com ownership confirmado
pit restart <perfil> [--debug] [--build] [--sem-compilar] [--detach|-d]
                                               para e inicia novamente no terminal
pit logs <perfil>                              exibe o último log persistido (Comando ou Tomcat)
pit build <perfil> [--forcar|-f] [--reiniciar|-r]
                                               executa o build dos artefatos ativos (recusa se no ar)
pit sync <perfil>                              copia estáticos/classes alterados para a pasta explodida (Tomcat)
pit remover|remove <perfil> [--apagar-base|-b]
                                               remove o perfil (recusa se no ar; opção de apagar bases/<perfil>)
pit perfil copiar <origem> <novo> [--repo <pasta>] [--porta <n>]
                                               copia um perfil (com opção de trocar repositório e porta)
pit perfil vmarg <perfil> <-Dx=y> [--remover|-r]
                                               adiciona, atualiza ou remove um argumento de JVM (vmArgs)
pit status [--json]                            lista perfis, NO AR/parado, PID, RAM, último build/sync e docBase (--json em JSON)
pit projetos                                   lista repositórios Maven e módulos WAR encontrados
pit ajustes                                    exibe caminhos e ajustes globais (.env)
pit capabilities                               catálogo JSON de ferramentas para agentes de IA
pit mcp                                        servidor MCP stdio (requer UI rodando)
pit version|-v|--version                       exibe a versão instalada
pit -h|--help                                  exibe a ajuda completa
```

Notas rápidas:

- `--detach` (`-d`) em `pit up`, `pit start` ou `pit restart` sobe em segundo plano sem prender o terminal (`pit status`, `pit logs` e `pit down` continuam funcionando normalmente).
- `--sem-compilar` vale para **aplicação Java** (sobe usando o `target/classes` atual).
- No `pit build`, `--forcar` (`-f`) ignora o bloqueio quando o perfil está no ar e `--reiniciar` (`-r`) para o perfil, faz o build e sobe novamente (as duas flags não podem ser combinadas).
- `pit remover <perfil>` remove por padrão apenas a entrada em `config/perfis.json`, mantendo `bases/<perfil>`, `cache/` e demais dados locais; com `--apagar-base` (`--com-base` ou `-b`) apaga também a pasta `bases/<perfil>`.
- O campo opcional `aposPronto` (de linha única, configurável por perfil na UI, `perfis.json` ou MCP) executa um comando uma única vez quando o perfil fica pronto (ex.: chamar um endpoint local ou script de ajuste pós-subida), registrando a saída e o resultado no log sem derrubar o serviço em caso de falha. No terminal, `pit up` executa `aposPronto` em perfis Tomcat com `prontoUrl` (e avisa quando `--detach` ou o modo console direto não observa prontidão).
- `pit perfil copiar` e `pit perfil vmarg` permitem criar cópias de perfis (por exemplo, para worktrees trocando `--repo` e `--porta`) e ajustar `vmArgs` pelo terminal com validação e gravação atômica em `config/perfis.json`.
- Em **Ajustes** (ou no `.env`), a opção `AVISO_PERFIS_NO_AR` permite receber um aviso não bloqueante ao subir um perfil quando já houver `N` ou mais perfis no ar (vazio = desligado).
- Ações como Build, Debug e Sync aparecem apenas em tipos de perfil que suportam essas operações.

## Qual pasta `conf` vale em cada perfil

| Tipo de perfil | Pasta `conf` que vale em execução | Como funciona |
|---|---|---|
| **Tomcat** (`tomcat`) e **WAR pronto** (`war`) | `bases/<perfil>/conf` (`CATALINA_BASE/conf`) | Cada perfil roda com `CATALINA_BASE` isolado em `bases/<perfil>` (ou `<BASES_DIR>/<perfil>`). A pasta `<CATALINA_HOME>/conf` (ou `confOrigem` configurada no perfil) serve como **origem da cópia inicial**, sem sobrescrever arquivos que já existem em `bases/<perfil>/conf`. |
| **Pacote Java** (`.zip`/`.jar`, tipo `zip`) | Pasta de trabalho / `confDestino` do pacote extraído | Se o perfil definir `conf`, os arquivos são copiados **sem sobrescrever** para `confDestino` (padrão `.`, relativo à pasta de trabalho do pacote extraído em `cache/<perfil>/pacote/` ou da pasta do `.jar`). Rodar `pit build <perfil>` (ou **Build completo**) reextrai o `.zip` do zero e volta a copiar `conf`. |
| **Aplicação Java** (`java`), **npm** (`npm`) e **Comando** (`comando`) | Não há pasta `conf` gerenciada pelo Pitstop | Cada perfil executa na sua pasta configurada (`trabalho` no app Java, pasta do `package.json` no npm e `pasta`/`PROJETOS_DIR`/`HOME` no Comando, onde variáveis vêm de `envArquivo` e `env`, com precedência para `env`). |

### Perfis Tomcat com `CATALINA_HOME` próprio (ex.: worktree)

Mesmo quando o perfil aponta para um `CATALINA_HOME` exclusivo (como um Tomcat dentro de uma worktree), o Pitstop sempre executa o servidor com **`CATALINA_BASE` em `bases/<perfil>`**:

- **O que o servidor e as aplicações leem em execução:** `bases/<perfil>/conf` (por exemplo, `aplicacao.properties`, `context.xml`, `logging.properties`).
- **O que o Pitstop copia da origem (`<CATALINA_HOME>/conf` ou `confOrigem`):** apenas arquivos que **ainda não existem** em `bases/<perfil>/conf`.
- **O que o Pitstop regenera a cada subida:** `bases/<perfil>/conf/server.xml` (a partir da origem, aplicando as portas do perfil) e `bases/<perfil>/conf/Catalina/localhost/*.xml` (contextos dos artefatos ativos).

Por isso, depois que o perfil já subiu pelo menos uma vez, alterar um `.properties` em `<CATALINA_HOME>/conf` **não substitui** a cópia em `bases/<perfil>/conf`. Para aplicar a alteração, edite diretamente o arquivo em `bases/<perfil>/conf` — ou remova esse arquivo específico de `bases/<perfil>/conf` para que o Pitstop volte a copiá-lo da origem na próxima subida.

## Uso com assistentes de IA

A CLI também fornece `pit capabilities` (catálogo JSON) e `pit mcp` (servidor MCP stdio). Para que uma IA compatível controle os perfis sem clicar na interface, mantenha a janela do Pitstop ou `pit ui` em execução e configure o cliente MCP para executar `pit mcp` na mesma instalação. Não é necessário abrir portas externas. Operações que modificam perfis ou iniciam/param serviços devem ser confirmadas pelo usuário.

Instruções e exemplos: [docs/IA-MCP.md](docs/IA-MCP.md).

## Arquivos do usuário

Na instalação ficam, entre outros:

- `.env` — ajustes globais;
- `config/perfis.json` — perfis;
- `cache/` — dados temporários e logs persistentes de perfis Comando;
- `logs/` — logs gerais;
- `bases/` — CATALINA_BASE de perfis Tomcat.

Esses dados não são publicados no repositório nem entram nos pacotes de Release.

Código e novas versões: https://github.com/Thameus/Pitstop

Licença: Apache 2.0. Consulte `LICENSE`, `NOTICE`, `LICENCAS.md` e `THIRD-PARTY-NOTICES.md`.
