using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>Processo do runner em andamento para um perfil (Tomcat, app Java, npm, debug ou build).</summary>
public sealed class Execucao
{
    public required Process Child { get; init; }
    public required TipoExecucao Tipo { get; init; }
    public bool Debug { get; init; }
    public long Inicio { get; } = Agora.Ms;
    /// <summary>Hora em que ficou pronto ("Server startup in", prontoLog, ou 3 s de vida).</summary>
    public long? Pronto { get; set; }
    public Regex? ProntoRe { get; init; }
    public string FalhaLog { get; init; } = "";
    public string? LinhaFalha { get; set; }
    public bool Parando { get; set; }
    public bool Cancelado { get; set; }
    /// <summary>App Java e Comando com saída 0 encerram normalmente, sem estado de queda.</summary>
    public bool SaidaZeroNormal { get; init; }
    /// <summary>Sem prontoLog nem porta, fica pronto assim que sobe (em vez de esperar o timer de <see cref="Tempos.ProntoPorTempo"/>).</summary>
    public bool ProntoAoIniciar { get; init; }
    /// <summary>Ao sair volta sempre a Parado (o resultado fica em <see cref="Ultimo"/>), nunca "caiu".</summary>
    public bool VoltaAParado { get; init; }
    /// <summary>Tem arquivo de log próprio (<see cref="Runner.RegistrarArquivoLog"/>), fechado quando sai.</summary>
    public bool FechaArquivoLog { get; init; }
    public string? MarcadorComando { get; init; }
    public IReadOnlyDictionary<int, string>? LinhasComando { get; init; }
    public int? LinhaAtual { get; set; }
    public string? ScriptTemporario { get; init; }
    public string? MotivoParada { get; set; }
    public int? AutoPararAposSeg { get; init; }
    /// <summary>Prazo absoluto da auto-parada; começa quando Pronto é marcado.</summary>
    public long? AutoPararAte { get; set; }
    /// <summary>Falhas seguidas da auto-parada; o monitor espera o recuo antes de tentar de novo.</summary>
    public int FalhasAutoParada { get; set; }
    public long ProximaTentativaAutoParada { get; set; }
    public int? PortaPronto { get; init; }
    public bool PortaOcupadaAntes { get; init; }
    public string? AbrirUrlAoPronto { get; init; }
    public ObservadorSync? SyncWatcher { get; set; }
    public Uri? ProntidaoHttp { get; init; }
    public int SondaIniciada;
    public string AposPronto { get; init; } = "";
    public string AposProntoPasta { get; init; } = "";
    public IReadOnlyDictionary<string, string>? AposProntoEnv { get; init; }
    public Process? ProcessoAposPronto { get; set; }
    public CancellationTokenSource? CancelamentoAposPronto { get; set; }

    /// <summary>Execução com o que todo tipo copia do perfil (falhaLog, auto-parada, aposPronto); o resto são as particularidades do tipo.</summary>
    internal static Execucao Nova(Process child, TipoExecucao tipo, Perfil p, Regex? prontoRe, bool debug = false,
        bool saidaZeroNormal = false, Uri? prontidaoHttp = null, string? pastaAposPronto = null) => new()
    {
        Child = child, Tipo = tipo, Debug = debug, SaidaZeroNormal = saidaZeroNormal, ProntoRe = prontoRe,
        FalhaLog = p.FalhaLog, AutoPararAposSeg = p.AutoPararAposSeg, ProntidaoHttp = prontidaoHttp,
        AposPronto = p.AposPronto,
        AposProntoPasta = Pitstop.AposPronto.PastaDe(p, pastaAposPronto),
        AposProntoEnv = p.AposPronto != "" ? Pitstop.AposPronto.AmbienteDe(p) : null,
    };
}

/// <summary>Resultado da última execução encerrada (status/tray: balão de pronto, caiu, build ok/falhou).</summary>
public sealed class Ultimo
{
    public required TipoExecucao Tipo { get; init; }
    public bool Ok { get; init; }
    public int? Codigo { get; init; }
    public bool? Cancelado { get; init; }
    public string? Erro { get; init; }
    public bool Falha { get; init; }
    public string? LinhaFalha { get; init; }
    public string? Motivo { get; init; }
    /// <summary>false = saiu sem parar() pedido (caiu). Comando sempre volta a Parado e usa Motivo/Codigo no histórico.</summary>
    public bool? Parado { get; init; }
    public long Fim { get; init; }
    public long Duracao { get; init; }
}

public sealed class StatusExecucao
{
    public required TipoExecucao Tipo { get; init; }
    public int Pid { get; init; }
    public long Desde { get; init; }
    public long? Pronto { get; init; }
    public bool Falha { get; init; }
    public string? LinhaFalha { get; init; }
    public string? Motivo { get; init; }
    public long? MemoriaBytes { get; set; }
    public string EstadoMemoria { get; set; } = "semPid";
}

public sealed record StatusArtefato(string Repo, string Modulo, string Contexto, string? DocBase);

/// <summary>Commit (HEAD) de um repositório Git incluído no último build/sync (somente nome curto da pasta).</summary>
public sealed record ServidoRepo(string Nome, string? Commit, string? CommitCompleto = null);

/// <summary>Metadados persistidos do último build ou sync bem-sucedido de um perfil (cache/&lt;perfil&gt;/servido.json).</summary>
public sealed class UltimoServido
{
    public required string Operacao { get; init; }
    public required long Em { get; init; }
    public string? Commit { get; init; }
    public string? CommitCompleto { get; init; }
    public List<ServidoRepo>? Repos { get; init; }
}

public sealed class StatusPerfil
{
    public string Nome { get; init; } = "";
    /// <summary>Família do tipo (<see cref="InfoTipo.Familia"/>): tomcat, java, npm ou comando.</summary>
    public string Tipo { get; init; } = "tomcat";
    /// <summary>Registro do tipo do perfil (só em memória: a API HTTP continua com <see cref="Tipo"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public InfoTipo Info { get; init; } = TipoPerfil.Tomcat.Info();
    /// <summary>Perfil inválido (ex.: tipo desconhecido no perfis.json): a mensagem; nulo = perfil normal.</summary>
    public string? Erro { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EhJava => Info.EhJava;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EhNpm => Info.Tipo == TipoPerfil.Npm;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EhComando => Info.Tipo == TipoPerfil.Comando;
    public string Base { get; init; } = "";
    public int? Porta { get; init; }
    public int PortaDebug { get; init; }
    public string? Url { get; init; }
    public string? MainClass { get; init; }
    /// <summary>Perfil "zip": o .zip ou .jar; perfil "war": os wars (; entre eles). Nulo = roda do código.</summary>
    public string? Pacote { get; init; }
    public string? Script { get; init; }
    public string? Comando { get; init; }
    public string? Pasta { get; init; }
    public bool EmUso { get; init; }
    public StatusExecucao? Execucao { get; init; }
    public Ultimo? Ultimo { get; init; }
    /// <summary>Último build ou sync concluído com sucesso para o perfil (lido de cache/&lt;perfil&gt;/servido.json).</summary>
    public UltimoServido? Servido { get; init; }
    public List<StatusArtefato> Artefatos { get; init; } = [];
    /// <summary>Estado como as telas mostram (rótulo, texto, cor): a tela web lê daqui em vez de refazer a regra.</summary>
    public EstadoVisual Estado => Estados.EstadoDe(this);
}

public sealed class ResultadoAcao
{
    public bool Ok { get; init; } = true;
    public int? Copiados { get; init; }
    public List<Publicado>? Publicado { get; init; }
    public string? BaseApagada { get; init; }
    public string? Aviso { get; init; }
}

/// <summary>
/// Perfil ocupado por uma operação de vários passos (build de vários artefatos; classpath + compilação + subida do
/// app Java; checagem de portas + subida do Tomcat). Cobre o intervalo entre um processo e o próximo, quando estado[]
/// fica vazio: sem ela, Start/Build repetido passaria e o Stop não acharia o que cancelar.
/// </summary>
public sealed class Reserva
{
    public required TipoExecucao Tipo { get; init; }
    public long Inicio { get; } = Agora.Ms;
    /// <summary>Stop pedido: o próximo passo não começa.</summary>
    public bool Cancelado { get; set; }
    /// <summary>Cancelamento cooperativo de passos auxiliares durante a reserva (ex.: <c>antesDeSubir</c>).</summary>
    public CancellationTokenSource? Cancelamento { get; set; }
    /// <summary>Processo auxiliar ativo durante a reserva (ex.: <c>antesDeSubir</c>), encerrado em Stop/MatarTodos.</summary>
    public Process? ProcessoAuxiliar { get; set; }
}
