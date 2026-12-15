using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>Tipos "java" (classe main de um módulo Maven) e "zip" (.zip ou .jar pronto, java -jar).</summary>
internal sealed class EstrategiaJava : EstrategiaPerfil
{
    public static readonly EstrategiaJava Instancia = new();

    protected override bool ChecaPortaHttp => false;

    public override string ExePid(Perfil p) => "java";

    // ---------------------------------------------------------------- iniciar

    /// <summary>
    /// Validação na hora; compilação + subida em segundo plano (a compilação pode levar minutos). A reserva ocupa o
    /// perfil até o java estar acoplado: Start repetido é recusado e Stop no meio cancela a subida.
    /// </summary>
    public override async Task Iniciar(Runner r, string nome, Perfil p, bool debug, bool semCompilar)
    {
        var res = r.Reservar(nome, TipoExecucao.Build);
        try
        {
            Validar(p);
            await ChecarLivre(p, debug).ConfigureAwait(false);
            await r.ExecutarAntesDeSubir(nome, p, res).ConfigureAwait(false);
            Runner.ChecarCancelado(res, "subida cancelada");
            Directory.CreateDirectory(p.Cache);
        }
        catch
        {
            r.Liberar(nome, res);
            throw;
        }
        var t0 = Agora.Ms;
        _ = Task.Run(async () =>
        {
            try
            {
                if (p.EhZip)
                {
                    var (jarPacote, trabalho) = PrepararZip(r, nome, p, false, res);
                    Runner.ChecarCancelado(res);
                    await ChecarLivre(p, debug).ConfigureAwait(false);
                    Lancar(r, nome, p, jarPacote, debug, false, trabalho);
                    return;
                }
                var jar = await PrepararJava(r, nome, p, false, semCompilar || !p.CompilarAntes, false, res).ConfigureAwait(false);
                Runner.ChecarCancelado(res);
                await ChecarLivre(p, debug).ConfigureAwait(false);
                Lancar(r, nome, p, jar, debug, false);
            }
            catch (Exception ex) { r.FalharSubida(nome, ex, t0); }
            finally { r.Liberar(nome, res); }
        });
    }

    /// <summary>No terminal: compila o que mudou (ou tudo com Build) e sobe com a saída no console; o pacote pronto só extrai.</summary>
    public override async Task<int> IniciarNoConsole(Runner r, string nome, Perfil p, OpcoesConsole o, CancellationToken parar)
    {
        Validar(p);
        await ChecarLivre(p, o.Debug).ConfigureAwait(false);   // a mesma da tela: porta de debug e java.exe do pit.pid
        await r.ExecutarAntesDeSubir(nome, p, null, parar).ConfigureAwait(false);
        Directory.CreateDirectory(p.Cache);
        var arquivoLog = o.Desacoplar ? LogArquivoComando.ReservarArquivo(p, "detach-") : null;
        Process? child = null;
        ProcessoDesacoplado? desacoplado = null;
        if (p.EhZip)
        {
            // pacote pronto: extrai se preciso (Build extrai de novo), sem Maven
            var (jarPacote, trabalho) = PrepararZip(r, nome, p, o.Build, null);
            await ChecarLivre(p, o.Debug).ConfigureAwait(false);
            if (o.Desacoplar) desacoplado = LancarDesacoplado(r, nome, p, jarPacote, o.Debug, trabalho, arquivoLog);
            else child = Lancar(r, nome, p, jarPacote, o.Debug, true, trabalho);
        }
        else
        {
            var jar = await PrepararJava(r, nome, p, o.Build, o.SemCompilar || !p.CompilarAntes, true).ConfigureAwait(false);
            await ChecarLivre(p, o.Debug).ConfigureAwait(false);
            if (o.Desacoplar) desacoplado = LancarDesacoplado(r, nome, p, jar, o.Debug, null, arquivoLog);
            else child = Lancar(r, nome, p, jar, o.Debug, true);
        }
        r.EmitirAvisoMuitosPerfis(nome);
        AvisarAposProntoNoConsole(p, desacoplar: o.Desacoplar);
        return desacoplado != null
            ? await ConcluirDesacopladoAsync(p, desacoplado, arquivoLog, portaPronto: null, prontoRe: ProntoRegex(p), parar: parar).ConfigureAwait(false)
            : await AguardarSaida(child!).ConfigureAwait(false);
    }

    public static void Validar(Perfil p)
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
        ValidarProntoLog(p);
    }

    /// <summary>
    /// Sobe o java. A saída do Java 8 no Windows sai na página de código do sistema, não em UTF-8.
    /// <paramref name="trabalho"/>: pasta de trabalho do pacote (tipo "zip"), que só se sabe depois da extração.
    /// </summary>
    public static Process Lancar(Runner r, string nome, Perfil p, string jar, bool debug, bool console, string? trabalho = null)
    {
        var psi = CriarPsi(r, nome, p, jar, debug, !console, trabalho);
        var child = Proc.Disparar(psi);
        PidArquivo.Gravar(p, child);
        if (!console)
            _ = r.Acoplar(nome, Execucao.Nova(child, debug ? TipoExecucao.Debug : TipoExecucao.Java, p, ProntoRegex(p),
                debug: debug, saidaZeroNormal: true, pastaAposPronto: trabalho));
        return child;
    }

    /// <summary>Versão desacoplada de <see cref="Lancar"/> (<c>pit up --detach</c>): a saída vai para <paramref name="arquivoLog"/>.</summary>
    public static ProcessoDesacoplado LancarDesacoplado(Runner r, string nome, Perfil p, string jar, bool debug, string? trabalho, string? arquivoLog)
    {
        var proc = Proc.DispararDesacoplado(CriarPsi(r, nome, p, jar, debug, false, trabalho), arquivoLog);
        PidArquivo.Gravar(p, proc);
        return proc;
    }

    static ProcessStartInfo CriarPsi(Runner r, string nome, Perfil p, string jar, bool debug, bool redirecionar, string? trabalho)
    {
        var exe = Path.Combine(p.JavaHome!, "bin", So.Exe("java"));
        var cwd = trabalho ?? p.Trabalho;
        r.Log(nome, "[pit] " + (p.EhZip ? "-jar " + jar : p.MainClass) + " | pasta de trabalho " + cwd + (debug ? " | debug " + p.PortaDebug : "") + " | " + exe);
        if (p.VmArgs != "" || p.Args != "")
            r.Log(nome, "[pit] args: " + string.Join(" | ", new[] { p.VmArgs, p.Args }.Where(s => s != "")));
        var psi = Proc.Psi(exe, cwd, redirecionar, So.Windows ? Encoding.Latin1 : Encoding.UTF8);
        foreach (var a in JavaApp.ArgsJava(p, jar, debug)) psi.ArgumentList.Add(a);
        JavaApp.EnvJava(p, psi.Environment, p.EhZip ? cwd : p.Modulo);
        return psi;
    }

    // ---------------------------------------------------------------- preparar (classpath, compilação, pacote)

    /// <summary>
    /// Executor de comandos de manutenção (Maven) com saída no log do perfil; Parar() cancela, inclusive entre um
    /// comando e outro (<paramref name="res"/>).
    /// </summary>
    static Func<string, string, Task<int>> RodarManutencao(Runner r, string nome, Perfil p, bool console, Reserva? res) => async (cmd, cwd) =>
    {
        Runner.ChecarCancelado(res);
        var psi = So.Linha(cmd, cwd, !console, Encoding.UTF8);
        psi.Environment["JAVA_HOME"] = p.JavaHomeBuild;
        var child = Proc.Disparar(psi);
        return await r.ExecutarProcessoBuild(nome, child, res, console, filtrar: true).ConfigureAwait(false);
    };

    /// <summary>
    /// Classpath + compilação só do que mudou + jar de classpath. <paramref name="forcar"/> (Build): regera o
    /// classpath e compila a cadeia inteira (-am). Devolve o caminho do jar de classpath.
    /// </summary>
    public static async Task<string> PrepararJava(Runner r, string nome, Perfil p, bool forcar, bool semCompilar, bool console, Reserva? res = null)
    {
        var rodar = RodarManutencao(r, nome, p, console, res);
        var c = await JavaApp.ResolverClasspath(p, rodar, l => r.Log(nome, l), forcar).ConfigureAwait(false);
        string Rel(string d) => Config.Barra(Path.GetRelativePath(c.Raiz, d));
        var compilou = false;
        if (semCompilar) r.Log(nome, "[pit] compilação desligada: roda com o que já está em target/classes");
        else
        {
            List<string> velhos = forcar ? [] : JavaApp.Desatualizados(c.ModulosRepo);
            if (forcar || velhos.Count > 0)
            {
                List<string> alvo = forcar ? [Rel(p.Modulo)] : velhos.Select(Rel).ToList();
                r.Log(nome, "[pit] compilando " + (forcar
                    ? "a cadeia inteira de " + alvo[0] + " (Build)"
                    : velhos.Count + " módulo(s) com fonte mais novo que as classes: " + string.Join(", ", alvo)));
                var t0 = Agora.Ms;
                var code = await rodar(Maven.Comando(p) + Maven.FlagOffline + " -B -ntp compile -pl " + string.Join(",", alvo) + (forcar ? " -am" : ""), c.Raiz).ConfigureAwait(false);
                if (code != 0)
                    throw new ErroRunner("compilação falhou (código " + code + ")" +
                        (forcar ? "" : "; se faltar símbolo de outro módulo, rode o Build (compila a cadeia inteira)"));
                r.Log(nome, "[pit] compilado em " + Agora.Duracao(Agora.Ms - t0));
                compilou = true;
            }
            else r.Log(nome, "[pit] classes em dia (" + c.ModulosRepo.Count + " módulos conferidos), sem compilar");
        }
        var jar = Path.Combine(p.Cache, "classpath.jar");
        JavaApp.GravarJarClasspath(jar, c.Entradas);
        if (compilou) Servido.Registrar(p, "build");
        return jar;
    }

    /// <summary>
    /// Pacote do perfil "zip": extrai o zip (se preciso), acha o jar e a pasta de trabalho e copia a conf sem
    /// sobrescrever (o app pode gravar nela). Pacote .jar roda de onde está. Devolve (jar, pasta de trabalho).
    /// </summary>
    public static (string Jar, string Trabalho) PrepararZip(Runner r, string nome, Perfil p, bool forcar, Reserva? res)
    {
        string raiz, jar;
        if (p.Extracao == "")
        {
            jar = p.Pacote;
            raiz = Path.GetDirectoryName(jar)!;
            if (forcar) r.Log(nome, "[pit] pacote é um .jar: nada para extrair");
        }
        else
        {
            if (!Pacote.Extrair(p.Pacote, p.Extracao, l => r.Log(nome, l), () => res?.Cancelado == true, forcar))
                r.Log(nome, "[pit] pacote já extraído em " + p.Extracao);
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
            r.Log(nome, "[pit] conf " + p.ConfApp + " -> " + destino + ": " + (n > 0 ? n + " arquivo(s) novo(s)" : "já estava lá (não sobrescreve)"));
        }
        return (jar, trabalho);
    }

    // ---------------------------------------------------------------- build, sync e status

    public override string TravadoPeloProcesso(Perfil p) => p.Tipo == TipoPerfil.Zip
        ? " (o java em execução usa os jars da pasta extraída)"
        : " (o java em execução usa o classpath.jar)";

    // o app Java não tem porta HTTP: o build só é recusado pelo pit.pid
    public override bool SondaPortaNoBuild => false;

    public override void ValidarBuild(Perfil p)
    {
        if (p.EhZip) Validar(p);
        else Maven.Validar(p);
    }

    // pacote pronto: não há o que compilar; o Build extrai de novo (descarta o que o app gravou na extração)
    public override async Task Construir(Runner r, string nome, Perfil p, Reserva res, bool console)
    {
        if (p.EhZip) await Task.Run(() => PrepararZip(r, nome, p, true, res)).ConfigureAwait(false);
        else await PrepararJava(r, nome, p, true, false, console, res).ConfigureAwait(false);
    }

    protected override string MotivoSemSync(Perfil p) =>
        p.EhZip ? SemSyncPacote : "sync é do Tomcat (war exploded); aplicação Java roda direto do target/classes";

    public override Task<DetalheStatus> Status(Perfil p, ContextoStatus c)
    {
        // sem porta: "em uso" = processo do runner rodando, ou o pid gravado (pit up / outra instância)
        var externo = c.Externo(p, true);
        return Task.FromResult(new DetalheStatus
        {
            PortaDebug = p.PortaDebug, MainClass = p.EhZip ? null : p.MainClass,
            Pacote = p.EhZip ? p.Pacote : null,
            EmUso = c.RodandoNoRunner || externo != null,
            Externo = externo,
        });
    }

    // ---------------------------------------------------------------- parada

    public override PlanoParada PlanoParada(Runner r, string nome, Perfil p, Execucao? e) => new PlanoJava(r, nome, p, e);

    /// <summary>
    /// Sem porta de shutdown: pede para fechar (Windows: taskkill sem /F manda WM_CLOSE às janelas, igual ao X da
    /// janela; Linux: SIGTERM, que roda os shutdown hooks da JVM); depois de STOP_TIMEOUT_SEG, força. Kill forçado
    /// pula a finalização do app.
    /// </summary>
    sealed class PlanoJava(Runner r, string nome, Perfil p, Execucao? e) : PlanoParada
    {
        readonly int timeoutSeg = r.TimeoutParadaSeg;
        List<PidArquivo.EntradaArvore> ativos = [];
        int pid;

        public override Task<bool> Preparar()
        {
            ativos = PidArquivo.ResolverAtivos(p);
            if (e != null) pid = e.Child.Id;
            else
            {
                if (ativos.Count == 0) return Task.FromResult(false);
                pid = PidArquivo.EscolherPrincipal(ativos, PidArquivo.Ler(p)?.Pid).Pid;
            }
            return Task.FromResult(true);
        }

        public override string MensagemParando =>
            "[pit] parando (" + (So.Windows ? "fechando as janelas" : "SIGTERM") + " do pid " + pid + ")...";

        public override Task Sinalizar()
        {
            r.EncerrarProcesso(pid, false);
            foreach (var item in ativos)
                if (item.Pid != pid) r.EncerrarProcesso(item.Pid, false);
            return Task.CompletedTask;
        }

        bool Vivo() => (e != null && r.Em(nome)?.Child == e.Child) || PidArquivo.ResolverAtivos(p).Count > 0;
        public override Task<bool> NoAr() => Task.FromResult(Vivo());

        public override TimeSpan Prazo => TimeSpan.FromSeconds(timeoutSeg);
        public override TimeSpan Sonda => Tempos.SondaParadaJava;

        public override Task<bool> Forcar()
        {
            var paraMatar = PidArquivo.ResolverAtivos(p);
            if (e != null && r.Em(nome)?.Child == e.Child && paraMatar.All(x => x.Pid != e.Child.Id))
                paraMatar.Add(new PidArquivo.EntradaArvore(e.Child.Id, So.TentarInicio(e.Child.Id), PidArquivo.NomeProcessoSeguro(e.Child)));
            var listaPids = paraMatar.Count > 0 ? string.Join(", ", paraMatar.Select(x => x.Pid)) : pid.ToString();
            r.Log(nome, "[pit] não fechou em " + timeoutSeg + "s (diálogo aberto?), matando a árvore do processo " + listaPids);
            if (paraMatar.Count > 0)
                foreach (var item in paraMatar) r.EncerrarProcesso(item.Pid, true);
            else
                r.EncerrarProcesso(pid, true);
            return Task.FromResult(true);
        }

        public override Task Finalizar() => r.FinalizarParada(nome, p, PidArquivo.ResolverAtivos(p), checarPorta: false);
    }
}
