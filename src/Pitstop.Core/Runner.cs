using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>Processo do runner em andamento para um perfil (Tomcat, app Java, npm, debug ou build).</summary>
public sealed class Execucao
{
    public required Process Child { get; init; }
    public required string Tipo { get; init; }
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
}

/// <summary>Resultado da última execução encerrada (status/tray: balão de pronto, caiu, build ok/falhou).</summary>
public sealed class Ultimo
{
    public string Tipo { get; init; } = "";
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
    public string Tipo { get; init; } = "";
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
    public List<StatusArtefato> Artefatos { get; init; } = [];
}

public sealed class ResultadoAcao
{
    public bool Ok { get; init; } = true;
    public int? Copiados { get; init; }
    public List<Publicado>? Publicado { get; init; }
    public string? BaseApagada { get; init; }
}

/// <summary>
/// Regras do runner: subir, parar, depurar, buildar e sincronizar perfis. Usado pela API HTTP (tela), pela tray
/// (direto, no mesmo processo) e pela linha de comando.
/// </summary>
public sealed class Runner
{
    public LogHub Logs { get; } = new();
    static readonly HttpClient ClienteProntidao = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(2) };

    readonly object trava = new();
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
    Task? autoParadaMonitor;
    bool saindo;

    public Runner(Action<int, bool>? encerrar = null, int? stopTimeoutSeg = null)
    {
        encerrarProcesso = encerrar ?? So.Encerrar;
        this.stopTimeoutSeg = stopTimeoutSeg;
    }

    int TimeoutParadaSeg => stopTimeoutSeg ?? Config.StopTimeout;

    public bool Saindo { get { lock (trava) return saindo; } }

    void Log(string nome, string texto)
    {
        Logs.Log(nome, texto);
        LogArquivoComando? arquivo;
        lock (trava) arquivosLogComando.TryGetValue(nome, out arquivo);
        arquivo?.Escrever(texto);
    }

    void MarcarPronto(string nome, Execucao reg)
    {
        string? abrir = null;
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
        }
        if (abrir != null) Proc.AbrirUrl(abrir);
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
                long proximo = Agora.Ms + 500;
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
                var espera = Math.Clamp(proximo - Agora.Ms, 50, 500);
                await Task.Delay((int)espera, autoParadaCancelamento.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (autoParadaCancelamento.IsCancellationRequested) { }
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
                    exec.ProximaTentativaAutoParada = Agora.Ms + Math.Min(30000L, 1000L << Math.Min(exec.FalhasAutoParada, 5));
                }
            }
            if (primeira) Log(nome, "[pit] ERRO auto-parada (nova tentativa com recuo): " + ex.Message);
        }
    }

    Execucao? Em(string nome)
    {
        lock (trava) return estado.GetValueOrDefault(nome);
    }

    void GravarUltimo(string nome, Ultimo u)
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
    Reserva Reservar(string nome, string tipo, string? emExecucao = null, Func<Execucao, string>? erroEmExecucao = null, bool permitirEmExecucao = false)
    {
        lock (trava)
        {
            if (estado.GetValueOrDefault(nome) is { } e && (!permitirEmExecucao || e.Tipo == "build"))
                throw new ErroRunner(erroEmExecucao?.Invoke(e) ?? emExecucao ?? nome + " já está em execução (" + e.Tipo + ")");
            if (reservas.GetValueOrDefault(nome) is { } r) throw new ErroRunner(nome + " já está ocupado (" + r.Tipo + " em andamento)");
            if (reinicios.ContainsKey(nome)) throw new ErroRunner(nome + " está reiniciando");
            var nova = new Reserva { Tipo = tipo };
            reservas[nome] = nova;
            return nova;
        }
    }

    void Liberar(string nome, Reserva r)
    {
        lock (trava)
            if (reservas.GetValueOrDefault(nome) == r) reservas.Remove(nome);
    }

    /// <summary>Stop pedido entre um processo e outro: o próximo passo não começa.</summary>
    static void ChecarCancelado(Reserva? r, string mensagem = "cancelado")
    {
        if (r?.Cancelado == true) throw new ErroRunner(mensagem) { Cancelado = true };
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

    void Encaminhar(string nome, Process child, Func<string, bool>? filtro)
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
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
            if (!avisou && Agora.Ms - inicio > 30000)
            {
                avisou = true;
                Log(nome, "[pit] AVISO Tomcat iniciado, aguardando aplicação em " + url);
            }
            await Task.Delay(1000).ConfigureAwait(false);
        }
    }

    /// <summary>Registra a execução do perfil, encaminha a saída e devolve o código de saída quando terminar.</summary>
    Task<int> Acoplar(string nome, Execucao reg, bool filtrar = true)
    {
        var child = reg.Child;
        lock (trava) estado[nome] = reg;
        Encaminhar(nome, child, reg.Tipo == "build" ? (filtrar ? LinhaBuild : LinhaNaoVazia) : null);
        // sem critério explícito: apps existentes ficam prontos após 3 s; Comando fica pronto ao iniciar.
        if (reg.Tipo != "build" && reg.ProntoRe == null && reg.PortaPronto == null)
        {
            if (reg.Tipo == "comando") MarcarPronto(nome, reg);
            else _ = Task.Delay(3000).ContinueWith(_ => { if (PodeMarcarProntoPorTempo(reg)) MarcarPronto(nome, reg); });
        }
        return Task.Run(async () =>
        {
            await child.WaitForExitAsync().ConfigureAwait(false);
            var code = child.ExitCode;
            if (reg.Tipo == "comando" && code != 0 && reg.LinhaAtual is int ln &&
                reg.LinhasComando?.TryGetValue(ln, out var comandoFalhou) == true)
                Log(nome, "[pit] falha na linha " + ln + ": " + comandoFalhou + " (código " + code + ")");
            Log(nome, "[pit] " + reg.Tipo + " terminou (código " + code + ")");

            // Comando sempre volta ao estado Parado; o resultado fica em Ultimo. Nos tipos antigos, saída inesperada continua sendo queda.
            var comando = reg.Tipo == "comando";
            LogArquivoComando? arquivo = null;
            lock (trava)
            {
                var normal = reg.Parando || (reg.SaidaZeroNormal && code == 0);
                var motivo = reg.MotivoParada ?? (comando ? (code == 0 ? "sucesso" : "falha") : null);
                if (reg.Tipo != "build")
                    ultimos[nome] = new Ultimo
                    {
                        Tipo = reg.Tipo,
                        Ok = comando ? code == 0 && motivo == "sucesso" : normal,
                        Codigo = code,
                        Cancelado = motivo == "usuario" ? true : null,
                        Motivo = motivo,
                        Falha = reg.LinhaFalha != null,
                        LinhaFalha = reg.LinhaFalha,
                        Parado = comando ? true : normal,
                        Fim = Agora.Ms,
                        Duracao = Agora.Ms - reg.Inicio,
                    };
                if (estado.GetValueOrDefault(nome)?.Child == child) estado.Remove(nome);
                if (comando && arquivosLogComando.Remove(nome, out var arq)) arquivo = arq;
            }
            reg.SyncWatcher?.Dispose();
            arquivo?.Dispose();
            if (reg.ScriptTemporario != null) ComandoApp.ApagarScript(reg.ScriptTemporario);
            return code;
        });
    }

    // ---------------------------------------------------------------- comando genérico

    async Task IniciarComando(string nome, Perfil p, bool debug)
    {
        if (debug) throw new ErroRunner("perfil Comando não tem modo Depurar");
        var res = Reservar(nome, "comando");
        ComandoApp.Preparado? preparado = null;
        LogArquivoComando? arquivo = null;
        try
        {
            ComandoApp.Validar(p);
            if (PidArquivo.ResolverPrincipal(p) is { } existente)
                throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + existente.Pid + ")");

            var portaOcupada = p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
            Directory.CreateDirectory(p.Cache);
            arquivo = LogArquivoComando.Abrir(p);
            lock (trava) arquivosLogComando[nome] = arquivo;

            var marcador = Guid.NewGuid().ToString("N");
            preparado = ComandoApp.Preparar(p, redirecionar: true, marcador);
            var linhas = ComandoApp.Linhas(p.Comando).ToDictionary(x => x.Numero, x => x.Texto);
            Log(nome, "[pit] comando | pasta " + p.Pasta + " | shell " + (p.ShellComando == "" ? "auto" : p.ShellComando));
            if (portaOcupada)
                Log(nome, "[pit] AVISO porta " + p.Porta + " já estava em uso antes desta execução; ela não confirmará prontidão até ficar livre e abrir de novo");

            ChecarCancelado(res, "subida cancelada");
            var child = Proc.Disparar(preparado.Info);
            PidArquivo.Gravar(p, child);
            var reg = new Execucao
            {
                Child = child,
                Tipo = "comando",
                SaidaZeroNormal = true,
                MarcadorComando = marcador,
                LinhasComando = linhas,
                ScriptTemporario = preparado.Script,
                ProntoRe = p.ProntoLog != ""
                    ? new Regex(Regex.Escape(p.ProntoLog), RegexOptions.None, TimeSpan.FromMilliseconds(200))
                    : null,
                FalhaLog = p.FalhaLog,
                AutoPararAposSeg = p.AutoPararAposSeg,
                PortaPronto = p.ProntoLog == "" && p.Porta > 0 ? p.Porta : null,
                PortaOcupadaAntes = portaOcupada,
                AbrirUrlAoPronto = p.AbrirNavegadorPronto ? p.Url : null,
            };
            _ = Acoplar(nome, reg);

            if (reg.PortaPronto is int porta)
                _ = ObservarPortaComando(nome, reg, porta);
            if (reg.ProntoRe != null || reg.PortaPronto != null)
                _ = AvisarProntidaoDemorada(nome, reg);
            if (p.TimeoutExecucaoSeg is int timeout)
                _ = AplicarTimeoutComando(nome, reg, timeout);

            preparado = null; // o Acoplar remove o script no término
            arquivo = null;   // o Acoplar fecha e rotaciona o arquivo
        }
        catch
        {
            if (preparado != null) ComandoApp.ApagarScript(preparado.Script);
            if (arquivo != null)
            {
                lock (trava) arquivosLogComando.Remove(nome);
                arquivo.Dispose();
            }
            throw;
        }
        finally { Liberar(nome, res); }
    }

    async Task ObservarPortaComando(string nome, Execucao reg, int porta)
    {
        var viuLivre = !reg.PortaOcupadaAntes;
        while (Em(nome) == reg)
        {
            var ocupada = await Proc.PortaOcupada(porta).ConfigureAwait(false);
            if (!ocupada) viuLivre = true;
            else if (viuLivre)
            {
                MarcarPronto(nome, reg);
                return;
            }
            await Task.Delay(300).ConfigureAwait(false);
        }
    }

    async Task AvisarProntidaoDemorada(string nome, Execucao reg)
    {
        await Task.Delay(TimeSpan.FromSeconds(ComandoApp.ProntoTimeoutSeg)).ConfigureAwait(false);
        if (Em(nome) == reg && reg.Pronto == null)
            Log(nome, "[pit] AVISO ainda não foi possível confirmar que o serviço está pronto; o processo continua rodando");
    }

    async Task AplicarTimeoutComando(string nome, Execucao reg, int segundos)
    {
        await Task.Delay(TimeSpan.FromSeconds(segundos)).ConfigureAwait(false);
        lock (trava)
        {
            if (estado.GetValueOrDefault(nome) != reg || reg.Parando || reg.MotivoParada != null) return;
            reg.MotivoParada = "timeout";
            reg.Parando = true;
        }
        Log(nome, "[pit] tempo limite de execução atingido (" + segundos + "s); encerrando...");
        await EncerrarComando(nome, reg.Child.Id, () => Em(nome) == reg).ConfigureAwait(false);
    }

    async Task EncerrarComando(string nome, int pid, Func<bool> vivo)
    {
        encerrarProcesso(pid, false);
        var fim = Agora.Ms + ComandoApp.StopTimeoutSeg * 1000L;
        while (vivo() && Agora.Ms < fim) await Task.Delay(200).ConfigureAwait(false);
        if (!vivo()) return;
        Log(nome, "[pit] não encerrou em " + ComandoApp.StopTimeoutSeg + "s; forçando a árvore do processo " + pid);
        encerrarProcesso(pid, true);
        fim = Agora.Ms + ComandoApp.StopTimeoutSeg * 1000L;
        while (vivo() && Agora.Ms < fim) await Task.Delay(50).ConfigureAwait(false);
        if (vivo()) Log(nome, "[pit] pid " + pid + " ainda vivo após encerramento forçado");
    }

    async Task PararComando(string nome, Perfil p, Execucao? e)
    {
        var ativos = PidArquivo.ResolverAtivos(p);
        int pid;
        if (e != null)
        {
            lock (trava)
            {
                e.Parando = true;
                e.MotivoParada ??= "usuario";
            }
            pid = e.Child.Id;
        }
        else
        {
            if (ativos.Count == 0)
            {
                Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo)");
                return;
            }
            pid = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid;
        }
        Log(nome, "[pit] parando comando (árvore do pid " + pid + ")...");
        bool Vivo() => (e != null && Em(nome) == e) || PidArquivo.ResolverAtivos(p).Count > 0;
        await EncerrarComando(nome, pid, Vivo).ConfigureAwait(false);
        var restantes = PidArquivo.ResolverAtivos(p);
        if (restantes.Count > 0)
        {
            foreach (var r in restantes) encerrarProcesso(r.Pid, true);
            var fim = Agora.Ms + 3000L;
            while (PidArquivo.ResolverAtivos(p).Count > 0 && Agora.Ms < fim) await Task.Delay(100).ConfigureAwait(false);
            restantes = PidArquivo.ResolverAtivos(p);
        }
        if (restantes.Count == 0 && (e == null || Em(nome) != e)) PidArquivo.Limpar(p);
    }

    public Process LancarComandoConsole(Perfil p, out string script)
    {
        ComandoApp.Validar(p);
        var preparado = ComandoApp.Preparar(p, redirecionar: false, "");
        script = preparado.Script;
        var child = Proc.Disparar(preparado.Info);
        PidArquivo.Gravar(p, child);
        return child;
    }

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
            if (!p.EhComando || !p.AutoIniciar) continue;
            try { await Iniciar(nome, false).ConfigureAwait(false); }
            catch (Exception ex) { Log(nome, "[pit] ERRO início automático: " + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- Tomcat

    public async Task Iniciar(string nome, bool debug, bool semCompilar = false)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        if (p.EhComando) { await IniciarComando(nome, p, debug).ConfigureAwait(false); return; }
        if (p.EhJava) { await IniciarJava(nome, p, debug, semCompilar).ConfigureAwait(false); return; }
        if (p.EhNpm) { await IniciarNpm(nome, p, debug).ConfigureAwait(false); return; }
        var res = Reservar(nome, debug ? "debug" : "tomcat");
        var segundoPlano = false;
        try
        {
            await ChecarLivre(p, debug).ConfigureAwait(false);
            if (p.EhWar && p.Artefatos.Any(a => !Pacote.Extraido(a.Extracao)))
            {
                // war ainda não extraído (primeira subida, versão nova): leva de segundos a minutos, segue em segundo
                // plano como a compilação do app Java. Stop no meio cancela entre um arquivo e outro
                ValidarWar(p);
                segundoPlano = true;
                var t0 = Agora.Ms;
                _ = Task.Run(() =>
                {
                    try
                    {
                        PrepararWar(nome, p, false, res);
                        SubirTomcat(nome, p, debug, res);
                    }
                    catch (Exception ex)
                    {
                        var cancelado = ex is ErroRunner { Cancelado: true };
                        GravarUltimo(nome, new Ultimo
                        {
                            Tipo = "build", Ok = false, Cancelado = cancelado, Erro = ex.Message, Fim = Agora.Ms, Duracao = Agora.Ms - t0,
                        });
                        Log(nome, "[pit] " + (cancelado ? "subida cancelada" : "ERRO " + ex.Message));
                    }
                    finally { Liberar(nome, res); }
                });
                return;
            }
            // Projeto Maven: Iniciar verifica a validade do último build e só executa Maven quando necessário.
            // O fluxo é assíncrono para a interface continuar responsiva durante o package.
            if (!p.EhWar && p.PrepararAoIniciar && !semCompilar && p.Artefatos.Count > 0)
            {
                Maven.Validar(p);
                segundoPlano = true;
                var inicio = Agora.Ms;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        Log(nome, "[pit] verificando alterações e artefatos do projeto...");
                        if (!PreparacaoTomcat.Atualizado(p))
                        {
                            Log(nome, "[pit] preparando Maven (build completo configurado, com tarefas especiais)...");
                            PreparacaoTomcat.Invalidar(p);
                            await BuildArtefatos(nome, res, false).ConfigureAwait(false);
                            ChecarCancelado(res, "subida cancelada após Maven");
                            try { PreparacaoTomcat.Registrar(p); }
                            catch (Exception ex) { Log(nome, "[pit] AVISO cache do build não gravado: " + ex.Message); }
                        }
                        else Log(nome, "[pit] fontes e artefatos sem alterações; pulando Maven");
                        ChecarCancelado(res, "subida cancelada");
                        Log(nome, "[pit] preparação concluída em " + Agora.Duracao(Agora.Ms - inicio));
                        SubirTomcat(nome, p, debug, res);
                    }
                    catch (Exception ex)
                    {
                        var cancelado = ex is ErroRunner { Cancelado: true };
                        GravarUltimo(nome, new Ultimo
                        {
                            Tipo = "build", Ok = false, Cancelado = cancelado, Erro = ex.Message,
                            Fim = Agora.Ms, Duracao = Agora.Ms - inicio,
                        });
                        Log(nome, "[pit] " + (cancelado ? "subida cancelada" : "ERRO preparação: " + ex.Message));
                    }
                    finally { Liberar(nome, res); }
                });
                return;
            }
            SubirTomcat(nome, p, debug, res);
        }
        finally { if (!segundoPlano) Liberar(nome, res); }   // com o processo acoplado, estado[] passa a cobrir o perfil
    }

    void SubirTomcat(string nome, Perfil p, bool debug, Reserva res)
    {
        var prontidao = Tomcat.ValidarProntoUrl(p);
        var pub = Tomcat.PrepararBase(p);
        Log(nome, "[pit] base " + p.Base);
        foreach (var x in pub) Log(nome, "[pit] " + x.Contexto + " -> " + x.DocBase + " [" + x.Modo + "]");
        Log(nome, "[pit] http " + p.Porta + " | shutdown " + p.PortaShutdown + (debug ? " | debug " + p.PortaDebug : "") +
                  (p.PortaJmx is int pj ? " | jmx " + pj : "") + (p.PortaAjp is int pa ? " | ajp " + pa : ""));
        ChecarCancelado(res, "subida cancelada");
        var child = Tomcat.Catalina(p, debug ? "jpda run" : "run", debug, redirecionar: true);
        PidArquivo.Gravar(p, child);
        var reg = new Execucao
        {
            Child = child, Tipo = debug ? "debug" : "tomcat", Debug = debug, ProntoRe = new Regex("Server startup in"),
            FalhaLog = p.FalhaLog,
            AutoPararAposSeg = p.AutoPararAposSeg,
            ProntidaoHttp = prontidao,
        };
        _ = Acoplar(nome, reg);
        if (!p.EhWar && p.SyncAutomatico)
        {
            try
            {
                reg.SyncWatcher = new ObservadorSync(p, () =>
                {
                    if (Em(nome) != reg) return;
                    try { Sync(nome); }
                    catch (Exception ex) { Log(nome, "[pit] ERRO sync automático: " + ex.Message); }
                });
                Log(nome, "[pit] sync automático ativo (alterações de recursos e classes compiladas)");
            }
            catch (Exception ex) { Log(nome, "[pit] AVISO sync automático indisponível: " + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- pacotes prontos (tipos "war" e "zip")

    public static void ValidarWar(Perfil p)
    {
        if (p.Artefatos.Count == 0) throw new ErroRunner("perfil " + p.Nome + ": nenhum war marcado (aba Pacotes)");
        foreach (var a in p.Artefatos)
            if (a.War == "" || !File.Exists(a.War)) throw new ErroRunner("perfil " + p.Nome + ": war não encontrado: " + a.War);
    }

    /// <summary>Extrai os wars que faltam (ou todos, com <paramref name="forcar"/>: o Build do perfil "war").</summary>
    public void PrepararWar(string nome, Perfil p, bool forcar, Reserva? res)
    {
        ValidarWar(p);
        foreach (var a in p.Artefatos)
        {
            ChecarCancelado(res, "extração cancelada antes de " + a.Contexto);
            if (!Pacote.Extrair(a.War!, a.Extracao, l => Log(nome, l), () => res?.Cancelado == true, forcar))
                Log(nome, "[pit] " + a.Contexto + ": war já extraído em " + a.Extracao);
        }
    }

    /// <summary>
    /// Pacote do perfil "zip": extrai o zip (se preciso), acha o jar e a pasta de trabalho e copia a conf sem
    /// sobrescrever (o app pode gravar nela). Pacote .jar roda de onde está. Devolve (jar, pasta de trabalho).
    /// </summary>
    public (string Jar, string Trabalho) PrepararZip(string nome, Perfil p, bool forcar, Reserva? res)
    {
        string raiz, jar;
        if (p.Extracao == "")
        {
            jar = p.Pacote;
            raiz = Path.GetDirectoryName(jar)!;
            if (forcar) Log(nome, "[pit] pacote é um .jar: nada para extrair");
        }
        else
        {
            if (!Pacote.Extrair(p.Pacote, p.Extracao, l => Log(nome, l), () => res?.Cancelado == true, forcar))
                Log(nome, "[pit] pacote já extraído em " + p.Extracao);
            raiz = p.Extracao;
            jar = p.Jar != "" ? Path.GetFullPath(Path.Combine(raiz, p.Jar))
                : Pacote.JarPrincipal(raiz) ?? throw new ErroRunner("nenhum jar com Main-Class no pacote (fora de lib\\): informe o jar na aba Pacote");
        }
        if (!File.Exists(jar)) throw new ErroRunner("jar não encontrado: " + jar);
        var trabalho = p.Trabalho != "" ? Path.GetFullPath(Path.Combine(raiz, p.Trabalho)) : Path.GetDirectoryName(jar)!;
        if (!Directory.Exists(trabalho)) throw new ErroRunner("pasta de trabalho não existe: " + trabalho);
        if (p.ConfApp != "")
        {
            var destino = Path.GetFullPath(Path.Combine(trabalho, p.ConfDestino));
            var n = Tomcat.CopiarSemSobrescrever(p.ConfApp, destino);
            Log(nome, "[pit] conf " + p.ConfApp + " -> " + destino + ": " + (n > 0 ? n + " arquivo(s) novo(s)" : "já estava lá (não sobrescreve)"));
        }
        return (jar, trabalho);
    }

    /// <summary>
    /// Portas do perfil livres (connect em 127.0.0.1: pega IntelliJ ou outro perfil no ar) e, no app Java e no npm,
    /// nenhum processo do pit.pid vivo. A mesma checagem vale para a tela, a tray e o pit up.
    /// </summary>
    public static async Task ChecarLivre(Perfil p, bool debug)
    {
        if (p.EhComando)
        {
            if (debug) throw new ErroRunner("perfil Comando não tem modo Depurar");
            if (PidArquivo.ResolverPrincipal(p) is { } rc)
                throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + rc.Pid + ")");
            return;
        }
        if (!p.EhJava && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false)) throw new ErroRunner("porta " + p.Porta + " em uso (IntelliJ ou outro perfil no ar?)");
        if (debug && await Proc.PortaOcupada(p.PortaDebug).ConfigureAwait(false)) throw new ErroRunner("porta de debug " + p.PortaDebug + " em uso");
        if (PidArquivo.ResolverPrincipal(p) is { } ativo)
            throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + ativo.Pid + ")");
        if (!p.EhTomcat) return;
        // shutdown ocupado: o Tomcat subiria e cairia logo em seguida (StandardServer.await não consegue escutar)
        if (await Proc.PortaOcupada(p.PortaShutdown).ConfigureAwait(false)) throw new ErroRunner("porta de shutdown " + p.PortaShutdown + " em uso (outro Tomcat no ar?)");
        if (p.PortaJmx is int j && await Proc.PortaOcupada(j).ConfigureAwait(false)) throw new ErroRunner("porta JMX " + j + " em uso");
        if (p.PortaAjp is int a && await Proc.PortaOcupada(a).ConfigureAwait(false)) throw new ErroRunner("porta AJP " + a + " em uso");
    }

    /// <summary>Stop da tela, da tray e do pit down. Durante um reinício, cancela a subida que viria depois.</summary>
    public Task Parar(string nome)
    {
        var cancelouReinicio = false;
        lock (trava)
        {
            if (reinicios.GetValueOrDefault(nome) is { } ri)
            {
                ri.Cancelado = true;
                cancelouReinicio = true;
            }
            // Registra a intenção manual atomicamente antes de qualquer I/O para vencer corrida com auto-parada.
            if (estado.GetValueOrDefault(nome) is { Tipo: not "build" } exec)
            {
                exec.Parando = true;
                exec.MotivoParada = "usuario";
            }
        }
        if (cancelouReinicio) Log(nome, "[pit] reinício cancelado: fica parado");
        return PararAgora(nome);
    }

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
        if (e is { Tipo: "build" } || (e == null && res != null))
        {
            if (res != null) res.Cancelado = true;
            if (e == null)
            {
                Log(nome, "[pit] cancelando " + res!.Tipo + " (o próximo passo não começa)...");
                return;
            }
            e.Cancelado = true;
            Log(nome, "[pit] cancelando build (pid " + e.Child.Id + ")...");
            encerrarProcesso(e.Child.Id, true);
            return;
        }
        if (p.EhComando) { await PararComando(nome, p, e).ConfigureAwait(false); return; }
        if (p.EhJava) { await PararJava(nome, p, e).ConfigureAwait(false); return; }
        if (p.EhNpm) { await PararNpm(nome, p, e).ConfigureAwait(false); return; }
        // subiu pelo terminal (pit up), por outra instância ou o wrapper morreu antes da JVM:
        // identifica a árvore via processo local, pit.pid, pit.arvore e -Dcatalina.base da base do perfil.
        // Sem nenhum processo com ownership confirmado, nunca envia stop para porta de outro Tomcat (ex.: IntelliJ).
        var conhecidos = new Dictionary<int, PidArquivo.EntradaArvore>();
        int? pidStop = null;

        HashSet<int>? IgnorarStop(ArvoreProcessos? arvore)
        {
            if (pidStop is not int ps) return null;
            var set = new HashSet<int> { ps };
            foreach (var d in So.Descendentes(ps, arvore)) set.Add(d);
            return set;
        }

        List<PidArquivo.EntradaArvore> ColetarVivos()
        {
            var arvore = ArvoreProcessos.Capturar();
            var ignorar = IgnorarStop(arvore);
            if (e != null)
            {
                try
                {
                    if (!e.Child.HasExited && So.ProcessoVivo(e.Child.Id))
                        conhecidos[e.Child.Id] = new PidArquivo.EntradaArvore(e.Child.Id, So.TentarInicio(e.Child.Id), PidArquivo.NomeProcessoSeguro(e.Child));
                }
                catch { }
                foreach (var d in PidArquivo.DescendentesVivos(e.Child.Id, arvore))
                    if (ignorar == null || !ignorar.Contains(d.Pid)) conhecidos[d.Pid] = d;
            }
            foreach (var item in PidArquivo.ResolverAtivos(p, arvore, ignorar: ignorar))
                conhecidos[item.Pid] = item;

            var vivos = new List<PidArquivo.EntradaArvore>();
            foreach (var item in conhecidos.Values)
            {
                if (ignorar != null && ignorar.Contains(item.Pid)) continue;
                if (PidArquivo.EntradaViva(item)) vivos.Add(item);
            }
            foreach (var v in vivos.ToArray())
            {
                foreach (var d in PidArquivo.DescendentesVivos(v.Pid, arvore))
                {
                    if (ignorar != null && ignorar.Contains(d.Pid)) continue;
                    conhecidos[d.Pid] = d;
                    if (vivos.All(x => x.Pid != d.Pid)) vivos.Add(d);
                }
            }
            return vivos;
        }

        var iniciais = ColetarVivos();
        if (e == null && iniciais.Count == 0)
        {
            Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo): stop não enviado");
            return;
        }
        if (e != null) lock (trava) { e.Parando = true; e.MotivoParada ??= "usuario"; }
        var pidsIniciais = iniciais.Select(x => x.Pid).Distinct().ToList();
        Log(nome, pidsIniciais.Count > 0 ? "[pit] parando (pid " + string.Join(", ", pidsIniciais) + ")..." : "[pit] parando...");

        Process? stop = null;
        if (Ferramentas.Valida(Ferramenta.Tomcat, p.Home))
        {
            try
            {
                stop = Tomcat.Catalina(p, "stop", false, redirecionar: true);
                pidStop = stop.Id;
                Encaminhar(nome, stop, null);
            }
            catch (Exception ex)
            {
                Log(nome, "[pit] AVISO falha ao executar catalina stop: " + ex.Message);
            }
        }

        bool AcopladoVivo() => e != null && Em(nome)?.Child == e.Child;
        async Task<bool> TudoEncerrado()
        {
            if (AcopladoVivo()) return false;
            if (ColetarVivos().Count > 0) return false;
            if (p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false)) return false;
            return true;
        }

        var enviouGracioso = false;
        if (stop == null)
        {
            enviouGracioso = true;
            foreach (var v in iniciais) encerrarProcesso(v.Pid, false);
        }

        var timeoutSeg = TimeoutParadaSeg;
        var fim = Agora.Ms + timeoutSeg * 1000L;
        while (Agora.Ms < fim)
        {
            if (await TudoEncerrado().ConfigureAwait(false)) break;
            if (!enviouGracioso && stop is { HasExited: true } && stop.ExitCode != 0)
            {
                enviouGracioso = true;
                foreach (var v in ColetarVivos()) encerrarProcesso(v.Pid, false);
            }
            await Task.Delay(300).ConfigureAwait(false);
        }

        if (!await TudoEncerrado().ConfigureAwait(false))
        {
            var vivosParaMatar = ColetarVivos();
            if (vivosParaMatar.Count > 0)
            {
                var listaPids = string.Join(", ", vivosParaMatar.Select(x => x.Pid));
                Log(nome, "[pit] não parou em " + timeoutSeg + "s, matando a árvore do processo " + listaPids);
                foreach (var v in vivosParaMatar) encerrarProcesso(v.Pid, true);

                var fimForcado = Agora.Ms + 5000L;
                while (Agora.Ms < fimForcado)
                {
                    if (await TudoEncerrado().ConfigureAwait(false)) break;
                    await Task.Delay(150).ConfigureAwait(false);
                }
            }
        }

        if (stop != null)
        {
            try { if (!stop.HasExited) So.Encerrar(stop.Id, true); } catch { }
            stop.Dispose();
            pidStop = null;
        }

        var sobreviventes = ColetarVivos();
        var portaOcupada = p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
        if (sobreviventes.Count > 0)
        {
            PidArquivo.AtualizarPrincipal(p, sobreviventes);
            var pids = string.Join(", ", sobreviventes.Select(x => x.Pid));
            var detalhePorta = portaOcupada ? " e a porta " + p.Porta + " continua ocupada" : "";
            var msg = nome + " ainda está no ar (pid " + pids + ")" + detalhePorta + "; não foi possível encerrar o processo";
            Log(nome, "[pit] AVISO " + msg);
            throw new ErroRunner(msg);
        }
        if (portaOcupada)
        {
            PidArquivo.Limpar(p);
            var pidPorta = So.PidNaPorta(p.Porta);
            var detalhePid = pidPorta is int dp ? " (pid " + dp + ")" : "";
            var msg = nome + ": porta " + p.Porta + " continua ocupada após a parada" + detalhePid;
            Log(nome, "[pit] AVISO " + msg);
            throw new ErroRunner(msg);
        }
        PidArquivo.Limpar(p);
        Log(nome, "[pit] " + nome + " parado");
    }

    // ---------------------------------------------------------------- aplicação Java (perfil tipo "java")

    /// <summary>
    /// Executor de comandos de manutenção (Maven) com saída no log do perfil; Parar() cancela, inclusive entre um
    /// comando e outro (<paramref name="res"/>).
    /// </summary>
    Func<string, string, Task<int>> RodarManutencao(string nome, Perfil p, bool console, Reserva? res) => async (cmd, cwd) =>
    {
        ChecarCancelado(res);
        var psi = So.Linha(cmd, cwd, !console, Encoding.UTF8);
        psi.Environment["JAVA_HOME"] = p.JavaHomeBuild;
        var child = Proc.Disparar(psi);
        return await ExecutarProcessoBuild(nome, child, res, console, filtrar: true).ConfigureAwait(false);
    };

    /// <summary>
    /// Executa um processo de build sem sobrescrever estado[nome] quando já existe um servidor rodando
    /// no mesmo Runner (ex.: build com --forcar).
    /// </summary>
    async Task<int> ExecutarProcessoBuild(string nome, Process child, Reserva? res, bool console, bool filtrar)
    {
        if (console)
        {
            await child.WaitForExitAsync().ConfigureAwait(false);
            return child.ExitCode;
        }
        if (Em(nome) is { Tipo: not "build" })
        {
            Encaminhar(nome, child, filtrar ? LinhaBuild : LinhaNaoVazia);
            await child.WaitForExitAsync().ConfigureAwait(false);
            if (res?.Cancelado == true) throw new ErroRunner("cancelado") { Cancelado = true };
            return child.ExitCode;
        }
        var reg = new Execucao { Child = child, Tipo = "build" };
        var code = await Acoplar(nome, reg, filtrar).ConfigureAwait(false);
        if (reg.Cancelado || res?.Cancelado == true) throw new ErroRunner("cancelado") { Cancelado = true };
        return code;
    }

    /// <summary>
    /// Classpath + compilação só do que mudou + jar de classpath. <paramref name="forcar"/> (Build): regera o
    /// classpath e compila a cadeia inteira (-am). Devolve o caminho do jar de classpath.
    /// </summary>
    public async Task<string> PrepararJava(string nome, Perfil p, bool forcar, bool semCompilar, bool console, Reserva? res = null)
    {
        var rodar = RodarManutencao(nome, p, console, res);
        var c = await JavaApp.ResolverClasspath(p, rodar, l => Log(nome, l), forcar).ConfigureAwait(false);
        string Rel(string d) => Path.GetRelativePath(c.Raiz, d).Replace('\\', '/');
        if (semCompilar) Log(nome, "[pit] compilação desligada: roda com o que já está em target/classes");
        else
        {
            List<string> velhos = forcar ? [] : JavaApp.Desatualizados(c.ModulosRepo);
            if (forcar || velhos.Count > 0)
            {
                List<string> alvo = forcar ? [Rel(p.Modulo)] : velhos.Select(Rel).ToList();
                Log(nome, "[pit] compilando " + (forcar
                    ? "a cadeia inteira de " + alvo[0] + " (Build)"
                    : velhos.Count + " módulo(s) com fonte mais novo que as classes: " + string.Join(", ", alvo)));
                var t0 = Agora.Ms;
                var code = await rodar(Maven.Comando(p) + Maven.FlagOffline + " -B -ntp compile -pl " + string.Join(",", alvo) + (forcar ? " -am" : ""), c.Raiz).ConfigureAwait(false);
                if (code != 0)
                    throw new ErroRunner("compilação falhou (código " + code + ")" +
                        (forcar ? "" : "; se faltar símbolo de outro módulo, rode o Build (compila a cadeia inteira)"));
                Log(nome, "[pit] compilado em " + Agora.Duracao(Agora.Ms - t0));
            }
            else Log(nome, "[pit] classes em dia (" + c.ModulosRepo.Count + " módulos conferidos), sem compilar");
        }
        var jar = Path.Combine(p.Cache, "classpath.jar");
        JavaApp.GravarJarClasspath(jar, c.Entradas);
        return jar;
    }

    public static void ValidarJava(Perfil p)
    {
        if (p.EhZip)
        {
            // pasta de trabalho só existe depois da extração: PrepararZip confere
            if (p.Pacote == "" || !File.Exists(p.Pacote)) throw new ErroRunner("perfil " + p.Nome + ": pacote não encontrado: " + p.Pacote);
            if (p.ConfApp != "" && !Directory.Exists(p.ConfApp)) throw new ErroRunner("perfil " + p.Nome + ": pasta de conf não existe: " + p.ConfApp);
        }
        else
        {
            if (p.MainClass == "") throw new ErroRunner("perfil " + p.Nome + ": informe a classe main");
            if (p.Modulo == "" || !File.Exists(Path.Combine(p.Modulo, "pom.xml"))) throw new ErroRunner("perfil " + p.Nome + ": módulo sem pom.xml: " + p.Modulo);
            if (!Directory.Exists(p.Trabalho)) throw new ErroRunner("perfil " + p.Nome + ": pasta de trabalho não existe: " + p.Trabalho);
        }
        if (string.IsNullOrEmpty(p.JavaHome)) throw new ErroRunner("perfil " + p.Nome + ": informe o Java (JAVA_HOME) do perfil");
        if (!Ferramentas.Valida(Ferramenta.Java, p.JavaHome))
            throw new ErroRunner("perfil " + p.Nome + ": " + So.Exe("java") + " não encontrado em " + Path.Combine(p.JavaHome, "bin"));
        if (!p.EhZip) Maven.Validar(p);
        // regex inválida só estouraria depois da compilação, na hora de subir
        if (p.ProntoLog != "")
            try { _ = new Regex(p.ProntoLog); }
            catch (ArgumentException ex) { throw new ErroRunner("perfil " + p.Nome + ": prontoLog não é uma regex válida: " + ex.Message); }
    }

    /// <summary>
    /// Sobe o java. A saída do Java 8 no Windows sai na página de código do sistema, não em UTF-8.
    /// <paramref name="trabalho"/>: pasta de trabalho do pacote (tipo "zip"), que só se sabe depois da extração.
    /// </summary>
    public Process LancarJava(string nome, Perfil p, string jar, bool debug, bool console, string? trabalho = null)
    {
        var exe = Path.Combine(p.JavaHome!, "bin", So.Exe("java"));
        var cwd = trabalho ?? p.Trabalho;
        Log(nome, "[pit] " + (p.EhZip ? "-jar " + jar : p.MainClass) + " | pasta de trabalho " + cwd + (debug ? " | debug " + p.PortaDebug : "") + " | " + exe);
        if (p.VmArgs != "" || p.Args != "")
            Log(nome, "[pit] args: " + string.Join(" | ", new[] { p.VmArgs, p.Args }.Where(s => s != "")));
        var psi = Proc.Psi(exe, cwd, !console, So.Windows ? Encoding.Latin1 : Encoding.UTF8);
        foreach (var a in JavaApp.ArgsJava(p, jar, debug)) psi.ArgumentList.Add(a);
        JavaApp.EnvJava(p, psi.Environment, p.EhZip ? cwd : p.Modulo);
        var child = Proc.Disparar(psi);
        PidArquivo.Gravar(p, child);
        if (!console)
            _ = Acoplar(nome, new Execucao
            {
                Child = child, Tipo = debug ? "debug" : "java", Debug = debug, SaidaZeroNormal = true,
                ProntoRe = p.ProntoLog != "" ? new Regex(p.ProntoLog, RegexOptions.None, TimeSpan.FromMilliseconds(200)) : null,
                FalhaLog = p.FalhaLog,
                AutoPararAposSeg = p.AutoPararAposSeg,
            });
        return child;
    }

    /// <summary>
    /// Validação na hora; compilação + subida em segundo plano (a compilação pode levar minutos). A reserva ocupa o
    /// perfil até o java estar acoplado: Start repetido é recusado e Stop no meio cancela a subida.
    /// </summary>
    async Task IniciarJava(string nome, Perfil p, bool debug, bool semCompilar)
    {
        var res = Reservar(nome, "build");
        try
        {
            ValidarJava(p);
            await ChecarLivre(p, debug).ConfigureAwait(false);
            Directory.CreateDirectory(p.Cache);
        }
        catch
        {
            Liberar(nome, res);
            throw;
        }
        var t0 = Agora.Ms;
        _ = Task.Run(async () =>
        {
            try
            {
                if (p.EhZip)
                {
                    var (jarPacote, trabalho) = PrepararZip(nome, p, false, res);
                    ChecarCancelado(res);
                    LancarJava(nome, p, jarPacote, debug, false, trabalho);
                    return;
                }
                var jar = await PrepararJava(nome, p, false, semCompilar || !p.CompilarAntes, false, res).ConfigureAwait(false);
                ChecarCancelado(res);
                LancarJava(nome, p, jar, debug, false);
            }
            catch (Exception ex)
            {
                var cancelado = ex is ErroRunner { Cancelado: true };
                GravarUltimo(nome, new Ultimo
                {
                    Tipo = "build", Ok = false, Cancelado = cancelado, Erro = ex.Message, Fim = Agora.Ms, Duracao = Agora.Ms - t0,
                });
                Log(nome, "[pit] " + (cancelado ? "subida cancelada" : "ERRO " + ex.Message));
            }
            finally { Liberar(nome, res); }
        });
    }

    /// <summary>
    /// Sem porta de shutdown: pede para fechar (Windows: taskkill sem /F manda WM_CLOSE às janelas, igual ao X da
    /// janela; Linux: SIGTERM, que roda os shutdown hooks da JVM); depois de STOP_TIMEOUT_SEG, força. Kill forçado
    /// pula a finalização do app.
    /// </summary>
    async Task PararJava(string nome, Perfil p, Execucao? e)
    {
        var ativos = PidArquivo.ResolverAtivos(p);
        int pid;
        if (e != null) { lock (trava) { e.Parando = true; e.MotivoParada ??= "usuario"; } pid = e.Child.Id; }
        else
        {
            if (ativos.Count == 0) return;
            pid = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid;
        }
        Log(nome, "[pit] parando (" + (So.Windows ? "fechando as janelas" : "SIGTERM") + " do pid " + pid + ")...");
        encerrarProcesso(pid, false);
        foreach (var item in ativos)
            if (item.Pid != pid) encerrarProcesso(item.Pid, false);
        bool Vivo() => (e != null && Em(nome)?.Child == e.Child) || PidArquivo.ResolverAtivos(p).Count > 0;
        var timeoutSeg = TimeoutParadaSeg;
        var fim = Agora.Ms + timeoutSeg * 1000L;
        while (Vivo() && Agora.Ms < fim) await Task.Delay(300).ConfigureAwait(false);
        if (Vivo())
        {
            var paraMatar = PidArquivo.ResolverAtivos(p);
            if (e != null && Em(nome)?.Child == e.Child && paraMatar.All(x => x.Pid != e.Child.Id))
                paraMatar.Add(new PidArquivo.EntradaArvore(e.Child.Id, So.TentarInicio(e.Child.Id), PidArquivo.NomeProcessoSeguro(e.Child)));
            var listaPids = paraMatar.Count > 0 ? string.Join(", ", paraMatar.Select(x => x.Pid)) : pid.ToString();
            Log(nome, "[pit] não fechou em " + timeoutSeg + "s (diálogo aberto?), matando a árvore do processo " + listaPids);
            if (paraMatar.Count > 0)
                foreach (var item in paraMatar) encerrarProcesso(item.Pid, true);
            else
                encerrarProcesso(pid, true);
            var fimForcado = Agora.Ms + 5000L;
            while (Vivo() && Agora.Ms < fimForcado) await Task.Delay(150).ConfigureAwait(false);
        }
        var sobreviventes = PidArquivo.ResolverAtivos(p);
        if (sobreviventes.Count > 0)
        {
            PidArquivo.AtualizarPrincipal(p, sobreviventes);
            var msg = nome + " ainda está no ar (pid " + string.Join(", ", sobreviventes.Select(x => x.Pid)) + "); não foi possível encerrar o processo";
            Log(nome, "[pit] AVISO " + msg);
            throw new ErroRunner(msg);
        }
        PidArquivo.Limpar(p);
        Log(nome, "[pit] " + nome + " parado");
    }

    // ---------------------------------------------------------------- npm (perfil tipo "npm", ex.: frontend Angular)

    /// <summary>Processo gravado no pit.pid: o Tomcat e o npm sobem pelo shell (cmd/sh); o app Java é o próprio java.</summary>
    public static string ExePid(Perfil p) =>
        p.EhJava ? "java" : p.EhComando ? ComandoApp.NomeProcessoShell(p) : So.Shell;

    /// <summary>Sobe npm run &lt;script&gt;. Sem depurar: o código do dev server roda no navegador.</summary>
    public Process LancarNpm(string nome, Perfil p, bool console)
    {
        var linha = NodeApp.LinhaStart(p);
        Log(nome, "[pit] " + linha + " | pasta " + p.Pasta + " | http " + p.Porta +
                  (string.IsNullOrEmpty(p.NodeHome) ? " | Node do PATH" : " | Node " + p.NodeHome));
        var child = Proc.Disparar(NodeApp.Psi(p, linha, !console));
        PidArquivo.Gravar(p, child);
        if (!console)
            _ = Acoplar(nome, new Execucao
            {
                Child = child, Tipo = "npm",
                ProntoRe = p.ProntoLog != "" ? new Regex(p.ProntoLog, RegexOptions.None, TimeSpan.FromMilliseconds(200)) : null,
                FalhaLog = p.FalhaLog,
                AutoPararAposSeg = p.AutoPararAposSeg,
            });
        return child;
    }

    /// <summary>Validação (package.json, script, node_modules, portas) e subida; o mesmo para a tela, a tray e o pit up.</summary>
    public static async Task ValidarNpm(Perfil p, bool debug)
    {
        if (debug) throw new ErroRunner("perfil npm não tem Depurar: o frontend se depura no navegador (F12)");
        NodeApp.Validar(p);
        if (p.ProntoLog != "")
            try { _ = new Regex(p.ProntoLog); }
            catch (ArgumentException ex) { throw new ErroRunner("perfil " + p.Nome + ": prontoLog não é uma regex válida: " + ex.Message); }
        await ChecarLivre(p, false).ConfigureAwait(false);
        Directory.CreateDirectory(p.Cache);
    }

    async Task IniciarNpm(string nome, Perfil p, bool debug)
    {
        var res = Reservar(nome, "npm");
        try
        {
            await ValidarNpm(p, debug).ConfigureAwait(false);
            ChecarCancelado(res, "subida cancelada");
            LancarNpm(nome, p, false);
        }
        finally { Liberar(nome, res); }   // com o processo acoplado, estado[] passa a cobrir o perfil
    }

    /// <summary>
    /// Dev server não tem janela nem porta de shutdown: derruba a árvore (cmd → npm → node) direto. Não há o que
    /// salvar no processo, e sem /F o node ignora o taskkill.
    /// </summary>
    async Task PararNpm(string nome, Perfil p, Execucao? e)
    {
        var ativos = PidArquivo.ResolverAtivos(p);
        int pid;
        if (e != null) { lock (trava) { e.Parando = true; e.MotivoParada ??= "usuario"; } pid = e.Child.Id; }
        else
        {
            if (ativos.Count == 0)
            {
                Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo)");
                return;
            }
            pid = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid;
        }
        Log(nome, "[pit] parando (árvore do pid " + pid + ")...");
        encerrarProcesso(pid, true);
        foreach (var item in ativos)
            if (item.Pid != pid) encerrarProcesso(item.Pid, true);
        async Task<bool> Vivo() =>
            (e != null && Em(nome)?.Child == e.Child) ||
            PidArquivo.ResolverAtivos(p).Count > 0 ||
            (p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false));
        var timeoutSeg = TimeoutParadaSeg;
        var fim = Agora.Ms + timeoutSeg * 1000L;
        while (await Vivo().ConfigureAwait(false) && Agora.Ms < fim) await Task.Delay(250).ConfigureAwait(false);
        var sobreviventes = PidArquivo.ResolverAtivos(p);
        var portaOcupada = p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
        if (sobreviventes.Count > 0)
        {
            PidArquivo.AtualizarPrincipal(p, sobreviventes);
            var msg = nome + " ainda está no ar (pid " + string.Join(", ", sobreviventes.Select(x => x.Pid)) + ")" +
                (portaOcupada ? " e a porta " + p.Porta + " continua ocupada" : "") + "; não foi possível encerrar o processo";
            Log(nome, "[pit] AVISO " + msg);
            throw new ErroRunner(msg);
        }
        PidArquivo.Limpar(p);
        if (portaOcupada)
        {
            var pidPorta = So.PidNaPorta(p.Porta);
            var msg = nome + ": porta " + p.Porta + " continua ocupada após a parada" + (pidPorta is int dp ? " (pid " + dp + ")" : "");
            Log(nome, "[pit] AVISO " + msg);
            throw new ErroRunner(msg);
        }
        Log(nome, "[pit] " + nome + " parado");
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
            if (reservas.GetValueOrDefault(nome) is { } rs) throw new ErroRunner(nome + " está ocupado (" + rs.Tipo + " em andamento)");
            var e = estado.GetValueOrDefault(nome);
            if (e is { Tipo: "build" }) throw new ErroRunner(nome + ": build em andamento");
            debug = e?.Debug == true;
            if (e != null)   // sem processo do runner: confere "no ar por fora" abaixo, fora da trava (sonda de porta)
            {
                r = new Reserva { Tipo = "reinicio" };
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
                r = new Reserva { Tipo = "reinicio" };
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
                var fim = Agora.Ms + 5000;
                while (Em(nome) != null && Agora.Ms < fim) await Task.Delay(200).ConfigureAwait(false);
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
        if (p.EhComando) throw new ErroRunner("perfil Comando não tem Build");
        var travado = p.Tipo switch
        {
            TipoPerfil.Java => " (o java em execução usa o classpath.jar)",
            TipoPerfil.Zip => " (o java em execução usa os jars da pasta extraída)",
            TipoPerfil.Npm => " (o dev server trava node_modules e a pasta de saída)",
            _ => " (o Tomcat em execução usa os jars de WEB-INF/lib)",
        };
        var res = Reservar(nome, "build",
            erroEmExecucao: e => e.Tipo == "build"
                ? nome + " já está em execução (build)"
                : MensagemBuildEmUso(nome, "perfil em execução (pid " + e.Child.Id + ")", travado, comOwnership: true),
            permitirEmExecucao: forcar);
        try
        {
            var ativoFora = PidArquivo.ResolverPrincipal(p);
            var portaEmUso = !p.EhJava && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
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
            else if (Em(nome) is { Tipo: not "build" } || ativoFora != null || portaEmUso)
            {
                Log(nome, "[pit] AVISO compilando " + nome + " com o perfil no ar (--forcar)");
            }
            if (p.EhWar) ValidarWar(p);
            else if (p.EhZip) ValidarJava(p);
            else if (p.EhTomcat && !p.Artefatos.Any(a => !string.IsNullOrEmpty(a.Build)))
                throw new ErroRunner("nenhum artefato ativo com comando de build");
            if ((p.EhTomcat && !p.EhWar) || (p.EhJava && !p.EhZip)) Maven.Validar(p);
            if (p.EhNpm)
            {
                if (p.Build.Trim() == "") throw new ErroRunner("perfil " + nome + ": sem comando de build (aba Projeto)");
                if (!File.Exists(Path.Combine(p.Pasta, "package.json"))) throw new ErroRunner("perfil " + nome + ": pasta sem package.json: " + p.Pasta);
            }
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
            if (publicado.Tipo == TipoPerfil.Tomcat)
            {
                try { PreparacaoTomcat.Registrar(publicado); }
                catch (Exception ex) { Log(nome, "[pit] AVISO cache do build não gravado: " + ex.Message); }
            }
            GravarUltimo(nome, new Ultimo { Tipo = "build", Ok = true, Codigo = 0, Fim = Agora.Ms, Duracao = Agora.Ms - t0 });
        }
        catch (Exception ex)
        {
            var perfil = Config.LerPerfil(Config.Ler(), nome);
            if (perfil.Tipo == TipoPerfil.Tomcat) PreparacaoTomcat.Invalidar(perfil);
            GravarUltimo(nome, new Ultimo
            {
                Tipo = "build", Ok = false, Cancelado = ex is ErroRunner { Cancelado: true }, Erro = ex.Message, Fim = Agora.Ms, Duracao = Agora.Ms - t0,
            });
            throw;
        }
        finally { Liberar(nome, res); }
    }

    async Task BuildArtefatos(string nome, Reserva res, bool console)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        // pacote pronto: não há o que compilar; o Build extrai de novo (descarta o que o app gravou na extração)
        if (p.EhWar)
        {
            await Task.Run(() => PrepararWar(nome, p, true, res)).ConfigureAwait(false);
            return;
        }
        if (p.EhZip)
        {
            await Task.Run(() => PrepararZip(nome, p, true, res)).ConfigureAwait(false);
            return;
        }
        if (p.EhJava)
        {
            await PrepararJava(nome, p, true, false, console, res).ConfigureAwait(false);
            return;
        }
        if (p.EhNpm)
        {
            var linha = NodeApp.LinhaBuild(p);
            Log(nome, "[pit] build: " + linha + "  (em " + p.Pasta + ")");
            var tb = Agora.Ms;
            var filho = Proc.Disparar(NodeApp.Psi(p, linha, !console));
            int cb;
            try
            {
                cb = await ExecutarProcessoBuild(nome, filho, res, console, filtrar: false).ConfigureAwait(false);
            }
            catch (ErroRunner ex) when (ex.Cancelado)
            {
                throw new ErroRunner("build cancelado") { Cancelado = true };
            }
            if (cb != 0) throw new ErroRunner("build falhou (código " + cb + ")");
            Log(nome, "[pit] build ok em " + Agora.Duracao(Agora.Ms - tb));
            return;
        }
        var alvos = p.Artefatos.Where(a => !string.IsNullOrEmpty(a.Build)).ToList();
        if (alvos.Count == 0) throw new ErroRunner("nenhum artefato ativo com comando de build");
        var t0 = Agora.Ms;
        for (var i = 0; i < alvos.Count; i++)
        {
            var a = alvos[i];
            // Stop entre um artefato e outro: não há Maven para derrubar, só a reserva marcada
            ChecarCancelado(res, "build cancelado antes de " + a.Contexto + "; artefatos seguintes não rodaram");
            Log(nome, "[pit] build " + (i + 1) + "/" + alvos.Count + " " + a.Contexto + ": " + a.Build + "  (em " + a.Repo + ")");
            var psi = So.Linha(Maven.Linha(p, a.Build!), a.Repo, !console, Encoding.UTF8);
            psi.Environment["JAVA_HOME"] = p.JavaHome;
            var child = Proc.Disparar(psi);
            var ta = Agora.Ms;
            int code;
            using (new Timer(_ => Log(nome, "[pit] build " + a.Contexto + " rodando... " + Agora.Duracao(Agora.Ms - ta)), null, 30000, 30000))
            {
                try
                {
                    code = await ExecutarProcessoBuild(nome, child, res, console, filtrar: true).ConfigureAwait(false);
                }
                catch (ErroRunner ex) when (ex.Cancelado)
                {
                    throw new ErroRunner("build cancelado em " + a.Contexto + "; artefatos seguintes não rodaram") { Cancelado = true };
                }
            }
            Log(nome, "[pit] build " + a.Contexto + " levou " + Agora.Duracao(Agora.Ms - ta));
            if (code != 0) throw new ErroRunner("build falhou em " + a.Contexto + " (código " + code + ")");
        }
        Log(nome, "[pit] build ok em " + Agora.Duracao(Agora.Ms - t0));
    }

    public int Sync(string nome)
    {
        var p = Config.LerPerfil(Config.Ler(), nome);
        if (p.EhWar || p.EhZip) throw new ErroRunner("sync não se aplica a pacote pronto: o Build extrai o pacote de novo");
        if (!p.EhTomcat) throw new ErroRunner("sync é do Tomcat (war exploded); " +
            (p.EhComando ? "perfil Comando não tem Sync" :
             p.EhJava ? "aplicação Java roda direto do target/classes" : "o dev server do npm recarrega sozinho"));
        lock (syncTravas.GetOrAdd(nome, _ => new object()))
        {
            var total = 0;
            foreach (var a in p.Artefatos)
                foreach (var s in a.Sync)
                {
                    var (copiados, excluidos, falhas) = SyncTomcat.Executar(p, a, s);
                    if (copiados > 0 || excluidos > 0 || falhas.Count > 0)
                    {
                        Log(nome, "[pit] sync " + a.Contexto + " " + s.De + " -> " +
                            (s.Para == "" ? "." : s.Para) + ": " + copiados + " atualizado(s), " +
                            excluidos + " removido(s)" + (falhas.Count > 0 ? ", " + falhas.Count + " falha(s)" : ""));
                        foreach (var f in falhas.Take(10)) Log(nome, "[pit]   " + f);
                    }
                    total += copiados + excluidos;
                }
            return total;
        }
    }

    // ---------------------------------------------------------------- status e ações

    /// <summary>
    /// Quando outro processo Pitstop iniciou o perfil (pit up / outra instância), ou quando o wrapper saiu
    /// deixando a JVM do Tomcat ativa, o pit.pid/pit.arvore ou -Dcatalina.base identifica o processo real.
    /// Porta ocupada isoladamente NÃO prova propriedade.
    /// A execução externa não é acoplada ao Runner atual, mas pode ser exibida e parada com segurança.
    /// </summary>
    static StatusExecucao? ExecucaoExterna(Perfil p, bool pronto, Lazy<ArvoreProcessos?> arvore, Lazy<IReadOnlyList<So.ProcessoTomcat>> tomcats)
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
            Tipo = "externo", Pid = ativo.Pid, Desde = desde,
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
                    : reinicios.GetValueOrDefault(nome) is { } ri ? new StatusExecucao { Tipo = "reinicio", Desde = ri.Inicio }
                    : null;
                u = ultimos.GetValueOrDefault(nome);
            }
            if (p.EhComando)
            {
                var r = e == null && exec == null ? ExecucaoExterna(p,
                    p.Porta <= 0 || await Proc.PortaOcupada(p.Porta).ConfigureAwait(false), arvore, tomcats) : null;
                MedirMemoria(exec ?? r, arvore);
                return new StatusPerfil
                {
                    Nome = nome, Tipo = p.Info.Familia, Info = p.Info, Base = p.Base, Porta = p.Porta > 0 ? p.Porta : null, Url = p.Url,
                    Comando = ComandoApp.Linhas(p.Comando).FirstOrDefault().Texto, Pasta = p.Pasta,
                    EmUso = e != null || r != null,
                    Execucao = exec ?? r, Ultimo = u,
                };
            }
            if (p.EhJava)
            {
                // sem porta: "em uso" = processo do runner rodando, ou o pid gravado (pit up / outra instância)
                var r = e == null && exec == null ? ExecucaoExterna(p, true, arvore, tomcats) : null;
                MedirMemoria(exec ?? r, arvore);
                return new StatusPerfil
                {
                    Nome = nome, Tipo = p.Info.Familia, Info = p.Info, Base = p.Base, PortaDebug = p.PortaDebug, MainClass = p.EhZip ? null : p.MainClass,
                    Pacote = p.EhZip ? p.Pacote : null,
                    EmUso = (e != null && e.Tipo != "build") || r != null,
                    Execucao = exec ?? r, Ultimo = u,
                };
            }
            if (p.EhNpm)
            {
                var portaAberta = await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
                var r = e == null && exec == null ? ExecucaoExterna(p, portaAberta || p.Porta <= 0, arvore, tomcats) : null;
                MedirMemoria(exec ?? r, arvore);
                return new StatusPerfil
                {
                    Nome = nome, Tipo = p.Info.Familia, Info = p.Info, Base = p.Base, Porta = p.Porta, Url = p.Url, Script = p.Script,
                    EmUso = (e != null && e.Tipo != "build") || r != null || portaAberta,
                    Execucao = exec ?? r, Ultimo = u,
                };
            }
            var portaTomcatAberta = await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
            var tomcatExterno = e == null && exec == null ? ExecucaoExterna(p, portaTomcatAberta, arvore, tomcats) : null;
            MedirMemoria(exec ?? tomcatExterno, arvore);
            return new StatusPerfil
            {
                Nome = nome, Tipo = p.Info.Familia, Info = p.Info, Base = p.Base, Porta = p.Porta, PortaDebug = p.PortaDebug, Url = p.Url,
                Pacote = p.EhWar ? string.Join("; ", p.Artefatos.Select(a => a.War)) : null,
                EmUso = (e != null && e.Tipo != "build") || tomcatExterno != null || portaTomcatAberta,
                Execucao = exec ?? tomcatExterno, Ultimo = u,
                // perfil "war": o war no lugar do repo (a tela casa o cartão por ele)
                Artefatos = p.Artefatos.Select(a => new StatusArtefato(a.War ?? a.Repo, a.Modulo, a.Contexto, Tomcat.ResolverDocBase(a))).ToList(),
            };
        })).ConfigureAwait(false);
        return itens.ToList();
    }

    /// <summary>
    /// Ação de perfil, igual para a tela (POST /api/p/&lt;perfil&gt;/&lt;ação&gt;) e para a tray. Erro vai também para o log
    /// do perfil como "[pit] ERRO". start/debug de app Java e build voltam na hora e seguem em segundo plano.
    /// </summary>
    public async Task<ResultadoAcao> Acao(string nome, string acao)
    {
        try
        {
            // durante a saída um start/build novo seria morto logo em seguida
            if (Saindo && acao != "stop" && acao != "limpar") throw new ErroRunner("runner encerrando");
            switch (acao)
            {
                case "start":
                case "debug":
                    await Iniciar(nome, acao == "debug").ConfigureAwait(false);
                    break;
                case "stop":
                    await Parar(nome).ConfigureAwait(false);
                    break;
                case "reiniciar":
                    ReservarReinicio(nome);
                    break;
                case "build":
                    // validação e reserva na hora (erro = 400 na tela, balão na tray); o build segue em segundo plano
                    var reserva = await ReservarBuild(nome).ConfigureAwait(false);
                    _ = RodarBuild(nome, reserva, false).ContinueWith(t => Log(nome, "[pit] ERRO " + t.Exception!.InnerException?.Message),
                        TaskContinuationOptions.OnlyOnFaulted);
                    break;
                case "sync":
                    return new ResultadoAcao { Copiados = Sync(nome) };
                case "preparar":
                    var pp = Config.LerPerfil(Config.Ler(), nome);
                    if (!pp.Info.Aceita(AcaoPerfil.Preparar)) throw new ErroRunner("perfil Comando não tem ação Preparar");
                    return new ResultadoAcao { Publicado = pp.EhTomcat ? Tomcat.PrepararBase(pp) : [] };
                case "limpar":
                    Logs.Limpar(nome);
                    break;
                case "abrir":
                    var url = Config.LerPerfil(Config.Ler(), nome).Url
                              ?? throw new ErroRunner("perfil sem URL (aplicação Java abre a própria janela)");
                    Proc.AbrirUrl(url);
                    break;
                case "terminal":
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
        var res = Reservar(nome, "renomear", "pare o " + nome + " antes de renomear");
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
        var res = Reservar(nome, "remover", "pare o " + nome + " antes de removê-lo");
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
        lock (trava)
        {
            todos = estado.Values.ToArray();
            foreach (var r in reservas.Values.Concat(reinicios.Values)) r.Cancelado = true;   // o próximo passo de build/subida não começa
        }
        foreach (var e in todos) encerrarProcesso(e.Child.Id, true);
    }
}

/// <summary>
/// Perfil ocupado por uma operação de vários passos (build de vários artefatos; classpath + compilação + subida do
/// app Java; checagem de portas + subida do Tomcat). Cobre o intervalo entre um processo e o próximo, quando estado[]
/// fica vazio: sem ela, Start/Build repetido passaria e o Stop não acharia o que cancelar.
/// </summary>
public sealed class Reserva
{
    public required string Tipo { get; init; }
    public long Inicio { get; } = Agora.Ms;
    /// <summary>Stop pedido: o próximo passo não começa.</summary>
    public bool Cancelado { get; set; }
}
