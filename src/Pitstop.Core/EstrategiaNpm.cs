namespace Pitstop;

/// <summary>Tipo "npm": script do package.json (dev server, ex.: frontend Angular).</summary>
internal sealed class EstrategiaNpm : EstrategiaPerfil
{
    public static readonly EstrategiaNpm Instancia = new();

    protected override string? MensagemSemDebug => "perfil npm não tem Depurar: o frontend se depura no navegador (F12)";

    // ---------------------------------------------------------------- iniciar

    public override async Task Iniciar(Runner r, string nome, Perfil p, bool debug, bool semCompilar)
    {
        var res = r.Reservar(nome, TipoExecucao.Npm);
        try
        {
            await Validar(p, debug).ConfigureAwait(false);
            Directory.CreateDirectory(p.Cache);
            await r.ExecutarAntesDeSubir(nome, p, res).ConfigureAwait(false);
            Runner.ChecarCancelado(res, "subida cancelada");
            Lancar(r, nome, p, false);
        }
        finally { r.Liberar(nome, res); }   // com o processo acoplado, estado[] passa a cobrir o perfil
    }

    /// <summary>No terminal: valida portas e pré-requisitos antes do Build; depois revalida incluindo node_modules.</summary>
    public override async Task<int> IniciarNoConsole(Runner r, string nome, Perfil p, OpcoesConsole o, CancellationToken parar)
    {
        RecusarDebug(p, o.Debug);
        await r.ExecutarAntesDeSubir(nome, p, null, parar).ConfigureAwait(false);
        await Validar(p, o.Debug, exigirNodeModules: !o.Build).ConfigureAwait(false);
        if (o.Build)
        {
            await r.Build(nome, console: true).ConfigureAwait(false);
            await Validar(p, o.Debug, exigirNodeModules: true).ConfigureAwait(false);
        }
        Directory.CreateDirectory(p.Cache);
        if (o.Desacoplar)
        {
            var arquivoLog = LogArquivoComando.ReservarArquivo(p, "detach-");
            var proc = LancarDesacoplado(r, nome, p, arquivoLog);
            r.EmitirAvisoMuitosPerfis(nome);
            AvisarAposProntoNoConsole(p, desacoplar: true);
            return await ConcluirDesacopladoAsync(p, proc, arquivoLog, portaPronto: p.Porta > 0 ? p.Porta : null, prontoRe: ProntoRegex(p), parar: parar).ConfigureAwait(false);
        }
        var child = Lancar(r, nome, p, true);
        r.EmitirAvisoMuitosPerfis(nome);
        AvisarAposProntoNoConsole(p, desacoplar: false);
        return await AguardarSaida(child).ConfigureAwait(false);
    }

    /// <summary>Validação (package.json, script, node_modules, portas); o mesmo para a tela, a tray e o pit up.</summary>
    public async Task Validar(Perfil p, bool debug, bool exigirNodeModules = true)
    {
        RecusarDebug(p, debug);
        NodeApp.Validar(p, exigirNodeModules);
        ValidarProntoLog(p);
        await ChecarLivre(p, false).ConfigureAwait(false);
    }

    /// <summary>Sobe npm run &lt;script&gt;. Sem depurar: o código do dev server roda no navegador.</summary>
    public static System.Diagnostics.Process Lancar(Runner r, string nome, Perfil p, bool console)
    {
        var linha = NodeApp.LinhaStart(p);
        r.Log(nome, "[pit] " + linha + " | pasta " + p.Pasta + " | http " + p.Porta +
                    (string.IsNullOrEmpty(p.NodeHome) ? " | Node do PATH" : " | Node " + p.NodeHome));
        var child = Proc.Disparar(NodeApp.Psi(p, linha, !console));
        PidArquivo.Gravar(p, child);
        if (!console)
            _ = r.Acoplar(nome, Execucao.Nova(child, TipoExecucao.Npm, p, ProntoRegex(p)));
        return child;
    }

    /// <summary>Versão desacoplada de <see cref="Lancar"/> (<c>pit up --detach</c>): a saída vai para <paramref name="arquivoLog"/>.</summary>
    public static ProcessoDesacoplado LancarDesacoplado(Runner r, string nome, Perfil p, string? arquivoLog)
    {
        var linha = NodeApp.LinhaStart(p);
        r.Log(nome, "[pit] " + linha + " | pasta " + p.Pasta + " | http " + p.Porta +
                    (string.IsNullOrEmpty(p.NodeHome) ? " | Node do PATH" : " | Node " + p.NodeHome));
        var proc = Proc.DispararDesacoplado(NodeApp.Psi(p, linha, false), arquivoLog);
        PidArquivo.Gravar(p, proc);
        return proc;
    }

    // ---------------------------------------------------------------- build, sync e status

    public override string TravadoPeloProcesso(Perfil p) => " (o dev server trava node_modules e a pasta de saída)";

    public override void ValidarBuild(Perfil p)
    {
        if (p.Build.Trim() == "") throw new ErroRunner("perfil " + p.Nome + ": sem comando de build (aba Projeto)");
        if (!File.Exists(Path.Combine(p.Pasta, "package.json"))) throw new ErroRunner("perfil " + p.Nome + ": pasta sem package.json: " + p.Pasta);
    }

    public override async Task Construir(Runner r, string nome, Perfil p, Reserva res, bool console)
    {
        var linha = NodeApp.LinhaBuild(p);
        r.Log(nome, "[pit] build: " + linha + "  (em " + p.Pasta + ")");
        var tb = Agora.Ms;
        var filho = Proc.Disparar(NodeApp.Psi(p, linha, !console));
        int cb;
        try
        {
            cb = await r.ExecutarProcessoBuild(nome, filho, res, console, filtrar: false).ConfigureAwait(false);
        }
        catch (ErroRunner ex) when (ex.Cancelado)
        {
            throw new ErroRunner("build cancelado") { Cancelado = true };
        }
        if (cb != 0) throw new ErroRunner("build falhou (código " + cb + ")");
        r.Log(nome, "[pit] build ok em " + Agora.Duracao(Agora.Ms - tb));
    }

    protected override string MotivoSemSync(Perfil p) => "sync é do Tomcat (war exploded); o dev server do npm recarrega sozinho";

    public override async Task<DetalheStatus> Status(Perfil p, ContextoStatus c)
    {
        var portaAberta = await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
        var externo = c.Externo(p, portaAberta || p.Porta <= 0);
        return new DetalheStatus
        {
            Porta = p.Porta, Url = p.Url, Script = p.Script,
            EmUso = c.RodandoNoRunner || externo != null || portaAberta,
            Externo = externo,
        };
    }

    // ---------------------------------------------------------------- parada

    public override PlanoParada PlanoParada(Runner r, string nome, Perfil p, Execucao? e) => new PlanoNpm(r, nome, p, e);

    /// <summary>
    /// Dev server não tem janela nem porta de shutdown: derruba a árvore (cmd → npm → node) direto. Não há o que
    /// salvar no processo, e sem /F o node ignora o taskkill.
    /// </summary>
    sealed class PlanoNpm(Runner r, string nome, Perfil p, Execucao? e) : PlanoParada
    {
        List<PidArquivo.EntradaArvore> ativos = [];
        int pid;

        public override Task<bool> Preparar()
        {
            ativos = PidArquivo.ResolverAtivos(p);
            if (e != null) pid = e.Child.Id;
            else
            {
                if (ativos.Count == 0)
                {
                    r.Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo)");
                    return Task.FromResult(false);
                }
                pid = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid;
            }
            return Task.FromResult(true);
        }

        public override string MensagemParando => "[pit] parando (árvore do pid " + pid + ")...";

        // já começa pela árvore inteira: o node ignora o sinal gracioso
        public override Task Sinalizar()
        {
            r.EncerrarProcesso(pid, true);
            foreach (var item in ativos)
                if (item.Pid != pid) r.EncerrarProcesso(item.Pid, true);
            return Task.CompletedTask;
        }

        public override async Task<bool> NoAr() =>
            (e != null && r.Em(nome)?.Child == e.Child) ||
            PidArquivo.ResolverAtivos(p).Count > 0 ||
            (p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false));

        public override TimeSpan Prazo => TimeSpan.FromSeconds(r.TimeoutParadaSeg);
        public override TimeSpan Sonda => Tempos.SondaParadaNpm;
        public override bool TemForcado => false;

        public override Task Finalizar() => r.FinalizarParada(nome, p, PidArquivo.ResolverAtivos(p), checarPorta: true);
    }
}
