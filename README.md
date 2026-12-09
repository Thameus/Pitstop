# Pitstop

Pitstop é um **runner local de ambientes de desenvolvimento** para Windows e Linux x64. Ele centraliza o que normalmente ficaria espalhado em Run Configurations da IDE, scripts e terminais, com uma interface única para iniciar, parar, reiniciar, acompanhar logs e abrir os serviços.

O mesmo núcleo pode ser usado de três formas: **aplicativo desktop + bandeja**, **interface web local** (`pit ui`) e **CLI** (`pit`).

Na janela desktop e na interface web local, os campos de diretório oferecem um botão para **navegar por pastas** em vez de colar caminhos. A web usa uma API local que lista apenas diretórios, exige o cabeçalho `X-PIT: 1` e não abre o conteúdo dos arquivos. Para perfis Tomcat, a descoberta Maven aceita tanto a pasta que contém vários projetos como a pasta do próprio projeto com `pom.xml`.

## Desenvolvimento Tomcat acelerado

Ao criar um **novo perfil Tomcat**, o Pitstop marca **Preparar ao iniciar** e **Sync automático**. O botão **Iniciar** verifica se o último build Maven continua válido; se arquivos ou saídas mudaram, executa o comando de build configurado (inclusive goals especiais de `package`). Se nada mudou, pula o Maven. Erros de build impedem a subida; **Parar** cancela a preparação.

Com o Tomcat no ar, o Pitstop observa os diretórios definidos nas regras de Sync, agrupa alterações próximas, atualiza arquivos e remove apenas arquivos anteriormente gerenciados e que não foram editados externamente. O Sync **não compila arquivos Java por conta própria**: classes compiladas externamente são sincronizadas, mas fontes Java ainda requerem preparação/build. **Build completo** e **Sincronizar agora** continuam no menu `…` e pela CLI.

Na aba **Artefatos**, o usuário controla essas duas automações. **Perfis antigos não ativam a automação automaticamente**: mantêm o fluxo manual até que o usuário habilite os recursos e salve, preservando a compatibilidade com scripts legados.

A seção avançada também oferece **Publicação direta**: em Tomcat 8+, o Pitstop pode montar recursos web e `target/classes` diretamente usando ResourceSets, reaproveitando JARs da montagem WAR explodida. Se os pré-requisitos falharem, usa o modo convencional; **não elimina a necessidade do build inicial** nem garante compatibilidade para todos os frameworks. `reloadable` é opcional e inicialmente desligado, devido ao custo de CPU/recarga; não é um HotSwap completo de classes estruturais via JDWP.

Pode-se definir uma **URL de prontidão HTTP** em `localhost` e na própria porta do perfil; nesse caso, o estado **Pronto** aguarda a aplicação responder com HTTP 2xx/3xx. Sem URL configurada, mantém a detecção por log do Tomcat. O novo menu **+ → Detectar projeto pela pasta** identifica projetos Maven (incluindo módulos aninhados) e npm e sugere perfis.

### Testes de desenvolvimento

```powershell
dotnet run --project .\tests\Pitstop.Integration\Pitstop.Integration.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\smoke.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\runner-web-smoke.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\ui-smoke.ps1
```

O último teste executa um **Maven/Tomcat simulado**, não um servidor Java real. Para validar SGF (Jasper, replicador, JARs e ciclos completos) é necessário testar seu repositório e ferramentas locais antes de liberar um release.

## O que o Pitstop executa

O Pitstop trabalha com seis tipos de perfil:

- **Tomcat + projetos Maven**: wars exploded, build, debug e sync de arquivos/classes;
- **WAR pronto**: executa um release já gerado, sem recompilar;
- **Aplicação Java**: classe `main` de um módulo Maven, com classpath calculado automaticamente;
- **Pacote Java**: `.zip` ou `.jar` pronto;
- **npm**: `npm run <script>`, com Node opcional por perfil;
- **Comando**: comandos genéricos e multilinha, executados em sequência no mesmo shell.

### Perfil Comando

O perfil **Comando** serve para qualquer processo que não precise de um executor especializado. Ele suporta:

- vários comandos, uma linha por etapa;
- execução sequencial na mesma sessão de shell;
- interrupção no primeiro erro (*fail-fast*);
- shell `auto`, `cmd`, PowerShell/`pwsh`, `sh`, `bash` ou interpretador personalizado;
- `.env` opcional e variáveis adicionais do perfil;
- diretório de trabalho opcional;
- porta, URL, mensagem de prontidão e timeout opcionais;
- início automático;
- abrir terminal na pasta do perfil;
- logs persistentes rotativos: até 10 arquivos de 5 MB por perfil;
- parada graciosa por `STOP_TIMEOUT_SEG` (20 s por padrão) e, se necessário, encerramento forçado da árvore de processos.

A API HTTP nunca recebe um comando arbitrário para executar: ela só aciona **perfis persistidos** na configuração.

## Instalação

Arquivos recomendados em cada GitHub Release:

| Sistema | Instalador recomendado | Portátil |
|---|---|---|
| Windows 10/11 x64 | `pitstop-<versão>-setup-win-x64.exe` | `pitstop-<versão>-win-x64.zip` |
| Linux x64 | `pitstop-<versão>-linux-x64.run` | `pitstop-<versão>-linux-x64.tar.xz` |

O runtime .NET necessário ao Pitstop já vai embutido nos pacotes de distribuição.

Nos pacotes Windows self-contained, a distribuição do .NET usa licenciamento misto: arquivos normalmente cobertos por MIT convivem com binários específicos cobertos pela Microsoft .NET Library License. O pacote inclui o mapeamento oficial e os termos aplicáveis em `third-party/dotnet/`; detalhes em [LICENCAS.md](LICENCAS.md).

JDK, Maven, Tomcat e Node.js são opcionais e só são necessários quando o tipo de perfil usa essas ferramentas. O instalador pode preparar cópias portáteis ou você pode apontar instalações já existentes.

Reinstalar por cima mantém os dados do usuário: `.env`, `config/`, `cache/`, `logs/` e `bases/`.

## Atualizações pelo aplicativo

Em **Ajustes → Atualizações**, o Pitstop pode consultar manualmente a última versão estável publicada no GitHub Releases. Não existe verificação periódica nem serviço de atualização em segundo plano.

Quando existe uma versão nova, o fluxo é:

1. baixar o pacote oficial adequado ao sistema;
2. validar o SHA-256 publicado pelo GitHub;
3. criar um backup pequeno de `.env` e dos arquivos de `config/`;
4. pedir confirmação se houver perfis em execução;
5. fechar o Pitstop de forma graciosa;
6. substituir somente os arquivos do programa;
7. reabrir a versão nova.

No Windows, o aplicativo baixa o ZIP portátil e copia o helper integrado `app/updater/Pitstop.Updater.exe` para `%TEMP%`. Esse helper roda fora da instalação, valida novamente o SHA-256, usa lock exclusivo por instalação, espera o processo antigo terminar, verifica outros `Pitstop.exe`/`pit.exe` ainda usando a mesma raiz e faz retry de locks transitórios antes de trocar `app/`, `web/` e `third-party/`. Cada troca usa diretórios temporários e restaura a versão anterior se a ativação falhar. O Setup continua sendo usado para instalação/reinstalação. No Linux, o pacote `.run` oficial é executado depois que o processo atual termina.

Os backups mínimos ficam em `cache/update-backups/`; somente os três mais recentes são mantidos.

Guia curto para usuário final: [LEIAME.md](LEIAME.md).

## Desenvolvimento local

Requisito: **.NET 10 SDK**, conforme `global.json`.

Windows:

```powershell
.\build.cmd
```

Linux:

```sh
sh ./build.sh
```

Os dois publicam o aplicativo e a CLI em `app/`.

Smoke principal:

```powershell
pwsh ./tests/smoke.ps1
```

No Windows PowerShell 5.1 também é possível usar:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\smoke.ps1
```

## Empacotamento e Release

O comando compatível da raiz continua sendo:

```powershell
powershell -ExecutionPolicy Bypass -File .\empacotar.ps1
```

Esse arquivo é apenas um wrapper. A implementação fica em:

`scripts/release/empacotar.ps1`

Ela gera em `dist/`:

- instalador Windows `.exe`;
- instalador Linux self-extracting `.run`;
- pacote portátil Windows `.zip` e pacote portátil Linux `.tar.xz`;
- `SHA256SUMS.txt`.

O GitHub Release é disparado por uma tag `v<versão>`. A tag precisa ser igual à versão de `src/Directory.Build.props`.

Fluxo recomendado:

1. alterar `<Version>`;
2. abrir PR e esperar CI/CodeQL;
3. mergear na `main`;
4. criar a tag no commit da `main`;
5. `git push origin v<versão>`;
6. o workflow de Release empacota, testa os arquivos finais e publica a Release.

Detalhes: [docs/BUILD-RELEASE.md](docs/BUILD-RELEASE.md).

## Estrutura do repositório

```text
Pitstop/
├─ src/
│  ├─ Pitstop.Core/           regras, perfis, processos e servidor local
│  ├─ Pitstop.App/            app Avalonia + bandeja
│  ├─ Pitstop.Cli/            CLI pit
│  └─ Pitstop.Setup.Windows/  instalador gráfico Windows
├─ web/                       interface web e recursos visuais
├─ scripts/
│  ├─ install/                implementação de instalar/desinstalar/ferramentas
│  └─ release/                empacotamento e stub do instalador Linux
├─ tests/                     smoke tests do código e dos pacotes
├─ docs/                      documentação de manutenção
├─ third-party/               licenças/notices das dependências redistribuídas
├─ .github/                   CI, CodeQL, Release e Dependabot
├─ build.cmd / build.sh       entrypoints de desenvolvimento
├─ empacotar.ps1              wrapper compatível para release
├─ instalar.cmd / instalar.sh wrappers para instalação a partir do repositório
├─ pit.cmd / pit              wrappers da CLI
├─ README.md                  documentação técnica e de desenvolvimento
└─ LEIAME.md                  guia curto do usuário final
```

Diretórios gerados ou locais, não versionados:

`app/`, `dist/`, `cache/`, `logs/`, `bases/`, `config/perfis.json`, `.env` e `Pitstop.lnk`.

Mais detalhes: [docs/ESTRUTURA.md](docs/ESTRUTURA.md).

## Configuração

### Global: `.env`

O arquivo global aceita, entre outras:

| Chave | Função |
|---|---|
| `RUNNER_PORTA` | porta da interface web/API, padrão 9999 |
| `PROJETOS_DIR` | pasta global de projetos |
| `TOMCAT_HOME` | Tomcat padrão |
| `JDK_HOME` | JDK padrão |
| `MAVEN_HOME` | Maven padrão |
| `NODE_HOME` | Node padrão |
| `BASES_DIR` | CATALINA_BASE dos perfis Tomcat |
| `PACOTES_DIR` | pasta padrão de releases |
| `STOP_TIMEOUT_SEG` | espera da parada graciosa de todos os tipos de perfil, inclusive comando, antes de forçar |
| `AVISO_PERFIS_NO_AR` | aviso opcional não bloqueante ao subir quando já houver N ou mais perfis no ar (vazio = desligado) |
| `RUNNER_ABRIR_NAVEGADOR` | abrir navegador ao executar `pit ui` |

O arquivo `.env` real é local e ignorado pelo Git. O repositório contém apenas `.env.exemplo`.

### Perfis: `config/perfis.json`

A janela e a interface web gravam os perfis nesse arquivo. Ele também é local e ignorado pelo Git.

Exemplo de perfil Comando:

```json
{
  "tipo": "comando",
  "comando": "echo preparando\necho pronto",
  "shell": "auto",
  "pasta": "",
  "envArquivo": "",
  "env": "MINHA_VARIAVEL=valor",
  "porta": 0,
  "url": "",
  "prontoLog": "",
  "autoIniciar": false
}
```

Quando `pasta` está vazia, o runner usa `PROJETOS_DIR` se ele estiver configurado **e existir**; caso contrário, usa a HOME do usuário.

Todo tipo de perfil também aceita o campo opcional `aposPronto` (comando de linha única, vazio por padrão). Quando o perfil atinge o estado pronto na UI/API (ou em `pit up` com `prontoUrl` no Tomcat), o Pitstop executa o comando uma única vez com contexto em variáveis de ambiente (`PIT_PERFIL`, `PIT_BASE`, `PIT_PORTA`, `PIT_URL`, `JAVA_HOME`), encaminha stdout/stderr para o log do perfil e encerra a árvore em caso de parada ou timeout (60 s), sem derrubar o serviço se o comando falhar. Em `pit up --detach` ou console direto sem observador de prontidão, a CLI exibe um aviso explícito.

### Condição antes de subir (`antesDeSubir`)

Todos os seis tipos de perfil aceitam o campo opcional de linha única **`antesDeSubir`** (editável na janela desktop, interface web, API HTTP e MCP `pitstop_save_profile`; vazio por padrão). Quando preenchido, o Pitstop executa o comando antes de iniciar o serviço (e antes de `--build` ou preparação em disco), tanto em `Runner.Iniciar` quanto na CLI (`pit up`/`start`/`restart`, em foreground e `--detach`):

- **Código de saída `0`**: registra a saída no log do perfil (`[pit] antesDeSubir | ...`) e prossegue com a subida.
- **Código `!= 0`, falha ao iniciar ou timeout (30 s)**: encerra a árvore do comando sem deixar órfãos e **bloqueia a subida** exibindo a mensagem retornada pelo comando (stderr + código `!= 0` na CLI; erro claro na UI, API e MCP), sem lançar o serviço.
- **Variáveis de contexto seguras**: `PIT_PERFIL`, `PIT_BASE`, `PIT_PORTA`, `PIT_URL` e `JAVA_HOME` (quando aplicáveis ao perfil; nunca inclui segredos). Para múltiplos passos, chame um script local.

Exemplo genérico em `config/perfis.json`:

```json
{
  "antesDeSubir": "grep -q \"ambiente=homologacao\" conf/aplicacao.properties || (echo \"Ajuste o ambiente antes de subir\" >&2; exit 1)"
}
```

### Precedência de `conf` por tipo de perfil

- **Tomcat (`tomcat`) e WAR pronto (`war`):** em execução vale sempre **`bases/<perfil>/conf`** (`CATALINA_BASE/conf`, ou `<BASES_DIR>/<perfil>/conf`), inclusive em perfis de worktree ou com `CATALINA_HOME` próprio. `<CATALINA_HOME>/conf` (ou `confOrigem`) atua apenas como origem de cópia inicial **sem sobrescrever** arquivos já presentes em `bases/<perfil>/conf` — com exceção de `server.xml` e `Catalina/localhost/*.xml`, que são regenerados a cada subida. Se o perfil já subiu antes, edite arquivos como `aplicacao.properties` diretamente em `bases/<perfil>/conf` (ou apague o arquivo ali para recopiá-lo da origem na próxima subida).
- **Pacote Java (`.zip`/`.jar`, tipo `zip`):** `conf` opcional é copiada **sem sobrescrever** para `confDestino` (padrão `.`, relativo à pasta de trabalho do pacote extraído em `cache/<perfil>/pacote/` ou do `.jar`). Um `pit build <perfil>` reextrai o `.zip` e recopia `conf`.
- **Aplicação Java (`java`), npm (`npm`) e Comando (`comando`):** não possuem pasta `conf` gerenciada pelo Pitstop; executam no diretório configurado do perfil (`envArquivo` + `env` no Comando, com precedência para `env`).

Veja a tabela completa e orientações práticas em [LEIAME.md](LEIAME.md#qual-pasta-conf-vale-em-cada-perfil).

## Versão 3.0.7

Esta versão reúne as melhorias de preparação/sincronização inteligente do Tomcat,
a integração MCP e o reconhecimento de perfis iniciados em outra instância do Pitstop.
A integração não precisa de um serviço MCP separado, mas cada cliente de IA precisa
registrar a CLI como servidor MCP stdio uma vez. Veja [docs/IA-MCP.md](docs/IA-MCP.md).

## Reconhecimento de perfis iniciados fora da janela

Ao iniciar um perfil pelo terminal com `pit up <perfil>`, o Pitstop registra o processo
(PID e identidade de início) no arquivo local `pit.pid`. Outras instâncias do Pitstop,
incluindo a janela desktop, bandeja e interface web, reconhecem esse processo como
**iniciado externamente**, exibem seu estado e permitem parar/reiniciar pelo perfil.
Essa informação também aparece no status retornado ao MCP.

Durante o início, perfis que dependem de porta permanecem em **Iniciando externamente**
até a porta configurada abrir; após isso aparecem como **No ar**. Processos de terceiros
que apenas ocupam a mesma porta **não são assumidos como pertencentes ao perfil** sem
a identidade validada: isso evita parar acidentalmente o serviço errado.

Teste de regressão: `powershell -File tests/external-status-smoke.ps1`.

## Integração com agentes de IA (MCP)

O Pitstop oferece um servidor **MCP stdio** integrado à CLI, sem dependências ou serviço de rede adicional. Após iniciar o Pitstop pelo aplicativo desktop ou por `pit ui`, configure `pit mcp` no cliente de IA compatível com MCP. O agente passa a descobrir as ferramentas automaticamente, incluindo status, logs, gerenciamento de perfis, ações de execução/build/sync e descoberta de projetos.

O comando `pit capabilities` produz o catálogo JSON das ferramentas; `AGENTS.md` e `CLAUDE.md` ajudam agentes trabalhando neste repositório. A configuração de cada computador/cliente continua necessária e a API permanece restrita a `127.0.0.1`.

**Guia completo:** [docs/IA-MCP.md](docs/IA-MCP.md). **Teste isolado:** `powershell -File tests/mcp-smoke.ps1`.

## CLI

Comandos disponíveis (`pit --help` lista a ajuda completa):

```text
pit ui [porta]                                 interface web local (padrão 9999 / RUNNER_PORTA)
pit up|start <perfil> [--debug] [--build] [--sem-compilar] [--detach|-d]
                                               sobe no terminal atual (Ctrl+C para parar)
pit down|stop <perfil>                         para o perfil
pit down|stop --todos                          para todos os perfis com ownership confirmado
pit restart <perfil> [--debug] [--build] [--sem-compilar] [--detach|-d]
                                               para e inicia novamente no terminal
pit logs <perfil>                              último log persistido de Comando ou Tomcat
pit build <perfil> [--forcar|-f] [--reiniciar|-r]
                                               build dos artefatos ativos (recusa se no ar)
pit sync <perfil>                              copia estáticos/classes alterados para a pasta explodida
pit remover|remove <perfil> [--apagar-base|-b]
                                               remove o perfil (recusa se no ar; opção de apagar bases/<perfil>)
pit perfil copiar <origem> <novo> [--repo <pasta>] [--porta <n>]
                                               copia um perfil (opções de repo e porta)
pit perfil vmarg <perfil> <-Dx=y> [--remover|-r]
                                               adiciona, atualiza ou remove um vmArg do perfil
pit status [--json]                            perfis, NO AR/parado, PID, RAM, último build/sync e docBase (--json em JSON)
pit projetos                                   repositórios Maven e módulos WAR encontrados
pit ajustes                                    caminhos e ajustes globais (.env)
pit capabilities                               catálogo JSON de ferramentas para agentes de IA
pit mcp                                        servidor MCP stdio (requer UI rodando)
pit version|-v|--version                       versão instalada do Pitstop
pit -h|--help                                  ajuda completa
```

As ações disponíveis dependem do tipo de perfil. Um perfil Comando não expõe Build, Debug ou Sync; `--sem-compilar` aplica-se a perfis de aplicação Java; `pit remover` remove por padrão apenas a entrada em `config/perfis.json` mantendo `bases/<perfil>`, e com `--apagar-base` (`--com-base` ou `-b`) apaga também a pasta `bases/<perfil>`. `pit perfil copiar` e `pit perfil vmarg` permitem clonar perfis (trocando `--repo` e `--porta`, útil para worktrees/automação) e gerenciar `vmArgs` pelo terminal com gravação atômica em `config/perfis.json`. Com `--detach` (`-d`), `pit up`/`start`/`restart` inicia o perfil em segundo plano e devolve o terminal sem exigir o app aberto, mantendo `pit.pid`, `pit status`, `pit logs` e `pit down` ativos.

## Segurança

- servidor HTTP somente em `127.0.0.1`;
- validação de `Host` contra DNS rebinding;
- operações mutáveis exigem `X-PIT: 1`;
- limite de corpo nas requisições;
- nomes de perfil são validados antes de persistir;
- a API não possui endpoint de execução arbitrária de comandos;
- arquivos privados/locais são excluídos dos pacotes;
- smoke de release verifica hashes, privacidade, notices, dependências e executáveis empacotados;
- CodeQL roda nos PRs.

## Documentação

- [LEIAME.md](LEIAME.md) — instalação e uso rápido;
- [DESIGN.md](DESIGN.md) — sistema visual e baseline de UI desktop/web;
- [docs/ESTRUTURA.md](docs/ESTRUTURA.md) — organização do repositório;
- [docs/BUILD-RELEASE.md](docs/BUILD-RELEASE.md) — build, CI, empacotamento, tags e release;
- [docs/IA-MCP.md](docs/IA-MCP.md) — integração MCP/CLI para agentes de IA;
- [LICENCAS.md](LICENCAS.md) — resumo das licenças redistribuídas;
- [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) — notices de terceiros.

## Licença

Apache 2.0. Consulte `LICENSE` e `NOTICE`.

Código-fonte e releases: https://github.com/Thameus/Pitstop

## Issues #22 e #23 — múltiplos projetos e argumentos JVM

Na aba **Artefatos** de um perfil Tomcat, o botão **Adicionar projeto** permite selecionar repositórios Maven em pastas independentes. Eles compartilham o mesmo Tomcat e a mesma porta HTTP, mas cada aplicação deve usar um contexto exclusivo. A lista sobrevive à reinicialização e mantém referências a projetos temporariamente indisponíveis. Na aba **Servidor**, **Argumentos da JVM** salva opções como `-Dvalidar-xxxxx=true` em `vmArgs` por perfil, aplicadas nos modos Iniciar, Reiniciar e Debug.

Para testar em um ambiente fictício e isolado, execute `powershell -File tests/abrir-cenario-22-23.ps1`. Detalhes e roteiro de testes: [docs/ISSUES-22-23-TESTES.md](docs/ISSUES-22-23-TESTES.md).

## Versão 3.0.8

- **Issue #22:** artefatos WAR de repositórios Maven independentes podem coexistir no mesmo perfil Tomcat, com contextos HTTP distintos. Projetos externos temporariamente indisponíveis não apagam sua configuração.
- **Issue #23:** argumentos JVM do Tomcat, como `-Dvalidar-xxxxx=true`, são salvos individualmente em cada perfil e aplicados também ao modo Debug.
- **Atualização Windows:** helper externo com preparação prévia, rollback conjunto das pastas, diagnóstico de caminhos/processos em uso e log persistente, sem alterar a instalação atual durante os testes.
- Testes: integração multi-repositório, smoke de API/UI e testes do pacote com falha de atualização deliberadamente injetada.

Para detalhes da atualização e limitações de arquivos bloqueados, consulte `docs/ATUALIZADOR-V3.0.8.md`.

## Versão 3.0.9

- **Issues #35, #36, #39-#42:** `pit up` avisa quando o perfil fica pronto; `falhaLog` marca a falha pelo log; memória (RAM) por perfil em execução; auto-parada por duração; remoção segura de perfil; `pit down --todos`.
- **MCP:** a primeira mensagem recebida por pipe (o `initialize` dos clientes) não é mais descartada.
- **API local:** `/api/projetos` e `/api/mains` exigem o cabeçalho `X-PIT`, como as demais rotas que recebem caminho.
- **Instalação:** Linux mantém `~/.local/share/pitstop`; reinstalar sobre uma instalação existente atualiza no lugar, sem criar subpasta.
- Testes: seis tipos de perfil, auto-parada com falha, medição de memória com processos que somem e UI com perfil cadastrado.
