# Decisões

## 2026-11-18 — Pasta padrão de instalação no Linux

- **Pergunta:** a pasta padrão de instalação no Linux deve mudar de `~/.local/share/pitstop` (minúsculo) para `Pitstop`, como no Windows?
- **Decisão:** o padrão continua `~/.local/share/pitstop` (minúsculo). Reinstalar na pasta de uma instalação existente atualiza no lugar, nunca cria uma pasta aninhada dentro dela.
- **Motivo:** o sistema de arquivos do Linux diferencia maiúsculas de minúsculas e já existem instalações com o nome minúsculo; mudar o padrão duplicaria instalações.

## 2026-11-18 — RAM exibida apenas para perfis em execução

- **Pergunta:** quando e como mostrar o uso de RAM de um perfil?
- **Decisão:** a RAM só é mostrada para perfis em execução. Perfil em execução cuja memória não pôde ser medida mostra "RAM: indisponível".
- **Motivo:** perfil parado não tem consumo a mostrar, e "indisponível" evita exibir 0 ou valor enganoso quando a medição falha.

## 2026-11-18 — Rotas GET com caminhos locais exigem X-PIT: 1

- **Pergunta:** como tratar os alertas 4 e 5 de path do CodeQL e proteger as rotas GET que recebem caminhos locais?
- **Decisão:** `/api/pastas`, `/api/inspecionar`, `/api/projetos`, `/api/mains` e `/api/scripts` exigem o cabeçalho `X-PIT: 1`. Os alertas 4 e 5 do CodeQL são falsos positivos: o servidor escuta só em loopback, valida o Host e não habilita CORS.
- **Motivo:** o cabeçalho customizado impede que uma página externa dispare essas leituras de caminhos pelo navegador, e as demais proteções já tornam o fluxo de dados alcançável apenas localmente.

## 2026-12-03 — #85 catálogo único de ações e estados (PR #98)

- **Pergunta**: a bandeja deve seguir a mesma regra de estado da janela e da web, mesmo mudando dois casos visíveis (perfil que caiu; porta em uso por fora com última execução com falha)?
  **Decisão**: sim, alinhada com a janela/web.
  **Motivo**: uma regra só em `Estados.EstadoDe`; a divergência anterior era inconsistência, não comportamento desejado.
- **Pergunta**: Preparar e Limpar ganham botão no cabeçalho dos tipos que os aceitam?
  **Decisão**: não neste PR (`Botao = false` no catálogo).
  **Motivo**: o pedido era nenhuma mudança visual além das descritas; continuam na API e no MCP.

## 2026-12-03 — Separador único de argumentos (#88)

- **Pergunta:** `JavaApp.DividirArgs` (aceita aspa simples no início do argumento) e `So.DividirArgumentos` (só aspas duplas) devem virar uma função só?
- **Decisão:** uma função só, `JavaApp.DividirArgs`. `So.DividirArgumentos` foi removida e a leitura da linha de comando das JVMs usa a unificada.
- **Motivo:** uma regra de aspas só; a aspa simples é inofensiva na linha de comando de JVMs lida do sistema.

## 2026-12-03 — Timeout de parada do Comando usa STOP_TIMEOUT_SEG (#88)

- **Pergunta:** o stop do perfil Comando (fixo em 5 s) deve seguir `STOP_TIMEOUT_SEG` do `.env` como os outros tipos?
- **Decisão:** sim. O prazo de parada (e o do kill forçado) do Comando é `Config.StopTimeout` (padrão 20 s). `ProntoTimeoutSeg` (60 s) continua fixo.
- **Motivo:** uma política de timeout só; quem configurou o `.env` espera que valha para todos os tipos.

## 2026-12-03 — Booleanos do JSON: unificar só depois do #85 (#88)

- **Pergunta:** unificar `GetValue<bool>()`, `Sim` e `JsonAux.NaoFalso` já no #88?
- **Decisão:** não. Fica como está; a unificação é um acompanhamento a fazer depois que o #85 for mesclado.
- **Motivo:** `GetValue<bool>()` lança com valor não booleano e `Sim` não; unificar muda comportamento e `Servidor.cs` (#85) tem uma cópia.

## 2026-12-03 — Operações de perfil no Core: regra única de porta e textos de validação (#86)

- **Pergunta:** qual regra de porta livre vale para perfil novo, duplicado e detectado (a janela subia 1 e varria de 10 em 10; a tela web subia 1 sem conferir)?
- **Decisão:** `OperacoesPerfil.PortaLivre`: de 10 em 10 a partir do início, pulando as portas (HTTP, debug, shutdown, JMX, AJP) dos perfis existentes e o shutdown do Tomcat (HTTP − 75). Duplicar começa em porta + 1. O Core não tinha regra própria; foi adotada a da janela, que já era a mais completa.
- **Motivo:** uma regra só nas três superfícies. Na tela web, duplicar passa a pular porta já usada (antes colidia).
- **Pergunta:** que texto de validação vale quando janela e tela diferiam?
- **Decisão:** o da janela (`OperacoesPerfil.Validar`). A URL do Comando não tem texto próprio: sai a mensagem do Core ("perfil X: URL precisa ser http:// ou https://"), a mesma que a janela já mostrava ao gravar.
- **Motivo:** é o texto que o usuário da janela já vê; a tela web deixa de ter uma cópia das regras.

## 2026-12-03 — #87 opção desconhecida recusada em todo comando da CLI (PR #99)

- **Pergunta**: a tabela única de comandos deve recusar opção desconhecida em todos os comandos (antes só `build` e `remover` recusavam; `up x --foo` ignorava)?
  **Decisão**: sim, todos recusam (exceto `mcp`, `capabilities`, `version` e `--help`, que ignoram extras), com a mesma mensagem de `build`/`remover`.
  **Motivo**: uma regra só, gerada da tabela; ignorar a opção em silêncio escondia erro de digitação.

## 2026-12-03 — Leitura única de booleanos do JSON (segue #88)

- **Pergunta:** agora que o #85 foi mesclado, unificar `GetValue<bool>()`, `Sim` (Config.cs), `BoolJson` (Servidor.cs) e `JsonAux.NaoFalso`?
- **Decisão:** sim. Uma função só, `JsonAux.Bool(nó, chave, padrão = false)`: só o literal `true`/`false` conta, nunca lança; valor ausente ou estranho (texto, número, null) vira o padrão do campo. `ativo` e `compilarAntes` têm padrão `true` (como o antigo `NaoFalso`); os demais, `false`. `Env.Sim` (texto do `.env`: 1/true/sim/s) continua à parte, é outro contrato.
- **Motivo:** uma regra de leitura só; `GetValue<bool>()` lançava com valor não booleano e derrubava a leitura do perfil sem mensagem de validação.
