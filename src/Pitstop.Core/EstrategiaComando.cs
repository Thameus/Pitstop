using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>Tipo "comando": comando ou processo local genérico (script, serviço), sem build, sync nem debug.</summary>
internal sealed class EstrategiaComando : EstrategiaPerfil
{
    public static readonly EstrategiaComando Instancia = new();

    protected override string? MensagemSemDebug => "perfil Comando não tem modo Depurar";

    public override bool IniciaComORunner(Perfil p) => p.AutoIniciar;

    public override string ExePid(Perfil p) => ComandoApp.NomeProcessoShell(p);

    // ---------------------------------------------------------------- iniciar

    public override Task ChecarLivre(Perfil p, bool debug)
    {
        RecusarDebug(p, debug);
        if (PidArquivo.ResolverPrincipal(p) is { } rc)
            throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + rc.Pid + ")");
        return Task.CompletedTask;
    }

    public override async Task<int> IniciarNoConsole(Runner r, string nome, Perfil p, OpcoesConsole o, CancellationToken parar)
    {
        RecusarDebug(p, o.Debug);
        if (o.Build) RecusarBuild(p);
        await ChecarLivre(p, false).ConfigureAwait(false);
        ComandoApp.Validar(p);
        await r.ExecutarAntesDeSubir(nome, p, null, parar).ConfigureAwait(false);
        if (o.Desacoplar)
        {
            var portaOcupada = p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
            var proc = LancarDesacoplado(p, out var scriptDesacoplado, out var arquivoLog);
            r.EmitirAvisoMuitosPerfis(nome);
            AvisarAposProntoNoConsole(p, desacoplar: true);
            var portaPronto = p.ProntoLog == "" && p.Porta > 0 && !portaOcupada ? p.Porta : (int?)null;
            var prontoRe = p.ProntoLog != "" ? new Regex(Regex.Escape(p.ProntoLog), RegexOptions.None, TimeSpan.FromMilliseconds(200)) : null;
            return await ConcluirDesacopladoAsync(p, proc, arquivoLog, portaPronto, prontoRe, scriptDesacoplado, parar).ConfigureAwait(false);
        }
        var child = LancarConsole(p, out var script);
        r.EmitirAvisoMuitosPerfis(nome);
        AvisarAposProntoNoConsole(p, desacoplar: false);
        try { return await AguardarSaida(child).ConfigureAwait(false); }
        finally { ComandoApp.ApagarScript(script); }
    }

    public override async Task Iniciar(Runner r, string nome, Perfil p, bool debug, bool semCompilar)
    {
        RecusarDebug(p, debug);
        var res = r.Reservar(nome, TipoExecucao.Comando);
        ComandoApp.Preparado? preparado = null;
        LogArquivoComando? arquivo = null;
        try
        {
            ComandoApp.Validar(p);
            if (PidArquivo.ResolverPrincipal(p) is { } existente)
                throw new ErroRunner(p.Nome + " já está rodando fora desta tela (pid " + existente.Pid + ")");
            await r.ExecutarAntesDeSubir(nome, p, res).ConfigureAwait(false);
            Runner.ChecarCancelado(res, "subida cancelada");

            var portaOcupada = p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
            Directory.CreateDirectory(p.Cache);
            arquivo = LogArquivoComando.Abrir(p);
            r.RegistrarArquivoLog(nome, arquivo);

            var marcador = Guid.NewGuid().ToString("N");
            preparado = ComandoApp.Preparar(p, redirecionar: true, marcador);
            var linhas = ComandoApp.Linhas(p.Comando).ToDictionary(x => x.Numero, x => x.Texto);
            r.Log(nome, "[pit] comando | pasta " + p.Pasta + " | shell " + (p.ShellComando == "" ? "auto" : p.ShellComando));
            if (portaOcupada)
                r.Log(nome, "[pit] AVISO porta " + p.Porta + " já estava em uso antes desta execução; ela não confirmará prontidão até ficar livre e abrir de novo");

            Runner.ChecarCancelado(res, "subida cancelada");
            var child = Proc.Disparar(preparado.Info);
            PidArquivo.Gravar(p, child);
            var reg = new Execucao
            {
                Child = child,
                Tipo = TipoExecucao.Comando,
                SaidaZeroNormal = true,
                // Comando: pronto ao iniciar quando não há prontoLog nem porta, sempre volta a Parado e fecha o arquivo de log
                ProntoAoIniciar = true,
                VoltaAParado = true,
                FechaArquivoLog = true,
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
                AposPronto = p.AposPronto,
                AposProntoPasta = AposPronto.PastaDe(p),
                AposProntoEnv = p.AposPronto != "" ? AposPronto.AmbienteDe(p) : null,
            };
            _ = r.Acoplar(nome, reg);

            if (reg.PortaPronto is int porta)
                _ = ObservarPorta(r, nome, reg, porta);
            if (reg.ProntoRe != null || reg.PortaPronto != null)
                _ = AvisarProntidaoDemorada(r, nome, reg);
            if (p.TimeoutExecucaoSeg is int timeout)
                _ = AplicarTimeout(r, nome, reg, timeout);

            preparado = null; // o Acoplar remove o script no término
            arquivo = null;   // o Acoplar fecha e rotaciona o arquivo
        }
        catch
        {
            if (preparado != null) ComandoApp.ApagarScript(preparado.Script);
            if (arquivo != null)
            {
                r.RemoverArquivoLog(nome);
                arquivo.Dispose();
            }
            throw;
        }
        finally { r.Liberar(nome, res); }
    }

    static async Task ObservarPorta(Runner r, string nome, Execucao reg, int porta)
    {
        var viuLivre = !reg.PortaOcupadaAntes;
        while (r.Em(nome) == reg)
        {
            var ocupada = await Proc.PortaOcupada(porta).ConfigureAwait(false);
            if (!ocupada) viuLivre = true;
            else if (viuLivre)
            {
                r.MarcarPronto(nome, reg);
                return;
            }
            await Task.Delay(Tempos.SondaPortaComando).ConfigureAwait(false);
        }
    }

    static async Task AvisarProntidaoDemorada(Runner r, string nome, Execucao reg)
    {
        await Task.Delay(TimeSpan.FromSeconds(ComandoApp.ProntoTimeoutSeg)).ConfigureAwait(false);
        if (r.Em(nome) == reg && reg.Pronto == null)
            r.Log(nome, "[pit] AVISO ainda não foi possível confirmar que o serviço está pronto; o processo continua rodando");
    }

    static async Task AplicarTimeout(Runner r, string nome, Execucao reg, int segundos)
    {
        await Task.Delay(TimeSpan.FromSeconds(segundos)).ConfigureAwait(false);
        lock (r.Trava)
        {
            if (r.Em(nome) != reg || reg.Parando || reg.MotivoParada != null) return;
            reg.MotivoParada = "timeout";
            reg.Parando = true;
        }
        r.CancelarAposPronto(reg);
        r.Log(nome, "[pit] tempo limite de execução atingido (" + segundos + "s); encerrando...");
        await r.Encerrar(PlanoComando.ParaTimeout(r, nome, reg)).ConfigureAwait(false);
    }

    public static Process LancarConsole(Perfil p, out string script)
    {
        ComandoApp.Validar(p);
        var preparado = ComandoApp.Preparar(p, redirecionar: false, "");
        script = preparado.Script;
        var child = Proc.Disparar(preparado.Info);
        PidArquivo.Gravar(p, child);
        return child;
    }

    /// <summary>Versão desacoplada de <see cref="LancarConsole"/> (<c>pit up --detach</c>): a saída vai para um arquivo de log do perfil.</summary>
    public static ProcessoDesacoplado LancarDesacoplado(Perfil p, out string script, out string arquivoLog)
    {
        ComandoApp.Validar(p);
        var preparado = ComandoApp.Preparar(p, redirecionar: false, "");
        script = preparado.Script;
        arquivoLog = LogArquivoComando.ReservarArquivo(p);
        try
        {
            var proc = Proc.DispararDesacoplado(preparado.Info, arquivoLog);
            PidArquivo.Gravar(p, proc);
            return proc;
        }
        catch
        {
            ComandoApp.ApagarScript(script);
            throw;
        }
    }

    // ---------------------------------------------------------------- build, sync e status

    public override void RecusarBuild(Perfil p) => throw new ErroRunner("perfil Comando não tem Build");

    public override string TravadoPeloProcesso(Perfil p) => "";

    public override void ValidarBuild(Perfil p) => RecusarBuild(p);

    public override Task Construir(Runner r, string nome, Perfil p, Reserva res, bool console) =>
        throw new ErroRunner("perfil Comando não tem Build");

    protected override string MotivoSemSync(Perfil p) => "sync é do Tomcat (war exploded); perfil Comando não tem Sync";

    public override async Task<DetalheStatus> Status(Perfil p, ContextoStatus c)
    {
        StatusExecucao? externo = null;
        if (c.SemExecucao)
            externo = c.Externo(p, p.Porta <= 0 || await Proc.PortaOcupada(p.Porta).ConfigureAwait(false));
        return new DetalheStatus
        {
            Porta = p.Porta > 0 ? p.Porta : null, Url = p.Url,
            Comando = ComandoApp.Linhas(p.Comando).FirstOrDefault().Texto, Pasta = p.Pasta,
            EmUso = c.Acoplada != null || externo != null,
            Externo = externo,
        };
    }

    // ---------------------------------------------------------------- parada

    public override PlanoParada PlanoParada(Runner r, string nome, Perfil p, Execucao? e) => new PlanoComando(r, nome, p, e);

    /// <summary>
    /// Para o comando (árvore do processo): sinal gracioso, <see cref="Config.StopTimeout"/> (STOP_TIMEOUT_SEG) de espera, depois a
    /// árvore à força. A mesma sequência serve ao tempo limite de execução (<see cref="ParaTimeout"/>).
    /// </summary>
    sealed class PlanoComando : PlanoParada
    {
        readonly Runner r;
        readonly string nome;
        readonly Perfil? p;
        readonly Execucao? e;
        List<PidArquivo.EntradaArvore> ativos = [];
        int pid;
        long? inicioPid;
        Func<bool> vivo = () => false;

        public PlanoComando(Runner r, string nome, Perfil? p, Execucao? e)
        {
            this.r = r; this.nome = nome; this.p = p; this.e = e;
        }

        static bool EhChildVivo(Execucao? exec)
        {
            if (exec == null) return false;
            try { return !exec.Child.HasExited; }
            catch (Exception ex) when (So.FalhaDeProcesso(ex)) { return false; }
        }

        /// <summary>Tempo limite de execução: só encerra (sem pit.pid nem resumo final); o processo é o da execução.</summary>
        public static PlanoComando ParaTimeout(Runner r, string nome, Execucao reg) =>
            new(r, nome, null, reg)
            {
                pid = reg.Child.Id,
                inicioPid = So.TentarInicio(reg.Child.Id),
                vivo = () => r.Em(nome) == reg,
            };

        public override Task<bool> Preparar()
        {
            ativos = PidArquivo.ResolverAtivos(p!);
            if (e != null)
            {
                pid = e.Child.Id;
                inicioPid = ativos.FirstOrDefault(x => x.Pid == pid).Inicio ?? So.TentarInicio(pid);
            }
            else
            {
                if (ativos.Count == 0)
                {
                    r.Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo)");
                    if (p != null) PidArquivo.Limpar(p); // pid obsoleto: leva junto o script do --detach
                    return Task.FromResult(false);
                }
                var principal = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p!)?.Pid);
                pid = principal.Pid;
                inicioPid = principal.Inicio;
            }
            vivo = () => (e != null && r.Em(nome) == e) || PidArquivo.ResolverAtivos(p!).Count > 0;
            return Task.FromResult(true);
        }

        public override string MensagemParando => "[pit] parando comando (árvore do pid " + pid + ")...";

        public override Task Sinalizar()
        {
            var principalVivo = e != null && EhChildVivo(e);
            foreach (var alvo in PidArquivo.SelecionarRaizesParaEncerrar(pid, inicioPid, principalVivo, ativos))
                r.EncerrarProcesso(alvo, false);
            return Task.CompletedTask;
        }

        public override Task<bool> NoAr() => Task.FromResult(vivo());

        TimeSpan PrazoComando => TimeSpan.FromSeconds(r.TimeoutParadaSeg);

        public override TimeSpan Prazo => PrazoComando;
        public override TimeSpan Sonda => Tempos.SondaParadaComando;

        public override Task<bool> Forcar()
        {
            var paraMatar = p != null ? PidArquivo.ResolverAtivos(p) : [];
            r.Log(nome, "[pit] não encerrou em " + r.TimeoutParadaSeg + "s; forçando a árvore do processo " + pid);
            var principalVivo = e != null && EhChildVivo(e);
            foreach (var alvo in PidArquivo.SelecionarRaizesParaEncerrar(pid, inicioPid, principalVivo, paraMatar))
                r.EncerrarProcesso(alvo, true);
            return Task.FromResult(true);
        }

        public override TimeSpan PrazoForcado => PrazoComando;
        public override TimeSpan SondaForcado => Tempos.SondaAposForcadoComando;

        public override Task AposForcado()
        {
            if (vivo()) r.Log(nome, "[pit] pid " + pid + " ainda vivo após encerramento forçado");
            return Task.CompletedTask;
        }

        // processo que escapou da árvore: mata o que o pit.pid ainda acha vivo; o Comando nunca falha a parada por isso
        public override async Task Finalizar()
        {
            var restantes = PidArquivo.ResolverAtivos(p!);
            if (restantes.Count > 0)
            {
                foreach (var alvo in PidArquivo.SelecionarRaizesParaEncerrar(0, null, false, restantes))
                    r.EncerrarProcesso(alvo, true);
                await Runner.EsperarSaida(() => Task.FromResult(PidArquivo.ResolverAtivos(p!).Count > 0),
                    Tempos.PrazoSobrasComando, Tempos.SondaSobrasComando).ConfigureAwait(false);
                restantes = PidArquivo.ResolverAtivos(p!);
            }
            if (restantes.Count == 0 && (e == null || r.Em(nome) != e)) PidArquivo.Limpar(p!);
        }
    }
}
