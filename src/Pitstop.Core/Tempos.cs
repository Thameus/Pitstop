namespace Pitstop;

/// <summary>
/// Intervalos de sondagem e prazos do runner, com nome. Antes eram números soltos nas esperas; os valores não mudaram.
/// Os prazos de parada que o usuário configura (<c>STOP_TIMEOUT_SEG</c>) continuam em <see cref="Config.StopTimeout"/>.
/// </summary>
internal static class Tempos
{
    // ---- espera de saída do processo (parada)
    /// <summary>Tomcat e app Java: de quanto em quanto tempo olha se o processo saiu depois do sinal gracioso.</summary>
    public static readonly TimeSpan SondaParadaTomcat = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan SondaParadaJava = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan SondaParadaNpm = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan SondaParadaComando = TimeSpan.FromMilliseconds(200);
    /// <summary>Depois do kill forçado (Tomcat e app Java).</summary>
    public static readonly TimeSpan PrazoAposForcado = TimeSpan.FromMilliseconds(5000);
    public static readonly TimeSpan SondaAposForcado = TimeSpan.FromMilliseconds(150);
    /// <summary>Comando: depois do kill forçado o prazo é o mesmo da parada (<see cref="Config.StopTimeout"/>).</summary>
    public static readonly TimeSpan SondaAposForcadoComando = TimeSpan.FromMilliseconds(50);
    /// <summary>Comando: sobras do pit.pid depois do encerramento (processo que escapou da árvore).</summary>
    public static readonly TimeSpan PrazoSobrasComando = TimeSpan.FromMilliseconds(3000);
    public static readonly TimeSpan SondaSobrasComando = TimeSpan.FromMilliseconds(100);

    // ---- prontidão
    /// <summary>Prazo de cada tentativa HTTP da prontidão do Tomcat.</summary>
    public static readonly TimeSpan TimeoutSondaHttp = TimeSpan.FromSeconds(2);
    /// <summary>App sem prontoLog/porta: fica pronto depois deste tempo de vida (sem falhaLog casada).</summary>
    public static readonly TimeSpan ProntoPorTempo = TimeSpan.FromMilliseconds(3000);
    /// <summary>Tomcat com prontoUrl: intervalo entre as tentativas HTTP e prazo do aviso "aguardando aplicação".</summary>
    public static readonly TimeSpan SondaProntidaoHttp = TimeSpan.FromMilliseconds(1000);
    public static readonly long AvisoProntidaoHttpMs = 30000;
    /// <summary>Comando com porta: intervalo da sonda que espera a porta abrir.</summary>
    public static readonly TimeSpan SondaPortaComando = TimeSpan.FromMilliseconds(300);
    /// <summary>Prazo máximo do comando opcional aposPronto antes de encerrar a árvore.</summary>
    public static readonly TimeSpan TimeoutAposPronto = TimeSpan.FromSeconds(60);

    // ---- auto-parada
    public const long AutoParadaCicloMaxMs = 500;
    public const long AutoParadaCicloMinMs = 50;
    public const long AutoParadaRecuoMaxMs = 30000;
    /// <summary>Recuo depois de uma falha: 1 s dobrando a cada falha seguida (até 2^5), limitado a <see cref="AutoParadaRecuoMaxMs"/>.</summary>
    public const long AutoParadaRecuoBaseMs = 1000;

    // ---- build e reinício
    /// <summary>Aviso periódico "build X rodando..." (e prazo do primeiro aviso).</summary>
    public const int AvisoBuildMs = 30000;
    /// <summary>Reinício: depois de parar, espera o acoplamento terminar (estado do perfil limpo) por até isto.</summary>
    public static readonly TimeSpan PrazoFimAcoplamento = TimeSpan.FromMilliseconds(5000);
    public static readonly TimeSpan SondaFimAcoplamento = TimeSpan.FromMilliseconds(200);

    // ---- condição pré-subida
    /// <summary>Prazo máximo do comando opcional <c>antesDeSubir</c> antes de encerrar a árvore e bloquear a subida.</summary>
    public static readonly TimeSpan TimeoutAntesDeSubir = TimeSpan.FromSeconds(30);

    // ---- modo desacoplado (--detach)
    /// <summary>Intervalo entre sondagens de saída, prontidão e descendentes em <c>pit up --detach</c>.</summary>
    public static readonly TimeSpan SondaConcluirDesacoplado = TimeSpan.FromMilliseconds(200);
    /// <summary>Prazo máximo esperando critério de prontidão (porta ou prontoLog) no modo <c>--detach</c> antes de liberar o terminal.</summary>
    public static readonly TimeSpan TimeoutConcluirDesacoplado = TimeSpan.FromSeconds(10);
    /// <summary>Janela de estabilização no modo <c>--detach</c> quando o perfil não tem porta nem critério de log.</summary>
    public static readonly TimeSpan EstabilizacaoDesacoplado = TimeSpan.FromMilliseconds(2500);
}
