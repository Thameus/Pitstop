using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>
/// O que muda de um tipo de perfil para outro no runner, num lugar só por tipo: recusas, checagem de portas, subida,
/// como sinalizar a parada, build, sync e a parte do status que é do tipo. O <see cref="Runner"/> fica com o que é comum
/// (reserva e trava, <see cref="Execucao"/>, último resultado, a rotina única de parada, o status). Um tipo novo é um
/// <see cref="InfoTipo"/> em <see cref="Tipos"/> mais uma classe aqui; <c>Iniciar</c>, <c>Parar</c>, <c>Status</c> e
/// <c>ChecarLivre</c> não mudam. As estratégias não guardam estado: o runner e o perfil chegam por parâmetro.
/// </summary>
internal abstract class EstrategiaPerfil
{
    // ---------------------------------------------------------------- iniciar

    /// <summary>Texto do erro quando o tipo não aceita Depurar (nulo = aceita; a recusa vale quando o registro não tem a ação).</summary>
    protected virtual string? MensagemSemDebug => null;

    protected void RecusarDebug(Perfil p, bool debug)
    {
        if (debug && !p.Info.TemDebug && MensagemSemDebug is { } msg) throw new ErroRunner(msg);
    }

    /// <summary>Validação (se precisar), reserva do perfil e subida; é o que a tela, a tray e o pit up chamam.</summary>
    public abstract Task Iniciar(Runner r, string nome, Perfil p, bool debug, bool semCompilar);

    /// <summary>
    /// O mesmo início no terminal (<c>pit up</c>): as mesmas validações e checagens de <see cref="Iniciar"/>, mas o processo
    /// herda o console (sem <see cref="Execucao"/> acoplada, só o pit.pid) e a chamada bloqueia até ele sair. Devolve o
    /// código de saída. <paramref name="parar"/> é o Ctrl+C do terminal.
    /// </summary>
    public abstract Task<int> IniciarNoConsole(Runner r, string nome, Perfil p, OpcoesConsole o, CancellationToken parar);

    /// <summary>Avisa no console quando o perfil define <c>aposPronto</c> mas a modalidade CLI não observa prontidão.</summary>
    protected static void AvisarAposProntoNoConsole(Perfil p, bool desacoplar, bool suportaProntoUrl = false)
    {
        if (p.AposPronto == "") return;
        Console.WriteLine(desacoplar
            ? "[pit] AVISO aposPronto não é executado em --detach (o terminal encerra antes da prontidão)"
            : suportaProntoUrl
                ? "[pit] AVISO aposPronto em 'pit up' exige prontoUrl configurada ou execução pela UI/API ('pit ui')"
                : "[pit] AVISO aposPronto não é executado em 'pit up' direto no console para este tipo de perfil (use a UI ou 'pit ui')");
    }

    /// <summary>Espera o processo do console sair e devolve o código de saída.</summary>
    protected static async Task<int> AguardarSaida(System.Diagnostics.Process child)
    {
        await child.WaitForExitAsync().ConfigureAwait(false);
        return child.ExitCode;
    }

    /// <summary>
    /// Fecha o <c>pit up --detach</c>: sonda saída, descendentes e critério de prontidão (porta ou <paramref name="prontoRe"/>,
    /// até <see cref="Tempos.TimeoutConcluirDesacoplado"/>; sem critério, aguarda <see cref="Tempos.EstabilizacaoDesacoplado"/>)
    /// para detectar falhas além dos primeiros 500 ms sem bloquear indefinidamente, acumula descendentes em pit.arvore e
    /// imprime onde o perfil ficou. Um cancelamento em <paramref name="parar"/> (Ctrl+C) interrompe apenas a espera,
    /// sem encerrar o processo desacoplado nem apagar seus registros.
    /// <paramref name="script"/>: script temporário do Comando, apagado aqui se o processo não ficou rodando; senão o pit.script o guarda e o PidArquivo.Limpar apaga na parada.
    /// </summary>
    protected static async Task<int> ConcluirDesacopladoAsync(
        Perfil p,
        ProcessoDesacoplado proc,
        string? arquivoLog,
        int? portaPronto = null,
        Regex? prontoRe = null,
        string? script = null,
        CancellationToken parar = default)
    {
        const int fatiaCancelamentoMs = 50;
        var manterScript = false;
        var temCriterio = portaPronto is > 0 || prontoRe != null;
        var prazoMs = (long)(temCriterio ? Tempos.TimeoutConcluirDesacoplado : Tempos.EstabilizacaoDesacoplado).TotalMilliseconds;
        var sondaMs = (int)Tempos.SondaConcluirDesacoplado.TotalMilliseconds;
        var inicioMs = Agora.Ms;
        var proximaSondaMs = inicioMs + sondaMs;
        var inicioProc = proc.Inicio();
        var nomeProc = proc.NomeProcesso();
        var procSaiuZero = false;
        var ignorarPai = new HashSet<int> { proc.Pid };
        var leitorLog = prontoRe != null && !string.IsNullOrWhiteSpace(arquivoLog)
            ? new LeitorIncrementalLog(arquivoLog)
            : null;

        // Registra pit.script logo antes do laço de espera para que um Ctrl+C na CLI não deixe exec-* sem rastreamento.
        if (script != null) PidArquivo.GravarScript(p, script);

        int ConcluirPorCancelamento()
        {
            manterScript = true;
            var pidAtual = PidArquivo.Ler(p)?.Pid ?? proc.Pid;
            ImprimirInicioDesacoplado(p, pidAtual, arquivoLog, "espera interrompida; prontidão não confirmada", proc.FallbackSemBreakaway);
            return 0;
        }

        async Task<int> ConcluirSaidaZeroSemSobreviventesAsync()
        {
            if (temCriterio && !await ProntoConfirmadoAsync(portaPronto, prontoRe, leitorLog).ConfigureAwait(false))
            {
                PidArquivo.Limpar(p);
                throw new ErroRunner($"{p.Nome} falhou logo ao iniciar (encerrou antes de ficar pronto){ResumoLogFalha(arquivoLog)}");
            }
            PidArquivo.Limpar(p);
            Console.WriteLine($"[pit] {p.Nome} concluiu logo ao iniciar (código 0)");
            return 0;
        }

        try
        {
            while (true)
            {
                if (parar.IsCancellationRequested)
                    return ConcluirPorCancelamento();

                if (!procSaiuZero)
                {
                    var saiu = false;
                    var codigo = 0;
                    var alvoEsperaMs = Math.Min(inicioMs + prazoMs, proximaSondaMs);
                    while (true)
                    {
                        if (parar.IsCancellationRequested)
                            return ConcluirPorCancelamento();
                        var falta = (int)(alvoEsperaMs - Agora.Ms);
                        if (falta <= 0)
                        {
                            saiu = proc.AguardarSaida(0, out codigo);
                            break;
                        }
                        if (proc.AguardarSaida(Math.Min(fatiaCancelamentoMs, falta), out codigo))
                        {
                            saiu = true;
                            break;
                        }
                    }

                    if (saiu)
                    {
                        if (codigo != 0)
                        {
                            PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                            EncerrarDescendentesELimpar(p, proc.Pid, inicioProc);
                            throw new ErroRunner($"{p.Nome} falhou logo ao iniciar (código {codigo}){ResumoLogFalha(arquivoLog)}");
                        }

                        PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                        var sobreviventes = PidArquivo.ResolverAtivos(p, ignorar: ignorarPai);
                        if (sobreviventes.Count == 0)
                            return await ConcluirSaidaZeroSemSobreviventesAsync().ConfigureAwait(false);
                        PidArquivo.AtualizarPrincipal(p, sobreviventes);
                        procSaiuZero = true;
                    }
                    else
                    {
                        PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                    }
                    proximaSondaMs = Agora.Ms + sondaMs;
                }
                else
                {
                    var alvoEsperaMs = Math.Min(inicioMs + prazoMs, proximaSondaMs);
                    var esperar = (int)Math.Max(0, alvoEsperaMs - Agora.Ms);
                    if (esperar > 0)
                    {
                        try { await Task.Delay(esperar, parar).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (parar.IsCancellationRequested) { return ConcluirPorCancelamento(); }
                    }
                    if (parar.IsCancellationRequested)
                        return ConcluirPorCancelamento();
                    PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                    var sobreviventes = PidArquivo.ResolverAtivos(p, ignorar: ignorarPai);
                    if (sobreviventes.Count == 0)
                        return await ConcluirSaidaZeroSemSobreviventesAsync().ConfigureAwait(false);
                    PidArquivo.AtualizarPrincipal(p, sobreviventes);
                    proximaSondaMs = Agora.Ms + sondaMs;
                }

                if (parar.IsCancellationRequested)
                    return ConcluirPorCancelamento();

                if (temCriterio && await ProntoConfirmadoAsync(portaPronto, prontoRe, leitorLog).ConfigureAwait(false))
                {
                    PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                    var ativos = PidArquivo.ResolverAtivos(p, ignorar: procSaiuZero ? ignorarPai : null);
                    if (procSaiuZero && ativos.Count > 0) PidArquivo.AtualizarPrincipal(p, ativos);
                    manterScript = true;
                    var pidExibir = ativos.Count > 0
                        ? PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid
                        : (PidArquivo.ResolverPrincipal(p)?.Pid ?? proc.Pid);
                    ImprimirInicioDesacoplado(p, pidExibir, arquivoLog, fallbackSemBreakaway: proc.FallbackSemBreakaway);
                    return 0;
                }

                if (Agora.Ms - inicioMs >= prazoMs)
                {
                    PidArquivo.CapturarDescendentesAgora(p, proc.Pid, nomeProc, inicioProc);
                    if (!procSaiuZero && proc.AguardarSaida(0, out var codigoFinal))
                    {
                        if (codigoFinal != 0)
                        {
                            EncerrarDescendentesELimpar(p, proc.Pid, inicioProc);
                            throw new ErroRunner($"{p.Nome} falhou logo ao iniciar (código {codigoFinal}){ResumoLogFalha(arquivoLog)}");
                        }
                        var sobreviventesFinal = PidArquivo.ResolverAtivos(p, ignorar: ignorarPai);
                        if (sobreviventesFinal.Count == 0)
                            return await ConcluirSaidaZeroSemSobreviventesAsync().ConfigureAwait(false);
                        PidArquivo.AtualizarPrincipal(p, sobreviventesFinal);
                        procSaiuZero = true;
                    }
                    var ativosFinais = PidArquivo.ResolverAtivos(p, ignorar: procSaiuZero ? ignorarPai : null);
                    if (procSaiuZero && ativosFinais.Count == 0)
                        return await ConcluirSaidaZeroSemSobreviventesAsync().ConfigureAwait(false);
                    manterScript = true;
                    var pidFinal = ativosFinais.Count > 0
                        ? PidArquivo.EscolherPrincipal(ativosFinais, PidArquivo.Ler(p)?.Pid).Pid
                        : (PidArquivo.ResolverPrincipal(p)?.Pid ?? proc.Pid);
                    var avisoTimeout = temCriterio
                        ? $"prontidão ainda não confirmada em {(int)Tempos.TimeoutConcluirDesacoplado.TotalSeconds} s"
                        : null;
                    ImprimirInicioDesacoplado(p, pidFinal, arquivoLog, avisoTimeout, proc.FallbackSemBreakaway);
                    return 0;
                }
            }
        }
        finally
        {
            var processoAindaVivo = !manterScript && script != null &&
                (So.ProcessoVivo(proc.Pid) || PidArquivo.ResolverAtivos(p).Count > 0);
            proc.Dispose();
            if (script != null && !manterScript && !processoAindaVivo)
            {
                ComandoApp.ApagarScript(script);
                PidArquivo.LimparScript(p);
            }
        }
    }

    static async Task<bool> ProntoConfirmadoAsync(int? portaPronto, Regex? prontoRe, LeitorIncrementalLog? leitorLog)
    {
        if (portaPronto is int porta and > 0 && await Proc.PortaOcupada(porta, 200).ConfigureAwait(false))
            return true;
        if (prontoRe != null && leitorLog != null)
        {
            foreach (var linha in leitorLog.LerNovasLinhas())
            {
                try { if (prontoRe.IsMatch(linha)) return true; }
                catch (RegexMatchTimeoutException) { /* linha muito longa não interrompe a sondagem */ }
            }
        }
        return false;
    }

    static string ResumoLogFalha(string? arquivoLog)
    {
        if (string.IsNullOrWhiteSpace(arquivoLog) || !File.Exists(arquivoLog)) return "";
        var resumo = string.Join(Environment.NewLine,
            Diag.LerFim(arquivoLog, 10).Where(l => !string.IsNullOrWhiteSpace(l)));
        return resumo != "" ? Environment.NewLine + resumo : "";
    }

    static void EncerrarDescendentesELimpar(Perfil p, int pidPai, long? inicioPai)
    {
        try
        {
            var paiVivo = inicioPai is long ini ? So.TentarInicio(pidPai) == ini : So.ProcessoVivo(pidPai);
            var ativos = PidArquivo.ResolverAtivos(p, ignorar: new HashSet<int> { pidPai });
            foreach (var alvo in PidArquivo.SelecionarRaizesParaEncerrar(pidPai, inicioPai, paiVivo, ativos))
                So.Encerrar(alvo, forcar: true);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e) || e is AggregateException) { Diag.Aviso("encerrar " + p.Nome + " após falha ao iniciar", e); }
        finally
        {
            PidArquivo.Limpar(p);
        }
    }

    static void ImprimirInicioDesacoplado(Perfil p, int pid, string? arquivoLog, string? aviso = null, bool fallbackSemBreakaway = false)
    {
        var partes = new List<string> { $"[pit] {p.Nome} iniciado em segundo plano (pid {pid})" };
        if (!string.IsNullOrWhiteSpace(aviso)) partes.Add(aviso);
        if (!string.IsNullOrWhiteSpace(p.Url)) partes.Add(p.Url);
        if (!string.IsNullOrWhiteSpace(arquivoLog)) partes.Add("log: " + arquivoLog);
        Console.WriteLine(string.Join(" | ", partes));
        if (fallbackSemBreakaway)
            Console.WriteLine($"[pit] AVISO {p.Nome} permaneceu no Job do terminal (sem breakaway); pode encerrar se este terminal/Job fechar");
    }

    /// <summary>Início automático ao abrir o Pitstop (hoje só o Comando com autoIniciar).</summary>
    public virtual bool IniciaComORunner(Perfil p) => false;

    /// <summary>A sonda da porta HTTP vale para o tipo (o app Java não tem porta).</summary>
    protected virtual bool ChecaPortaHttp => true;

    /// <summary>
    /// Portas do perfil livres (connect em 127.0.0.1: pega IntelliJ ou outro perfil no ar) e nenhum processo do pit.pid
    /// vivo. A mesma checagem vale para a tela, a tray e o pit up.
    /// </summary>
    public virtual async Task ChecarLivre(Perfil p, bool debug)
    {
        if (ChecaPortaHttp && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false)) throw new ErroRunner("porta " + p.Porta + " em uso (IntelliJ ou outro perfil no ar?)");
        if (debug && await Proc.PortaOcupada(p.PortaDebug).ConfigureAwait(false)) throw new ErroRunner("porta de debug " + p.PortaDebug + " em uso");
        if (PidArquivo.ResolverPrincipal(p) is { } ativo)
            throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + ativo.Pid + ")");
        await ChecarPortasExtras(p).ConfigureAwait(false);
    }

    /// <summary>Portas que só o tipo tem (shutdown, JMX, AJP do Tomcat).</summary>
    protected virtual Task ChecarPortasExtras(Perfil p) => Task.CompletedTask;

    /// <summary>Processo gravado no pit.pid: o Tomcat e o npm sobem pelo shell (cmd/sh); o app Java é o próprio java.</summary>
    public virtual string ExePid(Perfil p) => So.Shell;

    /// <summary>Prontidão pelo prontoLog do perfil (regex com prazo); vazio = sem critério.</summary>
    protected static Regex? ProntoRegex(Perfil p) =>
        p.ProntoLog != "" ? new Regex(p.ProntoLog, RegexOptions.None, TimeSpan.FromMilliseconds(200)) : null;

    /// <summary>Regex inválida só estouraria depois da compilação, na hora de subir.</summary>
    protected static void ValidarProntoLog(Perfil p)
    {
        if (p.ProntoLog != "")
            try { _ = new Regex(p.ProntoLog); }
            catch (ArgumentException ex) { throw new ErroRunner("perfil " + p.Nome + ": prontoLog não é uma regex válida: " + ex.Message); }
    }

    // ---------------------------------------------------------------- parada

    /// <summary>Como parar o perfil: o que sinalizar e como saber que saiu. A rotina é uma só, em <see cref="Runner"/>.</summary>
    public abstract PlanoParada PlanoParada(Runner r, string nome, Perfil p, Execucao? e);

    // ---------------------------------------------------------------- build, sync e preparar

    /// <summary>Recusa o build antes de ocupar o perfil (o Comando não tem Build).</summary>
    public virtual void RecusarBuild(Perfil p) { }

    /// <summary>Complemento da mensagem "pare o perfil antes do build": o que o processo no ar trava.</summary>
    public abstract string TravadoPeloProcesso(Perfil p);

    /// <summary>A porta HTTP em uso também impede o build (o app Java não tem porta).</summary>
    public virtual bool SondaPortaNoBuild => true;

    /// <summary>Validação do build na hora, antes de rodar (erro = 400 na tela).</summary>
    public abstract void ValidarBuild(Perfil p);

    /// <summary>O build em si: compila, extrai o pacote de novo ou roda o build do npm.</summary>
    public abstract Task Construir(Runner r, string nome, Perfil p, Reserva res, bool console);

    /// <summary>Depois do build inteiro com sucesso (o Tomcat registra o cache do build).</summary>
    public virtual void AoConcluirBuild(Runner r, string nome, Perfil p) { }

    /// <summary>Depois de um build que falhou (o Tomcat invalida o cache do build).</summary>
    public virtual void AoFalharBuild(Runner r, string nome, Perfil p) { }

    protected const string SemSyncPacote = "sync não se aplica a pacote pronto: o Build extrai o pacote de novo";

    /// <summary>Por que o tipo não faz sync (a mensagem do erro); o Tomcat sobrescreve <see cref="Sync"/>.</summary>
    protected abstract string MotivoSemSync(Perfil p);

    public virtual int Sync(Runner r, string nome, Perfil p, bool automatico = false) => throw new ErroRunner(MotivoSemSync(p));

    /// <summary>Ação "preparar": o que o tipo publica (Tomcat: a base); nos demais não há o que publicar.</summary>
    public virtual List<Publicado> Preparar(Perfil p) => [];

    // ---------------------------------------------------------------- status

    /// <summary>A parte do status que é do tipo (portas, url, pacote, em uso, processo externo).</summary>
    public abstract Task<DetalheStatus> Status(Perfil p, ContextoStatus c);
}

/// <summary>Opções de <c>pit up</c>/<c>start</c>/<c>restart</c> que o início no terminal repassa ao tipo.</summary>
/// <param name="Debug">Sobe em modo depurar.</param>
/// <param name="Build">Faz o build (ou extrai o pacote de novo) antes de subir.</param>
/// <param name="SemCompilar">App Java: não compila, roda o target/classes como está.</param>
/// <param name="Desacoplar">--detach/-d: sobe em segundo plano (fora do terminal e do Job Object) e a CLI sai logo.</param>
public readonly record struct OpcoesConsole(bool Debug = false, bool Build = false, bool SemCompilar = false, bool Desacoplar = false);

/// <summary>Campos do <see cref="StatusPerfil"/> que dependem do tipo; o resto (nome, base, execução, último) o runner monta.</summary>
internal sealed class DetalheStatus
{
    public int? Porta { get; init; }
    public int PortaDebug { get; init; }
    public string? Url { get; init; }
    public string? MainClass { get; init; }
    public string? Pacote { get; init; }
    public string? Script { get; init; }
    public string? Comando { get; init; }
    public string? Pasta { get; init; }
    public bool EmUso { get; init; }
    /// <summary>Processo que o runner não acoplou (pit up, outra instância), quando há.</summary>
    public StatusExecucao? Externo { get; init; }
    public List<StatusArtefato> Artefatos { get; init; } = [];
}

/// <summary>O que o runner já sabe do perfil quando monta o status (processo acoplado, reserva ou reinício, capturas compartilhadas).</summary>
internal sealed class ContextoStatus
{
    public required string Nome { get; init; }
    /// <summary>Processo acoplado ao runner, se houver.</summary>
    public required Execucao? Acoplada { get; init; }
    /// <summary>A execução como o status mostra: processo, reserva ou reinício.</summary>
    public required StatusExecucao? Exec { get; init; }
    public required Lazy<ArvoreProcessos?> Arvore { get; init; }
    public required Lazy<IReadOnlyList<So.ProcessoTomcat>> Tomcats { get; init; }

    /// <summary>Sem processo do runner nem operação em andamento: só aí vale procurar um processo externo.</summary>
    public bool SemExecucao => Acoplada == null && Exec == null;

    /// <summary>Processo externo do perfil (nulo quando o runner já tem execução ou nada confirma o pid).</summary>
    public StatusExecucao? Externo(Perfil p, bool pronto) =>
        SemExecucao ? Runner.ExecucaoExterna(p, pronto, Arvore, Tomcats) : null;

    /// <summary>"Em uso" por processo do runner: o build não conta (o perfil continua parado).</summary>
    public bool RodandoNoRunner => Acoplada != null && Acoplada.Tipo != TipoExecucao.Build;
}

/// <summary>
/// Passos da parada de um perfil. O <see cref="Runner"/> chama na ordem: <see cref="Preparar"/>, marca Parando, loga
/// <see cref="MensagemParando"/>, <see cref="Sinalizar"/>, espera <see cref="NoAr"/> até <see cref="Prazo"/> (uma
/// <see cref="AoEsperar"/> a cada volta), <see cref="Forcar"/> se ainda no ar e <see cref="Finalizar"/>.
/// </summary>
internal abstract class PlanoParada
{
    /// <summary>Descobre o que parar; false = não há nada no ar (o plano já registrou o que o tipo registra nesse caso).</summary>
    public abstract Task<bool> Preparar();
    public abstract string MensagemParando { get; }
    /// <summary>Primeiro sinal: graceful (janelas, SIGTERM, catalina stop) ou, no npm, direto a árvore.</summary>
    public abstract Task Sinalizar();
    /// <summary>true enquanto o perfil ainda não saiu.</summary>
    public abstract Task<bool> NoAr();
    /// <summary>Prazo do sinal gracioso; o do usuário (STOP_TIMEOUT_SEG), salvo no Comando.</summary>
    public abstract TimeSpan Prazo { get; }
    public abstract TimeSpan Sonda { get; }
    /// <summary>Roda a cada volta da espera, enquanto o perfil está no ar e o prazo não acabou.</summary>
    public virtual Task AoEsperar() => Task.CompletedTask;

    /// <summary>O tipo escala para o kill forçado quando o gracioso estoura o prazo (o npm já começa matando).</summary>
    public virtual bool TemForcado => true;
    /// <summary>Loga e mata a árvore; false = nada a esperar depois.</summary>
    public virtual Task<bool> Forcar() => Task.FromResult(false);
    public virtual TimeSpan PrazoForcado => Tempos.PrazoAposForcado;
    public virtual TimeSpan SondaForcado => Tempos.SondaAposForcado;
    /// <summary>Depois da espera do kill forçado.</summary>
    public virtual Task AposForcado() => Task.CompletedTask;

    /// <summary>Resultado final: sobreviventes e portas viram erro; senão limpa o pit.pid e loga "parado".</summary>
    public abstract Task Finalizar();
}

/// <summary>
/// Lê apenas os bytes novos acrescentados a um arquivo de log desde a última consulta, preservando estado UTF-8
/// multi-byte, linhas parciais entre sondagens e reset automático em caso de truncamento.
/// </summary>
public sealed class LeitorIncrementalLog
{
    readonly string caminho;
    readonly Decoder decoder = Encoding.UTF8.GetDecoder();
    readonly StringBuilder pendente = new();
    long offset;
    bool inicioArquivo = true;

    public LeitorIncrementalLog(string caminho) => this.caminho = caminho;

    public long Offset => offset;

    /// <summary>
    /// Lê somente o trecho novo do arquivo e devolve as linhas completas recém-chegadas mais eventual trecho parcial
    /// (mantendo o parcial no buffer interno até chegar uma quebra de linha).
    /// </summary>
    public List<string> LerNovasLinhas()
    {
        var linhas = new List<string>();
        if (string.IsNullOrWhiteSpace(caminho) || !File.Exists(caminho)) return linhas;
        try
        {
            using var fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < offset)
            {
                offset = 0;
                inicioArquivo = true;
                pendente.Clear();
                decoder.Reset();
            }
            if (fs.Length == offset) return linhas;

            fs.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[8192];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
            int lidos;
            while ((lidos = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                offset += lidos;
                var qtdChars = decoder.GetChars(buffer, 0, lidos, chars, 0, flush: false);
                var inicioChar = 0;
                if (inicioArquivo && qtdChars > 0)
                {
                    inicioArquivo = false;
                    if (chars[0] == '\uFEFF') inicioChar = 1;
                }
                for (var i = inicioChar; i < qtdChars; i++)
                {
                    var ch = chars[i];
                    if (ch == '\n')
                    {
                        if (pendente.Length > 0 && pendente[^1] == '\r')
                            pendente.Length--;
                        linhas.Add(pendente.ToString());
                        pendente.Clear();
                    }
                    else
                    {
                        pendente.Append(ch);
                    }
                }
            }
            if (pendente.Length > 0)
                linhas.Add(pendente.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* log em rotação/acesso temporário */ }
        return linhas;
    }
}
