# Decisões

## 2026-12-03 — #85 catálogo único de ações e estados (PR #98)

- **Pergunta**: a bandeja deve seguir a mesma regra de estado da janela e da web, mesmo mudando dois casos visíveis (perfil que caiu; porta em uso por fora com última execução com falha)?
  **Decisão**: sim, alinhada com a janela/web.
  **Motivo**: uma regra só em `Estados.EstadoDe`; a divergência anterior era inconsistência, não comportamento desejado.
- **Pergunta**: Preparar e Limpar ganham botão no cabeçalho dos tipos que os aceitam?
  **Decisão**: não neste PR (`Botao = false` no catálogo).
  **Motivo**: o pedido era nenhuma mudança visual além das descritas; continuam na API e no MCP.
