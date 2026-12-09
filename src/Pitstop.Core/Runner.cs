using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>
/// Regras do runner: subir, parar, depurar, buildar e sincronizar perfis. Usado pela API HTTP (tela), pela tray
/// (direto, no mesmo processo) e pela linha de comando.
/// </summary>
public sealed class Runner
{
    public LogHub Logs { get; } = new();
    static readonly HttpClient ClienteProntidao = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { Timeout = Tempos.TimeoutSondaHttp };

    readonly object trava = new();
    internal object Trava => trava;
    readonly Dictionary<string, Execucao> estado = new();
    readonly Dictionary<string, Reserva> reservas = new();
    readonly Dictionary<string, Ultimo> ultimos = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> syncTravas = new();
    readonly Dictionary<string, LogArquivoComando> arquivosLogComando = new();
    /// <summary>Reinício em andamento (parar + subir): cobre o intervalo em que o perfil não tem processo nem reserva.</summary>
    readonly Dictionary<string, Reserva> reinicios = new();
    readonly CancellationTokenSource autoParadaCancelamento = new();
    readonly Action<int, bool> encerrarProcesso;
    readonly int? stopTimeoutSeg;
    readonly TimeSpan? timeoutAntesDeSubir;
    readonly TimeSpan? timeoutAposPronto;
    Task? autoParadaMonitor;
    bool saindo;
    string? ultimoAvisoLimiteInvalido;

    public Runner(Action<int, bool>? encerrar = null, int? stopTimeoutSeg = null, TimeSpan? timeoutAposPronto = null, TimeSpan? timeoutAntesDeSubir = null)
    {
        encerrarProcesso = encerrar ?? So.Encerrar;
        this.stopTimeoutSeg = stopTimeoutSeg;
        this.timeoutAposPronto = timeoutAposPronto;
        this.timeoutAntesDeSubir = timeoutAntesDeSubir;
    }

    internal int TimeoutParadaSeg => stopTimeoutSeg ?? Config.StopTimeout;
    internal TimeSpan? TimeoutAposPronto => timeoutAposPronto;

    /// <summary>Mata (ou pede para sair, com <c>forcar</c> falso) a árvore do processo; nos testes é injetado.</summary>
    internal void EncerrarProcesso(int pid, bool forcar) => encerrarProcesso(pid, forcar);

    /// <summary>Trava de sync do perfil: dois syncs (tela + observador) não rodam ao mesmo tempo.</summary>
    internal object TravaSync(string nome) => syncTravas.GetOrAdd(nome, _ => new object());

    /// <summary>Arquivo de log do perfil (Comando); <see cref="Log"/> grava nele também.</summary>
    internal void RegistrarArquivoLog(string nome, LogArquivoComando arquivo)
    {
        lock (trava) arquivosLogComando[nome] = arquivo;
    }

    internal void RemoverArquivoLog(string nome)
    {
        lock (trava) arquivosLogComando.Remove(nome);
    }

    public bool Saindo { get { lock (trava) return saindo; } }

    internal void Log(string nome, string texto)
    {
        Logs.Log(nome, texto);
        LogArquivoComando? arquivo;
        lock (trava) arquivosLogComando.TryGetValue(nome, out arquivo);
        arquivo?.Escrever(texto);
    }

    internal void MarcarPronto(string nome, Execucao reg)
    {
        string? abrir = null;
        CancellationTokenSource? ctsAposPronto = null;
        lock (trava)
        {
            if (estado.GetValueOrDefault(nome) != reg || reg.Pronto != null) return;
            reg.Pronto = Agora.Ms;
            if (reg.AutoPararAposSeg is int segundos && segundos > 0)
            {
                reg.AutoPararAte = reg.Pronto.Value + segundos * 1000L;
                GarantirMonitorAutoParada();
            }
            abrir = reg.AbrirUrlAoPronto;
            if (!reg.Parando && reg.LinhaFalha == null && !saindo && reg.AposPronto != "")
            {
                ctsAposPronto = new CancellationTokenSource();
                reg.CancelamentoAposPronto = ctsAposPronto;
            }
        }
        if (abrir != null) Proc.AbrirUrl(abrir);
        if (ctsAposPronto != null) _ = Task.Run(() => ExecutarAposPronto(nome, reg, ctsAposPronto));
    }

    async Task ExecutarAposPronto(string nome, Execucao reg, CancellationTokenSource cts)
    {
        try
        {
            await AposPronto.Executar(
                reg.AposPronto,
                reg.AposProntoPasta,
                reg.AposProntoEnv,
                linha => Log(nome, linha),
                encerrarProcesso,
                proc =>
                {
                    lock (trava)
                    {
                        if (proc == null)
                        {
                            reg.ProcessoAposPronto = null;
                            return true;
                        }
                        if (reg.Parando || estado.GetValueOrDefault(nome) != reg || saindo || cts.IsCancellationRequested)
                            return false;
                        reg.ProcessoAposPronto = proc;
                        return true;
                    }
                },
                cts.Token,
                timeoutAposPronto).ConfigureAwait(false);
        }
        finally
        {
            lock (trava)
            {
                if (reg.CancelamentoAposPronto == cts) reg.CancelamentoAposPronto = null;
            }
            cts.Dispose();
        }
    }

    internal void CancelarAposPronto(Execucao reg)
    {
        CancellationTokenSource? cts;
        Process? proc;
        lock (trava)
        {
            cts = reg.CancelamentoAposPronto;
            proc = reg.ProcessoAposPronto;
        }
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited) encerrarProcesso(proc.Id, true);
            }
            catch (Exception ex) when (So.FalhaDeProcesso(ex) || ex is ObjectDisposedException) { }
        }
    }

    /// <summary>Um único monitor para todos os prazos; nunca observa porta, log ou processo externo.</summary>
    void GarantirMonitorAutoParada()
    {
        if (autoParadaMonitor is { IsCompleted: false }) return;
        autoParadaMonitor = Task.Run(MonitorarAutoParadas);
    }

    async Task MonitorarAutoParadas()
    {
        try
        {
            while (!autoParadaCancelamento.IsCancellationRequested)
            {
                List<(string Nome, Execucao Exec)> vencidas = [];
                long proximo = Agora.Ms + Tempos.AutoParadaCicloMaxMs;
                var existePrazoAtivo = false;
                lock (trava)
                {
                    foreach (var (nome, exec) in estado)
                    {
                        if (exec.AutoPararAte is not long ate || exec.MotivoParada != null || exec.Parando) continue;
                        if (exec.ProximaTentativaAutoParada > Agora.Ms) { existePrazoAtivo = true; continue; }
                        if (exec.Child.HasExited) continue;
                        existePrazoAtivo = true;
                        if (ate <= Agora.Ms)
                        {
                            exec.MotivoParada = "auto-duracao";
                            exec.Parando = true;
                            vencidas.Add((nome, exec));
                        }
                        else proximo = Math.Min(proximo, ate);
                    }
                    if (!existePrazoAtivo)
                    {
                        autoParadaMonitor = null;
                        return;
                    }
                }
                foreach (var (nome, exec) in vencidas)
                    _ = PararAutomaticamente(nome, exec);
                var espera = Math.Clamp(proximo - Agora.Ms, Tempos.AutoParadaCicloMinMs, Tempos.AutoParadaCicloMaxMs);
                await Task.Delay((int)espera, autoParadaCancelamento.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (autoParadaCancelamento.IsCancellationRequested) { /* o runner está saindo: fim normal do monitor */ }
    }

    async Task PararAutomaticamente(string nome, Execucao exec)
    {
        if (exec.FalhasAutoParada == 0)
            Log(nome, "[pit] auto-parada após " + exec.AutoPararAposSeg + "s desde pronto; encerrando...");
        try { await PararAgora(nome, exec).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // desfaz a marcação para o monitor tentar de novo (com recuo); só loga a primeira falha
            bool primeira;
            lock (trava)
            {
                primeira = exec.FalhasAutoParada == 0;
                if (estado.GetValueOrDefault(nome) == exec && exec.MotivoParada == "auto-duracao")
                {
                    exec.MotivoParada = null;
                    exec.Parando = false;
                    exec.FalhasAutoParada++;
                    exec.ProximaTentativaAutoParada = Agora.Ms + Math.Min(Tempos.AutoParadaRecuoMaxMs, Tempos.AutoParadaRecuoBaseMs << Math.Min(exec.FalhasAutoParada, 5));
                }
            }
            if (primeira) Log(nome, "[pit] ERRO auto-parada (nova tentativa com recuo): " + ex.Message);
        }
    }

    internal Execucao? Em(string nome)
    {
        lock (trava) return estado.GetValueOrDefault(nome);
    }

    internal void GravarUltimo(string nome, Ultimo u)
    {
        lock (trava) ultimos[nome] = u;
    }

    /// <summary>Perfis com processo do runner ou com operação em andamento (inclusive entre um processo e outro).</summary>
    public string[] EmExecucao()
    {
        lock (trava) return estado.Keys.Union(reservas.Keys).Union(reinicios.Keys).ToArray();
    }

    // ---------------------------------------------------------------- reserva do perfil

    /// <summary>
    /// Ocupa o perfil do começo ao fim da operação, sob a trava: dois cliques (tela + tray) não sobem nem buildam em
    /// dobro. <paramref name="emExecucao"/> = mensagem quando já há processo do runner no perfil.
    /// </summary>
    internal Reserva Reservar(string nome, TipoExecucao tipo, string? emExecucao = null, Func<Execucao, string>? erroEmExecucao = null, bool permitirEmExecucao = false)
    {
        lock (trava)
        {
            if (estado.GetValueOrDefault(nome) is { } e && (!permitirEmExecucao || e.Tipo == TipoExecucao.Build))
                throw new ErroRunner(erroEmExecucao?.Invoke(e) ?? emExecucao ?? nome + " já está em execução (" + e.Tipo.Id() + ")");
            if (reservas.GetValueOrDefault(nome) is { } r) throw new ErroRunner(nome + " já está ocupado (" + r.Tipo.Id() + " em andamento)");
            if (reinicios.ContainsKey(nome)) throw new ErroRunner(nome + " está reiniciando");
            var nova = new Reserva { Tipo = tipo };
            reservas[nome] = nova;
            return nova;
        }
    }

    internal void Liberar(string nome, Reserva r)
    {
        lock (trava)
            if (reservas.GetValueOrDefault(nome) == r) reservas.Remove(nome);
    }

    /// <summary>Stop pedido entre um processo e outro: o próximo passo não começa.</summary>
    internal static void ChecarCancelado(Reserva? r, string mensagem = "cancelado")
    {
        if (r?.Cancelado == true) throw new ErroRunner(mensagem) { Cancelado = true };
    }

    /// <summary>Executa a condição opcional <c>antesDeSubir</c> do perfil, integrada à reserva ou ao cancelamento da CLI.</summary>
    internal async Task ExecutarAntesDeSubir(string nome, Perfil p, Reserva? res, CancellationToken parar = default)
    {
        if (string.IsNullOrWhiteSpace(p.AntesDeSubir)) return;
        CancellationTokenSource? ctsLocal = null;
        var token = parar;
        if (res != null)
        {
            ctsLocal = CancellationTokenSource.CreateLinkedTokenSource(parar);
            lock (trava)
            {
                if (res.Cancelado || saindo)
                {
                    ctsLocal.Dispose();
                    throw new ErroRunner("subida cancelada durante antesDeSubir") { Cancelado = true };
                }
                res.Cancelamento = ctsLocal;
            }
            token = ctsLocal.Token;
        }
        try
        {
            await AntesDeSubir.Executar(
                p,
                linha => Log(nome, linha),
                encerrarProcesso,
                res == null ? null : proc => RegistrarProcessoAuxiliar(res, proc),
                token,
                timeoutAntesDeSubir).ConfigureAwait(false);
        }
        finally
        {
            if (res != null)
            {
                lock (trava)
                {
                    if (res.Cancelamento == ctsLocal) res.Cancelamento = null;
                    res.ProcessoAuxiliar = null;
                }
                ctsLocal?.Dispose();
            }
        }
    }

    void RegistrarProcessoAuxiliar(Reserva res, Process? proc)
    {
        var cancelar = false;
        lock (trava)
        {
            res.ProcessoAuxiliar = proc;
            cancelar = proc != null && (res.Cancelado || saindo);
        }
        if (cancelar && proc != null)
        {
            try { if (!proc.HasExited) encerrarProcesso(proc.Id, true); }
            catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* processo auxiliar já saiu */ }
        }
    }

    void CancelarReserva(Reserva res)
    {
        CancellationTokenSource? cts;
        Process? aux;
        lock (trava)
        {
            res.Cancelado = true;
            cts = res.Cancelamento;
            aux = res.ProcessoAuxiliar;
        }
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* passo auxiliar já terminou */ }
        }
        if (aux != null)
        {
            try { if (!aux.HasExited) encerrarProcesso(aux.Id, true); }
            catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* processo auxiliar já saiu */ }
        }
    }

    // ---------------------------------------------------------------- saída dos processos

    /// <summary>Build: [INFO]/[WARNING] só o que mostra progresso; [ERROR] e texto solto (stacktrace, cmd) passam sempre.</summary>
    static readonly Regex BuildUtil = new(
        @"^\[INFO\] (Building |Compiling |Changes detected|Nothing to compile|Packaging webapp|Reactor Summary|BUILD |Total time|.*\b(SUCCESS|FAILURE|SKIPPED)\b)");

    static bool LinhaBuild(string l) =>
        l.Trim() != "" && (!Regex.IsMatch(l, @"^\[(INFO|WARNING|DEBUG)\]") || BuildUtil.IsMatch(l));

    /// <summary>Build do npm: saída inteira, só sem as linhas em branco.</summary>
    static bool LinhaNaoVazia(string l) => l.Trim() != "";

    /// <summary>prontoLog do perfil lento demais (timeout da regex): a linha só não marca "pronto".</summary>
    static bool Casa(Regex? re, string l)
    {
        try { return re?.IsMatch(l) == true; }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>O timer de 3 s não pode declarar pronto uma execução cuja falhaLog já casou.</summary>
    public static bool PodeMarcarProntoPorTempo(Execucao reg) => reg.LinhaFalha == null;

    /// <summary>Falha de log é texto literal, sem regex; vazio desabilita a detecção.</summary>
    public static bool LinhaCasaFalha(string falhaLog, string linha) =>
        falhaLog != "" && linha.Contains(falhaLog, StringComparison.Ordinal);

    /// <summary>Processa uma linha do pipeline: falha literal é registrada uma vez e impede prontidão na linha.</summary>
    public static bool ProcessarLinhaSaida(Execucao reg, string linha)
    {
        if (reg.LinhaFalha == null && LinhaCasaFalha(reg.FalhaLog, linha))
        {
            reg.LinhaFalha = linha;
            return false;
        }
        return reg.LinhaFalha == null && reg.Pronto == null && Casa(reg.ProntoRe, linha);
    }

    /// <summary>Códigos de cor/cursor do terminal (dev server do npm mesmo com NO_COLOR): o log é texto puro.</summary>
    static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]");

    internal void Encaminhar(string nome, Process child, Func<string, bool>? filtro)
    {
        void Sai(string? l)
        {
            if (l == null) return;
            if (l.Contains('\x1B')) l = Ansi.Replace(l, "");
            if (filtro != null) { if (filtro(l)) Log(nome, l); return; }

            var reg = Em(nome);
            var falhaAntes = reg?.LinhaFalha;
            var prontoNestaLinha = reg != null && reg.Child == child && ProcessarLinhaSaida(reg, l);
            if (falhaAntes == null && reg?.LinhaFalha != null && reg.Child == child)
            {
                Log(nome, "[pit] falhaLog correspondeu: " + l);
            }
            if (reg != null && reg.Child == child && reg.MarcadorComando is { } marcador &&
                l.StartsWith("@@PIT:" + marcador + ":", StringComparison.Ordinal) && l.EndsWith("@@", StringComparison.Ordinal))
            {
                var miolo = l[("@@PIT:" + marcador + ":").Length..^2];
                if (int.TryParse(miolo, out var numero) && reg.LinhasComando?.TryGetValue(numero, out var comando) == true)
                {
                    reg.LinhaAtual = numero;
                    Log(nome, "[pit] executando linha " + numero + ": " + comando);
                    return;
                }
            }
            // porta aberta não é deploy pronto: "Server startup in"/prontoLog marca o fim da subida.
            if (prontoNestaLinha && reg is { } execReg)
            {
                if (execReg.ProntidaoHttp is { } endereco)
                {
                    if (Interlocked.Exchange(ref execReg.SondaIniciada, 1) == 0)
                        _ = ObservarHttpPronto(nome, execReg, endereco);
                }
                else MarcarPronto(nome, execReg);
            }
            Log(nome, l);
        }
        child.OutputDataReceived += (_, e) => Sai(e.Data);
        child.ErrorDataReceived += (_, e) => Sai(e.Data);
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
    }

    /// <summary>O log de startup confirma o Tomcat, mas a aplicação pode demorar para responder.</summary>
    async Task ObservarHttpPronto(string nome, Execucao reg, Uri url)
    {
        var inicio = Agora.Ms;
        var avisou = false;
        while (Em(nome) == reg && reg.Pronto == null)
        {
            try
            {
                using var resposta = await ClienteProntidao.GetAsync(url).ConfigureAwait(false);
                if ((int)resposta.StatusCode is >= 200 and < 400)
                {
                    Log(nome, "[pit] aplicação respondeu HTTP " + (int)resposta.StatusCode +
                        " em " + Agora.Duracao(Agora.Ms - inicio));
                    MarcarPronto(nome, reg);
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { /* aplicação ainda não responde: tenta de novo no próximo ciclo (avisa aos 30 s) */ }
            if (!avisou && Agora.Ms - inicio > Tempos.AvisoProntidaoHttpMs)
            {
                avisou = true;
                Log(nome, "[pit] AVISO Tomcat iniciado, aguardando aplicação em " + url);
            }
            await Task.Delay(Tempos.SondaProntidaoHttp).ConfigureAwait(false);
        }
    }

    /// <summary>Registra a execução do perfil, encaminha a saída e devolve o código de saída quando terminar.</summary>
    internal Task<int> Acoplar(string nome, Execucao reg, bool filtrar = true)
    {
        var child = reg.Child;
        lock (trava) estado[nome] = reg;
        var ehBuild = reg.Tipo == TipoExecucao.Build;
        Encaminhar(nome, child, ehBuild ? (filtrar ? LinhaBuild : LinhaNaoVazia) : null);
        // sem critério explícito: apps existentes ficam prontos após 3 s; quem declara ProntoAoIniciar (Comando) já sobe pronto.
        if (!ehBuild && reg.ProntoRe == null && reg.PortaPronto == null)
        {
            if (reg.ProntoAoIniciar) MarcarPronto(nome, reg);
            else _ = Task.Delay(Tempos.ProntoPorTempo).ContinueWith(_ => { if (PodeMarcarProntoPorTempo(reg)) MarcarPronto(nome, reg); });
        }
        return Task.Run(async () =>
        {
            await child.WaitForExitAsync().ConfigureAwait(false);
            var code = child.ExitCode;
            if (code != 0 && reg.LinhaAtual is int ln &&
                reg.LinhasComando?.TryGetValue(ln, out var comandoFalhou) == true)
                Log(nome, "[pit] falha na linha " + ln + ": " + comandoFalhou + " (código " + code + ")");
            Log(nome, "[pit] " + reg.Tipo.Id() + " terminou (código " + code + ")");

            // VoltaAParado (Comando) sempre volta ao estado Parado; o resultado fica em Ultimo. Nos demais, saída inesperada continua sendo queda.
            var voltaAParado = reg.VoltaAParado;
            LogArquivoComando? arquivo = null;
            lock (trava)
            {
                var normal = reg.Parando || (reg.SaidaZeroNormal && code == 0);
                var motivo = reg.MotivoParada ?? (voltaAParado ? (code == 0 ? "sucesso" : "falha") : null);
                if (reg.Tipo != TipoExecucao.Build)
                    ultimos[nome] = new Ultimo
                    {
                        Tipo = reg.Tipo,
                        Ok = voltaAParado ? code == 0 && motivo == "sucesso" : normal,
                        Codigo = code,
                        Cancelado = motivo == "usuario" ? true : null,
                        Motivo = motivo,
                        Falha = reg.LinhaFalha != null,
                        LinhaFalha = reg.LinhaFalha,
                        Parado = voltaAParado ? true : normal,
                        Fim = Agora.Ms,
                        Duracao = Agora.Ms - reg.Inicio,
                    };
                if (estado.GetValueOrDefault(nome)?.Child == child) estado.Remove(nome);
                if (reg.FechaArquivoLog && arquivosLogComando.Remove(nome, out var arq)) arquivo = arq;
            }
            reg.SyncWatcher?.Dispose();
            CancelarAposPronto(reg);
            arquivo?.Dispose();
            if (reg.ScriptTemporario != null) ComandoApp.ApagarScript(reg.ScriptTemporario);
            return code;
        });
    }

    // ---------------------------------------------------------------- iniciar

    public async Task IniciarAutomaticos()
    {
        if (Environment.GetEnvironmentVariable("PIT_SEM_AUTOSTART") == "1") return;
        var cfg = Config.Ler();
        foreach (var nome in Config.NomesPerfis(cfg))
        {
            Perfil p;
            try { p = Config.LerPerfil(cfg, nome); }
            catch (ErroRunner ex)
            {
                Log(nome, "[pit] ERRO perfil inválido, início automático ignorado: " + ex.Message);
                Console.Error.WriteLine("[pit] perfil " + nome + " inválido, início automático ignorado: " + ex.Message);
                continue;
            }
            if (!p.Info.Estrategia.IniciaComORunner(p)) continue;
            try { await Iniciar(nome, false).ConfigureAwait(false); }
            catch (Exception ex) { Log(nome, "[pit] ERRO início automático: " + ex.Message); }
        }
    }

    /// <summary>Sobe o perfil pelo contrato do tipo (<see cref="EstrategiaPerfil.Iniciar"/>): validação, reserva e subida.</summary>
    public async Task Iniciar(string nome, bool debug, bool semCompilar = false)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        await p.Info.Estrategia.Iniciar(this, nome, p, debug, semCompilar).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>pit up</c>/<c>start</c>/<c>restart</c>: o mesmo contrato por tipo da tela (<see cref="EstrategiaPerfil.IniciarNoConsole"/>),
    /// com o processo no console atual. Não acopla a execução (só grava o pit.pid) e bloqueia até o processo sair;
    /// devolve o código de saída. <paramref name="parar"/>: Ctrl+C do terminal, que também chega ao processo filho.
    /// </summary>
    public async Task<int> IniciarNoConsole(string nome, OpcoesConsole opcoes, CancellationToken parar = default)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        return await p.Info.Estrategia.IniciarNoConsole(this, nome, p, opcoes, parar).ConfigureAwait(false);
    }

    /// <summary>
    /// Portas do perfil livres e nenhum processo do pit.pid vivo (o que cada tipo checa está em
    /// <see cref="EstrategiaPerfil.ChecarLivre"/>). A mesma checagem vale para a tela, a tray e o pit up.
    /// </summary>
    public static Task ChecarLivre(Perfil p, bool debug) => p.Info.Estrategia.ChecarLivre(p, debug);

    /// <summary>Processo gravado no pit.pid: o Tomcat e o npm sobem pelo shell (cmd/sh); o app Java é o próprio java.</summary>
    public static string ExePid(Perfil p) => p.Info.Estrategia.ExePid(p);

    // Pontas que a linha de comando, a tela e os testes chamam direto; o trabalho é de cada tipo.
    public static void ValidarWar(Perfil p) => EstrategiaTomcat.ValidarWar(p);

    /// <summary>Extrai os wars que faltam (ou todos, com <paramref name="forcar"/>: o Build do perfil "war").</summary>
    public void PrepararWar(string nome, Perfil p, bool forcar, Reserva? res) => EstrategiaTomcat.PrepararWar(this, nome, p, forcar, res);

    /// <summary>Pacote do perfil "zip": extrai, acha o jar e a pasta de trabalho. Devolve (jar, pasta de trabalho).</summary>
    public (string Jar, string Trabalho) PrepararZip(string nome, Perfil p, bool forcar, Reserva? res) => EstrategiaJava.PrepararZip(this, nome, p, forcar, res);

    public static void ValidarJava(Perfil p) => EstrategiaJava.Validar(p);

    // ---------------------------------------------------------------- parar

    /// <summary>Stop da tela, da tray e do pit down. Durante um reinício, cancela a subida que viria depois.</summary>
    public Task Parar(string nome)
    {
        var cancelouReinicio = false;
        Execucao? execParando = null;
        lock (trava)
        {
            if (reinicios.GetValueOrDefault(nome) is { } ri)
            {
                ri.Cancelado = true;
                cancelouReinicio = true;
            }
            // Registra a intenção manual atomicamente antes de qualquer I/O para vencer corrida com auto-parada.
            if (estado.GetValueOrDefault(nome) is { Tipo: not TipoExecucao.Build } exec)
            {
                exec.Parando = true;
                exec.MotivoParada = "usuario";
                execParando = exec;
            }
        }
        if (execParando != null) CancelarAposPronto(execParando);
        if (cancelouReinicio) Log(nome, "[pit] reinício cancelado: fica parado");
        return PararAgora(nome);
    }

    /// <summary>
    /// A rotina única de parada: cancela build/subida em andamento ou segue o <see cref="PlanoParada"/> do tipo
    /// (sinalizar, esperar a saída, forçar, conferir o que sobrou).
    /// </summary>
    async Task PararAgora(string nome, Execucao? esperado = null)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        var e = Em(nome);
        if (esperado != null && e != esperado) return;
        if (esperado != null && esperado.Child.HasExited) return;
        Reserva? res;
        lock (trava) res = reservas.GetValueOrDefault(nome);
        // build/compilação: derruba a árvore do Maven e avisa o loop. Entre um processo e outro não há árvore para
        // derrubar: só a reserva sabe que o perfil está ocupado, e o próximo passo não começa
        if (e is { Tipo: TipoExecucao.Build } || (e == null && res != null))
        {
            if (res != null) CancelarReserva(res);
            if (e == null)
            {
                Log(nome, "[pit] cancelando " + res!.Tipo.Id() + " (o próximo passo não começa)...");
                return;
            }
            e.Cancelado = true;
            Log(nome, "[pit] cancelando build (pid " + e.Child.Id + ")...");
            encerrarProcesso(e.Child.Id, true);
            return;
        }
        var plano = p.Info.Estrategia.PlanoParada(this, nome, p, e);
        if (!await plano.Preparar().ConfigureAwait(false)) return;
        if (e != null)
        {
            lock (trava) { e.Parando = true; e.MotivoParada ??= "usuario"; }
            CancelarAposPronto(e);
        }
        Log(nome, plano.MensagemParando);
        await Encerrar(plano).ConfigureAwait(false);
        await plano.Finalizar().ConfigureAwait(false);
    }

    /// <summary>Sinaliza, espera a saída até o prazo do tipo e, se ainda no ar, força a árvore e espera de novo.</summary>
    internal async Task Encerrar(PlanoParada plano)
    {
        await plano.Sinalizar().ConfigureAwait(false);
        var noAr = await EsperarSaida(plano.NoAr, plano.Prazo, plano.Sonda, plano.AoEsperar).ConfigureAwait(false);
        if (!noAr || !plano.TemForcado) return;
        // o processo pode ter saído na janela da última sonda: só força se ainda estiver no ar (como o código antigo)
        if (!await plano.NoAr().ConfigureAwait(false)) return;
        if (!await plano.Forcar().ConfigureAwait(false)) return;
        await EsperarSaida(plano.NoAr, plano.PrazoForcado, plano.SondaForcado).ConfigureAwait(false);
        await plano.AposForcado().ConfigureAwait(false);
    }

    /// <summary>
    /// Espera <paramref name="noAr"/> ficar falso, olhando a cada <paramref name="sonda"/>, por até <paramref name="prazo"/>.
    /// Devolve true se ainda estava no ar quando acabou o prazo.
    /// </summary>
    internal static async Task<bool> EsperarSaida(Func<Task<bool>> noAr, TimeSpan prazo, TimeSpan sonda, Func<Task>? aCadaVolta = null)
    {
        var fim = Agora.Ms + (long)prazo.TotalMilliseconds;
        bool vivo;
        while ((vivo = await noAr().ConfigureAwait(false)) && Agora.Ms < fim)
        {
            if (aCadaVolta != null) await aCadaVolta().ConfigureAwait(false);
            await Task.Delay(sonda).ConfigureAwait(false);
        }
        return vivo;
    }

    /// <summary>
    /// Fim da parada: sobreviventes (ou a porta ainda ocupada, quando o tipo a checa) viram erro com aviso no log; sem
    /// nada vivo, limpa o pit.pid e registra "parado".
    /// </summary>
    internal async Task FinalizarParada(string nome, Perfil p, List<PidArquivo.EntradaArvore> sobreviventes, bool checarPorta)
    {
        var portaOcupada = checarPorta && p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
        if (sobreviventes.Count > 0)
        {
            PidArquivo.AtualizarPrincipal(p, sobreviventes);
            var pids = string.Join(", ", sobreviventes.Select(x => x.Pid));
            var detalhePorta = portaOcupada ? " e a porta " + p.Porta + " continua ocupada" : "";
            FalharParada(nome, nome + " ainda está no ar (pid " + pids + ")" + detalhePorta + "; não foi possível encerrar o processo");
        }
        if (portaOcupada)
        {
            PidArquivo.Limpar(p);
            var pidPorta = So.PidNaPorta(p.Porta);
            var detalhePid = pidPorta is int dp ? " (pid " + dp + ")" : "";
            FalharParada(nome, nome + ": porta " + p.Porta + " continua ocupada após a parada" + detalhePid);
        }
        PidArquivo.Limpar(p);
        Log(nome, "[pit] " + nome + " parado");
    }

    void FalharParada(string nome, string msg)
    {
        Log(nome, "[pit] AVISO " + msg);
        throw new ErroRunner(msg);
    }

    /// <summary>Resultado de uma subida ou build que falhou (ou foi cancelado pelo Stop).</summary>
    static Ultimo UltimoFalhaBuild(Exception ex, long t0) => new()
    {
        Tipo = TipoExecucao.Build, Ok = false, Cancelado = ex is ErroRunner { Cancelado: true }, Erro = ex.Message,
        Fim = Agora.Ms, Duracao = Agora.Ms - t0,
    };

    /// <summary>
    /// Falha de uma subida em segundo plano (war, Maven, compilação): grava o último resultado como build que falhou
    /// e loga "subida cancelada" ou o erro com o <paramref name="prefixoErro"/> do passo.
    /// </summary>
    internal void FalharSubida(string nome, Exception ex, long t0, string prefixoErro = "ERRO ")
    {
        GravarUltimo(nome, UltimoFalhaBuild(ex, t0));
        Log(nome, "[pit] " + (ex is ErroRunner { Cancelado: true } ? "subida cancelada" : prefixoErro + ex.Message));
    }

    /// <summary>
    /// Executa um processo de build sem sobrescrever estado[nome] quando já existe um servidor rodando
    /// no mesmo Runner (ex.: build com --forcar).
    /// </summary>
    internal async Task<int> ExecutarProcessoBuild(string nome, Process child, Reserva? res, bool console, bool filtrar)
    {
        if (console)
        {
            await child.WaitForExitAsync().ConfigureAwait(false);
            return child.ExitCode;
        }
        if (Em(nome) is { Tipo: not TipoExecucao.Build })
        {
            Encaminhar(nome, child, filtrar ? LinhaBuild : LinhaNaoVazia);
            await child.WaitForExitAsync().ConfigureAwait(false);
            if (res?.Cancelado == true) throw new ErroRunner("cancelado") { Cancelado = true };
            return child.ExitCode;
        }
        var reg = new Execucao { Child = child, Tipo = TipoExecucao.Build };
        var code = await Acoplar(nome, reg, filtrar).ConfigureAwait(false);
        if (reg.Cancelado || res?.Cancelado == true) throw new ErroRunner("cancelado") { Cancelado = true };
        return code;
    }

    // ---------------------------------------------------------------- reiniciar

    /// <summary>
    /// Parar + subir no mesmo modo (debug continua debug). Validação na hora (erro = 400 na tela, balão na tray);
    /// o resto em segundo plano: o stop do Tomcat pode levar STOP_TIMEOUT_SEG. Perfil no ar fora desta tela
    /// (pit up) também reinicia: para pelo pit.pid e sobe pelo runner.
    /// </summary>
    public void ReservarReinicio(string nome)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        Reserva? r = null;
        bool debug;
        lock (trava)
        {
            if (reinicios.ContainsKey(nome)) throw new ErroRunner(nome + " já está reiniciando");
            if (reservas.GetValueOrDefault(nome) is { } rs) throw new ErroRunner(nome + " está ocupado (" + rs.Tipo.Id() + " em andamento)");
            var e = estado.GetValueOrDefault(nome);
            if (e is { Tipo: TipoExecucao.Build }) throw new ErroRunner(nome + ": build em andamento");
            debug = e?.Debug == true;
            if (e != null)   // sem processo do runner: confere "no ar por fora" abaixo, fora da trava (sonda de porta)
            {
                r = new Reserva { Tipo = TipoExecucao.Reinicio };
                reinicios[nome] = r;
            }
        }
        if (r == null)
        {
            // pelo ownership confirmado (pit.pid/pit.arvore/CATALINA_BASE), não pela porta isoladamente
            var fora = PidArquivo.ResolverPrincipal(p) != null;
            if (!fora) throw new ErroRunner(nome + " não está no ar pelo runner: use Iniciar");
            lock (trava)
            {
                if (estado.ContainsKey(nome) || reservas.ContainsKey(nome) || reinicios.ContainsKey(nome))
                    throw new ErroRunner(nome + " mudou de estado; tente de novo");
                r = new Reserva { Tipo = TipoExecucao.Reinicio };
                reinicios[nome] = r;
            }
        }
        var reserva = r;
        _ = Task.Run(async () =>
        {
            try
            {
                Log(nome, "[pit] reiniciando" + (debug ? " em debug" : "") + "...");
                await PararAgora(nome).ConfigureAwait(false);
                // Parar já espera o processo sair; esta espera cobre o fim do acoplamento (estado[] limpo)
                await EsperarSaida(() => Task.FromResult(Em(nome) != null), Tempos.PrazoFimAcoplamento, Tempos.SondaFimAcoplamento).ConfigureAwait(false);
                if (Em(nome) != null) throw new ErroRunner("não parou; reinício cancelado");
                lock (trava)
                {
                    if (reserva.Cancelado) return;
                    reinicios.Remove(nome);   // Iniciar reserva o perfil a partir daqui
                }
                await Iniciar(nome, debug).ConfigureAwait(false);
            }
            catch (Exception ex) { Log(nome, "[pit] ERRO " + ex.Message); }
            finally
            {
                lock (trava)
                    if (reinicios.GetValueOrDefault(nome) == reserva) reinicios.Remove(nome);
            }
        });
    }

    // ---------------------------------------------------------------- build e sync

    /// <summary>Build pela linha de comando ou API: valida, ocupa o perfil e roda até o fim. Com <paramref name="forcar"/>, compila mesmo com o perfil no ar.</summary>
    public async Task Build(string nome, bool console = false, bool forcar = false) =>
        await RodarBuild(nome, await ReservarBuild(nome, forcar).ConfigureAwait(false), console).ConfigureAwait(false);

    static string MensagemBuildEmUso(string nome, string motivo, string travado, bool comOwnership) => comOwnership
        ? $"pare o perfil '{nome}' antes do build: {motivo}{travado}. Pare o perfil com 'pit down {nome}', use 'pit build {nome} --forcar' para compilar com ele ativo, ou 'pit build {nome} --reiniciar' para reciclar o processo."
        : $"pare o perfil '{nome}' antes do build: {motivo}{travado}. Pare o processo que usa a porta ou use 'pit build {nome} --forcar' para compilar mesmo assim.";

    /// <summary>
    /// Recusa o build com o perfil no ar (salvo com <paramref name="forcar"/>) e ocupa o perfil. Vale também para o
    /// que subiu por fora (pit up, outra instância): não está em estado[], mas trava os arquivos do mesmo jeito.
    /// Erro aqui = 400 na tela.
    /// </summary>
    async Task<Reserva> ReservarBuild(string nome, bool forcar = false)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        var estrategia = p.Info.Estrategia;
        estrategia.RecusarBuild(p);
        var travado = estrategia.TravadoPeloProcesso(p);
        var res = Reservar(nome, TipoExecucao.Build,
            erroEmExecucao: e => e.Tipo == TipoExecucao.Build
                ? nome + " já está em execução (build)"
                : MensagemBuildEmUso(nome, "perfil em execução (pid " + e.Child.Id + ")", travado, comOwnership: true),
            permitirEmExecucao: forcar);
        try
        {
            var ativoFora = PidArquivo.ResolverPrincipal(p);
            var portaEmUso = estrategia.SondaPortaNoBuild && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
            if (!forcar)
            {
                if (ativoFora is { } af)
                    throw new ErroRunner(MensagemBuildEmUso(nome, "perfil em execução fora desta tela (pid " + af.Pid + ")", travado, comOwnership: true));
                if (portaEmUso)
                {
                    var pidPorta = So.PidNaPorta(p.Porta);
                    var detalhePorta = "porta " + p.Porta + " em uso" + (pidPorta is int dp ? " (pid " + dp + ")" : "");
                    throw new ErroRunner(MensagemBuildEmUso(nome, detalhePorta, travado, comOwnership: false));
                }
            }
            else if (Em(nome) is { Tipo: not TipoExecucao.Build } || ativoFora != null || portaEmUso)
            {
                Log(nome, "[pit] AVISO compilando " + nome + " com o perfil no ar (--forcar)");
            }
            estrategia.ValidarBuild(p);
            return res;
        }
        catch
        {
            Liberar(nome, res);
            throw;
        }
    }

    /// <summary>Resultado do build inteiro (todos os artefatos) fica em ultimos para o status/tray. Libera a reserva no fim.</summary>
    async Task RodarBuild(string nome, Reserva res, bool console)
    {
        var t0 = Agora.Ms;
        try
        {
            await BuildArtefatos(nome, res, console).ConfigureAwait(false);
            var publicado = Config.LerPerfil(Config.Ler(), nome);
            publicado.Info.Estrategia.AoConcluirBuild(this, nome, publicado);
            Servido.Registrar(publicado, "build");
            GravarUltimo(nome, new Ultimo { Tipo = TipoExecucao.Build, Ok = true, Codigo = 0, Fim = Agora.Ms, Duracao = Agora.Ms - t0 });
        }
        catch (Exception ex)
        {
            var perfil = Config.LerPerfil(Config.Ler(), nome);
            perfil.Info.Estrategia.AoFalharBuild(this, nome, perfil);
            GravarUltimo(nome, UltimoFalhaBuild(ex, t0));
            throw;
        }
        finally { Liberar(nome, res); }
    }

    internal async Task BuildArtefatos(string nome, Reserva res, bool console)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        await p.Info.Estrategia.Construir(this, nome, p, res, console).ConfigureAwait(false);
    }

    public int Sync(string nome, bool automatico = false)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        return p.Info.Estrategia.Sync(this, nome, p, automatico);
    }

    // ---------------------------------------------------------------- status e ações

    /// <summary>
    /// Quando outro processo Pitstop iniciou o perfil (pit up / outra instância), ou quando o wrapper saiu
    /// deixando a JVM do Tomcat ativa, o pit.pid/pit.arvore ou -Dcatalina.base identifica o processo real.
    /// Porta ocupada isoladamente NÃO prova propriedade.
    /// A execução externa não é acoplada ao Runner atual, mas pode ser exibida e parada com segurança.
    /// </summary>
    internal static StatusExecucao? ExecucaoExterna(Perfil p, bool pronto, Lazy<ArvoreProcessos?> arvore, Lazy<IReadOnlyList<So.ProcessoTomcat>> tomcats)
    {
        var principal = PidArquivo.ResolverPrincipal(p, arvore.Value, p.EhTomcat ? tomcats.Value : null);
        if (principal is not { } ativo) return null;
        long desde = 0;
        try
        {
            using var processo = Process.GetProcessById(ativo.Pid);
            desde = new DateTimeOffset(processo.StartTime).ToUnixTimeMilliseconds();
        }
        catch { /* PID validado acima; início é apenas metadado de exibição. */ }
        return new StatusExecucao
        {
            Tipo = TipoExecucao.Externo, Pid = ativo.Pid, Desde = desde,
            Pronto = pronto ? desde : null,
        };
    }

    static void MedirMemoria(StatusExecucao? exec, Lazy<ArvoreProcessos?> arvore)
    {
        if (exec == null) return;
        var resultado = MemoriaProcessos.Medir(exec.Pid, arvore);
        exec.MemoriaBytes = resultado.MemoriaBytes;
        exec.EstadoMemoria = resultado.Estado;
    }

    /// <summary>Estado de todos os perfis. Sondas de porta em paralelo (porta fechada demora até o timeout).</summary>
    public async Task<List<StatusPerfil>> Status()
    {
        var cfg = Config.Ler();
        // uma única captura da árvore de processos e JVMs Tomcat por consulta, compartilhada por todos os perfis
        var arvore = new Lazy<ArvoreProcessos?>(ArvoreProcessos.Capturar);
        var tomcats = new Lazy<IReadOnlyList<So.ProcessoTomcat>>(So.ListarProcessosTomcat);
        var itens = await Task.WhenAll(Config.NomesPerfis(cfg).Select(async nome =>
        {
            Perfil p;
            // um perfil inválido (ex.: tipo desconhecido) aparece como inválido, sem derrubar a lista dos outros
            try { p = Config.LerPerfil(cfg, nome); }
            catch (ErroRunner ex) { return new StatusPerfil { Nome = nome, Tipo = "invalido", Erro = ex.Message }; }
            var e = Em(nome);
            StatusExecucao? exec;
            Ultimo? u;
            lock (trava)
            {
                // entre um processo e outro de uma operação (build, compilação + subida) só a reserva está lá
                exec = e != null ? new StatusExecucao { Tipo = e.Tipo, Pid = e.Child.Id, Desde = e.Inicio, Pronto = e.Pronto,
                        Falha = e.LinhaFalha != null, LinhaFalha = e.LinhaFalha, Motivo = e.MotivoParada }
                    : reservas.GetValueOrDefault(nome) is { } rs ? new StatusExecucao { Tipo = rs.Tipo, Desde = rs.Inicio }
                    : reinicios.GetValueOrDefault(nome) is { } ri ? new StatusExecucao { Tipo = TipoExecucao.Reinicio, Desde = ri.Inicio }
                    : null;
                u = ultimos.GetValueOrDefault(nome);
            }
            var d = await p.Info.Estrategia.Status(p, new ContextoStatus
            {
                Nome = nome, Acoplada = e, Exec = exec, Arvore = arvore, Tomcats = tomcats,
            }).ConfigureAwait(false);
            MedirMemoria(exec ?? d.Externo, arvore);
            return new StatusPerfil
            {
                Nome = nome, Tipo = p.Info.Familia, Info = p.Info, Base = p.Base,
                Porta = d.Porta, PortaDebug = d.PortaDebug, Url = d.Url, MainClass = d.MainClass, Pacote = d.Pacote,
                Script = d.Script, Comando = d.Comando, Pasta = d.Pasta,
                EmUso = d.EmUso, Execucao = exec ?? d.Externo, Ultimo = u, Servido = Servido.Ler(p), Artefatos = d.Artefatos,
            };
        })).ConfigureAwait(false);
        return itens.ToList();
    }

    /// <summary>
    /// Avalia se já há <see cref="Ajustes.AvisoPerfisNoAr"/> ou mais perfis ativos (excluindo <paramref name="nomeAlvo"/>,
    /// builds e perfis em parada). Usa captura única de árvore de processos e JVMs Tomcat, sem sondas TCP.
    /// </summary>
    public string? AvaliarAvisoMuitosPerfis(string nomeAlvo)
    {
        if (Ajustes.AvisoPerfisNoAr is not int limite) return null;
        var ativos = new List<string>();
        var vistos = new HashSet<string>(StringComparer.Ordinal) { nomeAlvo };
        lock (trava)
        {
            foreach (var (nome, exec) in estado)
            {
                if (!vistos.Add(nome)) continue;
                if (exec.Tipo == TipoExecucao.Build || exec.Parando) continue;
                try
                {
                    if (!exec.Child.HasExited) ativos.Add(nome);
                }
                catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* processo saiu durante a checagem */ }
            }
            foreach (var (nome, res) in reservas)
            {
                if (res.Cancelado || res.Tipo is TipoExecucao.Build or TipoExecucao.Renomear or TipoExecucao.Remover) continue;
                if (vistos.Add(nome)) ativos.Add(nome);
            }
            foreach (var (nome, ri) in reinicios)
            {
                if (!ri.Cancelado && vistos.Add(nome)) ativos.Add(nome);
            }
        }
        var cfg = Config.Ler();
        var arvore = new Lazy<ArvoreProcessos?>(ArvoreProcessos.Capturar);
        var tomcats = new Lazy<IReadOnlyList<So.ProcessoTomcat>>(So.ListarProcessosTomcat);
        foreach (var nome in Config.NomesPerfis(cfg))
        {
            if (!vistos.Add(nome)) continue;
            Perfil? p;
            try { p = Config.LerPerfilOuNulo(cfg, nome); }
            catch (Exception ex) when (ex is ErroRunner or JsonException || So.FalhaDeProcesso(ex)) { continue; }
            if (p == null) continue;
            try
            {
                if (PidArquivo.ResolverPrincipal(p, arvore.Value, p.EhTomcat ? tomcats.Value : null) != null)
                    ativos.Add(nome);
            }
            catch (Exception ex) when (ex is ErroRunner or JsonException || So.FalhaDeProcesso(ex)) { /* processo saiu ou pid inválido */ }
        }
        if (ativos.Count < limite) return null;
        var lista = string.Join(", ", ativos.Take(5)) + (ativos.Count > 5 ? "…" : "");
        return $"já há {ativos.Count} {(ativos.Count == 1 ? "perfil" : "perfis")} no ar (limite {limite}): {lista}";
    }

    internal string? EmitirAvisoMuitosPerfis(string nome)
    {
        if (Ajustes.AvisoPerfisNoAr == null)
        {
            var bruto = Env.Txt("AVISO_PERFIS_NO_AR");
            string? invalidoParaLogar = null;
            lock (trava)
            {
                if (bruto == null) ultimoAvisoLimiteInvalido = null;
                else if (ultimoAvisoLimiteInvalido != bruto)
                {
                    ultimoAvisoLimiteInvalido = bruto;
                    invalidoParaLogar = bruto;
                }
            }
            if (invalidoParaLogar != null)
                Log(nome, $"[pit] AVISO AVISO_PERFIS_NO_AR inválido no .env ('{invalidoParaLogar}'): informe um número inteiro maior que zero ou deixe vazio para desligar");
            return null;
        }
        lock (trava) ultimoAvisoLimiteInvalido = null;
        try
        {
            var aviso = AvaliarAvisoMuitosPerfis(nome);
            if (aviso != null) Log(nome, "[pit] AVISO " + aviso);
            return aviso;
        }
        catch (Exception ex) when (ex is ErroRunner or JsonException || So.FalhaDeProcesso(ex))
        {
            Log(nome, "[pit] AVISO não foi possível avaliar limite de perfis no ar: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Ação de perfil, igual para a tela (POST /api/p/&lt;perfil&gt;/&lt;ação&gt;) e para a tray. Erro vai também para o log
    /// do perfil como "[pit] ERRO". start/debug de app Java e build voltam na hora e seguem em segundo plano.
    /// </summary>
    public async Task<ResultadoAcao> Acao(string nome, string acao)
    {
        try
        {
            var def = CatalogoAcoes.Obter(acao) ?? throw new ErroRunner("ação desconhecida: " + acao);
            // durante a saída um start/build novo seria morto logo em seguida
            if (Saindo && !def.DuranteSaida) throw new ErroRunner("runner encerrando");
            switch (def.Id)
            {
                case AcaoPerfil.Start:
                case AcaoPerfil.Debug:
                    await Iniciar(nome, def.Id == AcaoPerfil.Debug).ConfigureAwait(false);
                    return new ResultadoAcao { Aviso = EmitirAvisoMuitosPerfis(nome) };
                case AcaoPerfil.Stop:
                    await Parar(nome).ConfigureAwait(false);
                    break;
                case AcaoPerfil.Reiniciar:
                    ReservarReinicio(nome);
                    return new ResultadoAcao { Aviso = EmitirAvisoMuitosPerfis(nome) };
                case AcaoPerfil.Build:
                    // validação e reserva na hora (erro = 400 na tela, balão na tray); o build segue em segundo plano
                    var reserva = await ReservarBuild(nome).ConfigureAwait(false);
                    _ = RodarBuild(nome, reserva, false).ContinueWith(t => Log(nome, "[pit] ERRO " + t.Exception!.InnerException?.Message),
                        TaskContinuationOptions.OnlyOnFaulted);
                    break;
                case AcaoPerfil.Sync:
                    return new ResultadoAcao { Copiados = Sync(nome) };
                case AcaoPerfil.Preparar:
                    var pp = Config.LerPerfil(Config.Ler(), nome);
                    if (!pp.Info.Aceita(AcaoPerfil.Preparar)) throw new ErroRunner("perfil Comando não tem ação Preparar");
                    return new ResultadoAcao { Publicado = pp.Info.Estrategia.Preparar(pp) };
                case AcaoPerfil.Limpar:
                    Logs.Limpar(nome);
                    break;
                case AcaoPerfil.Abrir:
                    var url = Config.LerPerfil(Config.Ler(), nome).Url
                              ?? throw new ErroRunner("perfil sem URL (aplicação Java abre a própria janela)");
                    Proc.AbrirUrl(url);
                    break;
                case AcaoPerfil.Terminal:
                    var pt = Config.LerPerfil(Config.Ler(), nome);
                    if (!pt.Info.TemTerminal) throw new ErroRunner("Abrir terminal se aplica ao perfil Comando");
                    ComandoApp.AbrirTerminal(pt);
                    break;
                default:
                    throw new ErroRunner("ação desconhecida: " + acao);
            }
            return new ResultadoAcao();
        }
        catch (Exception ex)
        {
            Log(nome, "[pit] ERRO " + ex.Message);
            throw;
        }
    }

    // ---------------------------------------------------------------- renomear

    /// <summary>
    /// Renomeia um perfil parado: chave do perfis.json, pasta própria (base do Tomcat ou cache do app Java/npm),
    /// log e último resultado. No ar (por esta tela ou pelo pit.pid) é recusado: o processo usa a pasta do nome
    /// velho. Pasta que não dá para mover (arquivo aberto) fica onde está; a próxima subida cria a nova.
    /// </summary>
    public ResultadoAcao Renomear(string nome, string novo, string? versao = null)
    {
        novo = novo.Trim();
        if (!Config.NomeValido(novo)) throw new ErroRunner("nome inválido: use até 64 letras/números e - . _, sem ponto no início/fim");
        if (novo == nome) return new ResultadoAcao();
        var p = Config.LerPerfilOuNulo(Config.Ler(), nome);   // perfil de tipo inválido também pode ser renomeado
        var res = Reservar(nome, TipoExecucao.Renomear, "pare o " + nome + " antes de renomear");
        try
        {
            if (p != null && PidArquivo.ResolverPrincipal(p) is { } r)
                throw new ErroRunner("pare o " + nome + " antes de renomear (rodando fora desta tela, pid " + r.Pid + ")");
            if (string.IsNullOrWhiteSpace(versao))
                throw new ErroRunner("renomear exige a versão atual de perfis.json; recarregue a configuração");
            Config.Renomear(nome, novo, versao);
            var q = Config.LerPerfilOuNulo(Config.Ler(), novo);
            foreach (var (de, para) in p == null || q == null ? [] : new[] { (p.Base, q.Base), (p.Cache, q.Cache) }.Distinct())
            {
                if (de == "" || de == para || !Directory.Exists(de)) continue;
                if (Directory.Exists(para)) { Log(nome, "[pit] renomear: " + para + " já existe, " + de + " ficou onde estava"); continue; }
                try { Directory.Move(de, para); }
                catch (Exception ex) { Log(nome, "[pit] renomear: não movi " + de + " (" + ex.Message + ")"); }
            }
            lock (trava)
                if (ultimos.Remove(nome, out var u)) ultimos[novo] = u;
            Log(nome, "[pit] perfil renomeado: " + nome + " -> " + novo);
            Logs.Renomear(nome, novo);
            return new ResultadoAcao();
        }
        finally { Liberar(nome, res); }
    }

    /// <summary>
    /// Resolve o diretório da base do perfil garantindo confinamento estrito como subpasta direta de
    /// <paramref name="dirBases"/>, impedindo path traversal ou remoção fora do diretório de bases.
    /// </summary>
    public static string ResolverPastaBaseSegura(string dirBases, string nome)
    {
        if (!Config.NomeValido(nome))
            throw new ErroRunner("nome de perfil inválido para apagar a pasta da base: " + nome);
        if (string.IsNullOrWhiteSpace(dirBases))
            throw new ErroRunner("diretório de bases inválido");
        var cmp = So.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var basesNorm = Path.GetFullPath(dirBases).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var raizNorm = Path.GetFullPath(Raiz.Dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var raizFs = Path.GetPathRoot(basesNorm)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (basesNorm.Length == 0 || string.Equals(basesNorm, raizFs, cmp))
            throw new ErroRunner("diretório de bases inválido: " + dirBases);
        var pasta = Path.GetFullPath(Path.Combine(basesNorm, nome)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefixo = basesNorm + Path.DirectorySeparatorChar;
        if (!pasta.StartsWith(prefixo, cmp) || string.Equals(pasta, basesNorm, cmp) || string.Equals(pasta, raizNorm, cmp))
            throw new ErroRunner("caminho da base fora do diretório permitido: " + pasta);
        var pai = Path.GetDirectoryName(pasta)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(pai, basesNorm, cmp))
            throw new ErroRunner("caminho da base deve ser subpasta direta do diretório de bases: " + pasta);
        return pasta;
    }

    /// <summary>
    /// Remove o registro de um perfil. Por padrão preserva pastas no disco; quando <paramref name="apagarBase"/>
    /// é true, remove também a pasta física do perfil estritamente confinada a bases/&lt;perfil&gt;.
    /// Recusa execução/reserva/reinício local e processo externo com ownership confirmado; porta ocupada
    /// isoladamente não é ownership.
    /// </summary>
    public ResultadoAcao Remover(string nome, string? versao = null, bool apagarBase = false)
    {
        var cfg = Config.Ler();
        if ((cfg["perfis"] as System.Text.Json.Nodes.JsonObject)?[nome] == null) throw new ErroRunner("perfil não existe: " + nome);
        var p = Config.LerPerfilOuNulo(cfg, nome);   // perfil de tipo inválido também pode ser removido
        var res = Reservar(nome, TipoExecucao.Remover, "pare o " + nome + " antes de removê-lo");
        try
        {
            if (p != null && PidArquivo.ResolverPrincipal(p) is { } r)
                throw new ErroRunner("pare o " + nome + " antes de removê-lo (rodando fora desta tela, pid " + r.Pid + ")");

            string? pastaBase = null;
            if (apagarBase)
            {
                var dirBases = JsonAux.Txt(cfg, "basesDir") ?? Config.BasesPadrao;
                pastaBase = ResolverPastaBaseSegura(dirBases, nome);
                if (Directory.Exists(pastaBase) && (File.GetAttributes(pastaBase) & FileAttributes.ReparsePoint) != 0)
                    throw new ErroRunner("não é permitido apagar a pasta da base quando ela é um link simbólico: " + pastaBase);
            }

            Config.Remover(nome, versao ?? throw new ErroRunner("remover exige a versão atual de perfis.json; recarregue a configuração"));
            lock (trava) ultimos.Remove(nome);
            Logs.Limpar(nome);
            if (p != null) Servido.Limpar(p);

            string? baseApagada = null;
            if (apagarBase && pastaBase != null && Directory.Exists(pastaBase))
            {
                try
                {
                    Directory.Delete(pastaBase, recursive: true);
                    baseApagada = pastaBase;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new ErroRunner("perfil '" + nome + "' removido da configuração, mas não foi possível apagar a pasta da base (" + pastaBase + "): " + ex.Message);
                }
            }
            return new ResultadoAcao { BaseApagada = baseApagada };
        }
        finally { Liberar(nome, res); }
    }

    // ---------------------------------------------------------------- saída do runner

    /// <summary>Marca a saída (recusa start/build novos). false = já estava saindo.</summary>
    public bool IniciarSaida()
    {
        lock (trava)
        {
            if (saindo) return false;
            saindo = true;
            return true;
        }
    }

    /// <summary>Stop gracioso de cada perfil indicado (Parar() já mata após STOP_TIMEOUT_SEG).</summary>
    public Task PararTodos(IEnumerable<string> nomes) => Task.WhenAll(nomes.Distinct().Select(async n =>
    {
        try { await Parar(n).ConfigureAwait(false); }
        catch (Exception ex) { Log(n, "[pit] ERRO " + ex.Message); }
    }));

    /// <summary>Stop gracioso dos perfis com execução nesta instância.</summary>
    public Task PararTodos() => PararTodos(EmExecucao());

    /// <summary>Derruba na hora a árvore de tudo que o runner subiu (o Job Object cobre o que escapar).</summary>
    public void MatarTodos()
    {
        Execucao[] todos;
        Reserva[] reservasAtivas;
        lock (trava)
        {
            todos = estado.Values.ToArray();
            reservasAtivas = reservas.Values.Concat(reinicios.Values).ToArray();
            foreach (var r in reservasAtivas) r.Cancelado = true;   // o próximo passo de build/subida não começa
        }
        foreach (var r in reservasAtivas) CancelarReserva(r);
        foreach (var e in todos)
        {
            CancelarAposPronto(e);
            encerrarProcesso(e.Child.Id, true);
        }
    }
}
