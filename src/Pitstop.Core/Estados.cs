namespace Pitstop;

/// <summary>
/// Estado do perfil como as telas mostram: tipo (cor), rótulo curto da lateral, texto do cabeçalho e texto da bandeja.
/// Uma regra só (<see cref="Estados.EstadoDe"/>); a tela web recebe pronto em <c>estado</c> de cada item de <c>/api/status</c>.
/// </summary>
/// <param name="K">parado, erro, ocupado, externo, noar, debug ou portaocupada (a tela web usa como classe CSS k-&lt;K&gt;).</param>
/// <param name="Rotulo">Curto: "no ar", "subindo", "porta ocupada".</param>
/// <param name="Texto">Cabeçalho do perfil: "No ar · subiu em 3s".</param>
/// <param name="Bandeja">Linha do menu e dica da bandeja: "debug :5005".</param>
public sealed record EstadoVisual(string K, string Rotulo, string Texto, string Bandeja,
    bool Rodando = false, bool Build = false, bool Reinicio = false, bool Fora = false)
{
    /// <summary>Token de cor do estado (os recursos do tema: ok, dbg, warn, err, off).</summary>
    public string Cor => CorDe(K);

    /// <summary>Nada rodando nem em build: pode iniciar, depurar, fazer build e renomear.</summary>
    public bool Livre => !Rodando && !Build;

    public bool Atende(Quando quando) => quando switch
    {
        Quando.Livre => Livre,
        Quando.Ocupado => !Livre,
        Quando.Reiniciavel => Rodando && !Reinicio,
        Quando.Rodando => Rodando,
        Quando.SemBuild => !Build,
        _ => true,
    };

    public static string CorDe(string k) => k switch
    {
        "noar" => "ok", "debug" or "externo" => "dbg", "ocupado" or "portaocupada" => "warn", "erro" => "err", _ => "off",
    };
}

public static class Estados
{
    /// <summary>
    /// Estado de um perfil a partir do status (falha, externo, reinício, build, subindo, debug, no ar, porta ocupada, caiu, parado).
    /// <paramref name="agora"/> (epoch ms) só existe para os testes; o padrão é o relógio.
    /// </summary>
    public static EstadoVisual EstadoDe(StatusPerfil? st, long? agora = null)
    {
        if (st == null) return new("parado", "parado", "Parado", "parado");
        if (st.Erro != null) return new("erro", "inválido", "Perfil inválido · " + st.Erro, "inválido: " + st.Erro);
        var ms = agora ?? Agora.Ms;
        if (st.Execucao is { } e)
        {
            if (e.Falha) return new("erro", "falha", "Falha · " + e.LinhaFalha, "falha: " + e.LinhaFalha, Rodando: true);
            if (e.Tipo == TipoExecucao.Externo) return e.Pronto == null
                ? new("ocupado", "subindo", "Iniciando externamente…", "iniciando externamente", Rodando: true, Fora: true)
                : new("externo", "no ar", "No ar · iniciado pelo terminal ou outra instância", "no ar (iniciado externamente)", Rodando: true, Fora: true);
            if (e.Tipo == TipoExecucao.Reinicio) return new("ocupado", "reiniciando", "Reiniciando…", "reiniciando", Rodando: true, Reinicio: true);
            if (e.Tipo == TipoExecucao.Build)
                return new("ocupado", "build", "Build em andamento · " + Agora.Duracao(ms - e.Desde), "build " + Agora.Duracao(ms - e.Desde), Build: true);
            var debug = e.Tipo == TipoExecucao.Debug;
            if (e.Pronto == null)
                return new("ocupado", "subindo", debug ? "Subindo em debug…" : "Subindo…", debug ? "subindo (debug)" : "subindo", Rodando: true);
            return debug
                ? new("debug", "debug", "Debug · porta " + st.PortaDebug, "debug :" + st.PortaDebug, Rodando: true)
                : new("noar", "no ar", "No ar · subiu em " + Agora.Duracao(e.Pronto.Value - e.Desde), "no ar", Rodando: true);
        }
        if (st.EmUso)
        {
            if (st.EhJava || st.EhComando)
                return new("externo", "externo", "Executando externamente", "executando externamente", Rodando: true, Fora: true);
            return new("portaocupada", "porta ocupada", "Porta " + st.Porta + " ocupada por outro processo", "porta " + st.Porta + " ocupada", Rodando: true, Fora: true);
        }
        var u = st.Ultimo;
        if (u?.Falha == true) return new("erro", "falha", "Falha · " + u.LinhaFalha, "falha: " + u.LinhaFalha);
        if (u != null && u.Tipo != TipoExecucao.Build && u.Parado == false)
            return new("erro", "caiu", "Caiu · código " + u.Codigo, "caiu (código " + u.Codigo + ")");
        var motivo = u?.Motivo == "auto-duracao" ? " · auto-parado após duração" : "";
        return new("parado", "parado", u is { Tipo: TipoExecucao.Build, Ok: false } && u.Cancelado != true ? "Parado · último build falhou" : "Parado" + motivo, "parado");
    }
}
