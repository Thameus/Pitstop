# Issue #41 — medição de memória

O status agora informa `memoriaBytes` e `estadoMemoria` (`disponivel`, `indisponivel` ou
`semPid`) somente para uma execução cujo PID esteja validado. No Windows a soma usa o
working set da raiz e descendentes; no Linux usa RSS de `/proc`. Falha em validar a
raiz ou em ler a árvore inteira retorna nulo, nunca zero ou soma parcial.

Perfis identificados apenas por porta ocupada não recebem memória. A medição é feita
uma vez por perfil em cada consulta de status, sem WMI nem sondas adicionais; a
consulta já ocorre em paralelo e em baixa frequência nas interfaces.

CLI, UI web e UI desktop apresentam `RAM: <valor>` quando disponível e `RAM: indisponível`
nos demais estados, sem alterar o contrato nullable do JSON.

O aviso opcional de muitos perfis no ar é controlado pelo ajuste global `AVISO_PERFIS_NO_AR`
(vazio = desligado por padrão; número inteiro positivo quando definido). Ao iniciar ou
reiniciar um perfil quando já houver `N` ou mais outros perfis ativos (locais no `Runner` ou
externos via `pit.pid`/árvore, sem sondas TCP), o Pitstop emite um aviso não bloqueante na
CLI (`[pit] AVISO ...`), na API HTTP/MCP (`aviso` em `ResultadoAcao`), na tela web, na janela
desktop e na bandeja. Limites automáticos de memória (RAM) continuam fora deste escopo.
