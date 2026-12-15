using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>Tipos "tomcat" (WARs explodidos dos projetos Maven) e "war" (WAR pronto de uma release, sem compilar).</summary>
internal sealed class EstrategiaTomcat : EstrategiaPerfil
{
    public static readonly EstrategiaTomcat Instancia = new();

    // ---------------------------------------------------------------- iniciar

    public override async Task Iniciar(Runner r, string nome, Perfil p, bool debug, bool semCompilar)
    {
        var res = r.Reservar(nome, debug ? TipoExecucao.Debug : TipoExecucao.Tomcat);
        var segundoPlano = false;
        try
        {
            Tomcat.ValidarProntoUrl(p);
            await ChecarLivre(p, debug).ConfigureAwait(false);
            await r.ExecutarAntesDeSubir(nome, p, res).ConfigureAwait(false);
            Runner.ChecarCancelado(res, "subida cancelada");
            var precisaExtrairWar = p.EhWar && p.Artefatos.Any(a => !Pacote.Extraido(a.Extracao));
            if (precisaExtrairWar) ValidarWar(p);
            var vaiPrepararMaven = !p.EhWar && p.PrepararAoIniciar && !semCompilar && p.Artefatos.Count > 0;
            if (vaiPrepararMaven) Maven.Validar(p);
            Tomcat.ValidarPreRequisitos(p, exigirDocBase: !precisaExtrairWar && !vaiPrepararMaven);

            if (precisaExtrairWar)
            {
                // war ainda não extraído (primeira subida, versão nova): leva de segundos a minutos, segue em segundo
                // plano como a compilação do app Java. Stop no meio cancela entre um arquivo e outro
                segundoPlano = true;
                var t0 = Agora.Ms;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        PrepararWar(r, nome, p, false, res);
                        Runner.ChecarCancelado(res, "subida cancelada");
                        await ChecarLivre(p, debug).ConfigureAwait(false);
                        Subir(r, nome, p, debug, res);
                    }
                    catch (Exception ex) { r.FalharSubida(nome, ex, t0); }
                    finally { r.Liberar(nome, res); }
                });
                return;
            }
            // Projeto Maven: Iniciar verifica a validade do último build e só executa Maven quando necessário.
            // O fluxo é assíncrono para a interface continuar responsiva durante o package.
            if (vaiPrepararMaven)
            {
                segundoPlano = true;
                var inicio = Agora.Ms;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        r.Log(nome, "[pit] verificando alterações e artefatos do projeto...");
                        if (!PreparacaoTomcat.Atualizado(p))
                        {
                            r.Log(nome, "[pit] preparando Maven (build completo configurado, com tarefas especiais)...");
                            PreparacaoTomcat.Invalidar(p);
                            await r.BuildArtefatos(nome, res, false).ConfigureAwait(false);
                            Runner.ChecarCancelado(res, "subida cancelada após Maven");
                            try { PreparacaoTomcat.Registrar(p); }
                            catch (Exception ex) { r.Log(nome, "[pit] AVISO cache do build não gravado: " + ex.Message); }
                            Servido.Registrar(p, "build");
                        }
                        else r.Log(nome, "[pit] fontes e artefatos sem alterações; pulando Maven");
                        Runner.ChecarCancelado(res, "subida cancelada");
                        await ChecarLivre(p, debug).ConfigureAwait(false);
                        r.Log(nome, "[pit] preparação concluída em " + Agora.Duracao(Agora.Ms - inicio));
                        Subir(r, nome, p, debug, res);
                    }
                    catch (Exception ex) { r.FalharSubida(nome, ex, inicio, "ERRO preparação: "); }
                    finally { r.Liberar(nome, res); }
                });
                return;
            }
            Subir(r, nome, p, debug, res);
        }
        finally { if (!segundoPlano) r.Liberar(nome, res); }   // com o processo acoplado, estado[] passa a cobrir o perfil
    }

    /// <summary>
    /// No terminal: valida URL de prontidão, portas e pré-requisitos antes do build, executa o build se pedido,
    /// recheca as portas, extrai o war que falta, prepara a base e sobe o catalina. Ctrl+C só espera o Tomcat sair.
    /// </summary>
    public override async Task<int> IniciarNoConsole(Runner r, string nome, Perfil p, OpcoesConsole o, CancellationToken parar)
    {
        var prontidao = Tomcat.ValidarProntoUrl(p);
        await r.ExecutarAntesDeSubir(nome, p, null, parar).ConfigureAwait(false);
        await ChecarLivre(p, o.Debug).ConfigureAwait(false);   // a mesma da tela: HTTP, shutdown, debug, JMX, AJP (antes do build)
        if (p.EhWar) ValidarWar(p);
        Tomcat.ValidarPreRequisitos(p, exigirDocBase: !o.Build && !p.EhWar);
        if (o.Build)
        {
            await r.Build(nome, console: true).ConfigureAwait(false);
            await ChecarLivre(p, o.Debug).ConfigureAwait(false);
        }
        if (p.EhWar) PrepararWar(r, nome, p, false, null);     // war ainda não extraído
        foreach (var x in Tomcat.PrepararBase(p)) Console.WriteLine("[pit] " + x.Contexto + " -> " + x.DocBase);
        if (o.Desacoplar)
        {
            var arquivoLog = LogArquivoComando.ReservarArquivoEm(Path.Combine(p.Base, "logs"), "pit-detach*.log", "pit-detach-");
            var proc = Tomcat.CatalinaDesacoplado(p, o.Debug ? "jpda run" : "run", o.Debug, arquivoLog);
            PidArquivo.Gravar(p, proc);
            r.EmitirAvisoMuitosPerfis(nome);
            AvisarAposProntoNoConsole(p, desacoplar: true, suportaProntoUrl: true);
            return await ConcluirDesacopladoAsync(
                p, proc, arquivoLog,
                portaPronto: p.Porta > 0 ? p.Porta : null,
                prontoRe: new Regex("Server startup in", RegexOptions.None, TimeSpan.FromMilliseconds(200)),
                parar: parar).ConfigureAwait(false);
        }
        var child = Tomcat.Catalina(p, o.Debug ? "jpda run" : "run", o.Debug, redirecionar: false);
        PidArquivo.Gravar(p, child);
        r.EmitirAvisoMuitosPerfis(nome);
        using var cancelamento = CancellationTokenSource.CreateLinkedTokenSource(parar);
        var pronto = prontidao == null ? null : Tomcat.AguardarPronto(child, prontidao, cancelamento.Token);
        if (pronto == null)
        {
            AvisarAposProntoNoConsole(p, desacoplar: false, suportaProntoUrl: true);
            return await AguardarSaida(child).ConfigureAwait(false);
        }
        var saida = child.WaitForExitAsync();
        Task? tarefaAposPronto = null;
        try
        {
            if (await Task.WhenAny(pronto, saida).ConfigureAwait(false) == pronto)
            {
                if (await pronto.ConfigureAwait(false) is long ms)
                {
                    Console.WriteLine("[pit] pronto em " + Agora.Duracao(ms) + " (" + prontidao + ")");
                    if (p.AposPronto != "" && !child.HasExited && !cancelamento.IsCancellationRequested)
                        tarefaAposPronto = AposPronto.Executar(p.AposPronto, AposPronto.PastaDe(p), AposPronto.AmbienteDe(p),
                            Console.WriteLine, r.EncerrarProcesso, null, cancelamento.Token, r.TimeoutAposPronto);
                }
                await saida.ConfigureAwait(false);
            }
            else
            {
                cancelamento.Cancel();
                await pronto.ConfigureAwait(false);
            }
        }
        finally
        {
            cancelamento.Cancel();
            if (tarefaAposPronto != null) await tarefaAposPronto.ConfigureAwait(false);
        }
        return child.ExitCode;
    }

    static void Subir(Runner r, string nome, Perfil p, bool debug, Reserva res)
    {
        var prontidao = Tomcat.ValidarProntoUrl(p);
        var pub = Tomcat.PrepararBase(p);
        r.Log(nome, "[pit] base " + p.Base);
        foreach (var x in pub) r.Log(nome, "[pit] " + x.Contexto + " -> " + x.DocBase + " [" + x.Modo + "]");
        r.Log(nome, "[pit] http " + p.Porta + " | shutdown " + p.PortaShutdown + (debug ? " | debug " + p.PortaDebug : "") +
                    (p.PortaJmx is int pj ? " | jmx " + pj : "") + (p.PortaAjp is int pa ? " | ajp " + pa : ""));
        Runner.ChecarCancelado(res, "subida cancelada");
        var child = Tomcat.Catalina(p, debug ? "jpda run" : "run", debug, redirecionar: true);
        PidArquivo.Gravar(p, child);
        var reg = Execucao.Nova(child, debug ? TipoExecucao.Debug : TipoExecucao.Tomcat, p, new Regex("Server startup in"),
            debug: debug, prontidaoHttp: prontidao);
        _ = r.Acoplar(nome, reg);
        if (!p.EhWar && p.SyncAutomatico)
        {
            try
            {
                reg.SyncWatcher = new ObservadorSync(p, () =>
                {
                    if (r.Em(nome) != reg) return;
                    try { r.Sync(nome, automatico: true); }
                    catch (Exception ex) { r.Log(nome, "[pit] ERRO sync automático: " + ex.Message); }
                });
                r.Log(nome, "[pit] sync automático ativo (alterações de recursos e classes compiladas)");
            }
            catch (Exception ex) { r.Log(nome, "[pit] AVISO sync automático indisponível: " + ex.Message); }
        }
    }

    protected override async Task ChecarPortasExtras(Perfil p)
    {
        // shutdown ocupado: o Tomcat subiria e cairia logo em seguida (StandardServer.await não consegue escutar)
        if (await Proc.PortaOcupada(p.PortaShutdown).ConfigureAwait(false)) throw new ErroRunner("porta de shutdown " + p.PortaShutdown + " em uso (outro Tomcat no ar?)");
        if (p.PortaJmx is int j && await Proc.PortaOcupada(j).ConfigureAwait(false)) throw new ErroRunner("porta JMX " + j + " em uso");
        if (p.PortaAjp is int a && await Proc.PortaOcupada(a).ConfigureAwait(false)) throw new ErroRunner("porta AJP " + a + " em uso");
    }

    // ---------------------------------------------------------------- pacote pronto (tipo "war")

    public static void ValidarWar(Perfil p)
    {
        if (p.Artefatos.Count == 0) throw new ErroRunner("perfil " + p.Nome + ": nenhum war marcado (aba Pacotes)");
        foreach (var a in p.Artefatos)
            if (a.War == "" || !File.Exists(a.War)) throw new ErroRunner("perfil " + p.Nome + ": war não encontrado: " + a.War);
    }

    /// <summary>Extrai os wars que faltam (ou todos, com <paramref name="forcar"/>: o Build do perfil "war").</summary>
    public static void PrepararWar(Runner r, string nome, Perfil p, bool forcar, Reserva? res)
    {
        ValidarWar(p);
        foreach (var a in p.Artefatos)
        {
            Runner.ChecarCancelado(res, "extração cancelada antes de " + a.Contexto);
            if (!Pacote.Extrair(a.War!, a.Extracao, l => r.Log(nome, l), () => res?.Cancelado == true, forcar))
                r.Log(nome, "[pit] " + a.Contexto + ": war já extraído em " + a.Extracao);
        }
    }

    // ---------------------------------------------------------------- build, sync e preparar

    public override string TravadoPeloProcesso(Perfil p) => " (o Tomcat em execução usa os jars de WEB-INF/lib)";

    public override void ValidarBuild(Perfil p)
    {
        if (p.EhWar) { ValidarWar(p); return; }
        if (!p.Artefatos.Any(a => !string.IsNullOrEmpty(a.Build)))
            throw new ErroRunner("nenhum artefato ativo com comando de build");
        Maven.Validar(p);
    }

    public override async Task Construir(Runner r, string nome, Perfil p, Reserva res, bool console)
    {
        // pacote pronto: não há o que compilar; o Build extrai de novo (descarta o que o app gravou na extração)
        if (p.EhWar)
        {
            await Task.Run(() => PrepararWar(r, nome, p, true, res)).ConfigureAwait(false);
            return;
        }
        var alvos = p.Artefatos.Where(a => !string.IsNullOrEmpty(a.Build)).ToList();
        if (alvos.Count == 0) throw new ErroRunner("nenhum artefato ativo com comando de build");
        var t0 = Agora.Ms;
        for (var i = 0; i < alvos.Count; i++)
        {
            var a = alvos[i];
            // Stop entre um artefato e outro: não há Maven para derrubar, só a reserva marcada
            Runner.ChecarCancelado(res, "build cancelado antes de " + a.Contexto + "; artefatos seguintes não rodaram");
            r.Log(nome, "[pit] build " + (i + 1) + "/" + alvos.Count + " " + a.Contexto + ": " + a.Build + "  (em " + a.Repo + ")");
            var psi = So.Linha(Maven.Linha(p, a.Build!), a.Repo, !console, Encoding.UTF8);
            psi.Environment["JAVA_HOME"] = p.JavaHome;
            var child = Proc.Disparar(psi);
            var ta = Agora.Ms;
            int code;
            using (new Timer(_ => r.Log(nome, "[pit] build " + a.Contexto + " rodando... " + Agora.Duracao(Agora.Ms - ta)), null, Tempos.AvisoBuildMs, Tempos.AvisoBuildMs))
            {
                try
                {
                    code = await r.ExecutarProcessoBuild(nome, child, res, console, filtrar: true).ConfigureAwait(false);
                }
                catch (ErroRunner ex) when (ex.Cancelado)
                {
                    throw new ErroRunner("build cancelado em " + a.Contexto + "; artefatos seguintes não rodaram") { Cancelado = true };
                }
            }
            r.Log(nome, "[pit] build " + a.Contexto + " levou " + Agora.Duracao(Agora.Ms - ta));
            if (code != 0) throw new ErroRunner("build falhou em " + a.Contexto + " (código " + code + ")");
        }
        r.Log(nome, "[pit] build ok em " + Agora.Duracao(Agora.Ms - t0));
    }

    // só o Tomcat de projetos (não o war pronto) guarda o cache do build
    public override void AoConcluirBuild(Runner r, string nome, Perfil p)
    {
        if (p.Tipo != TipoPerfil.Tomcat) return;
        try { PreparacaoTomcat.Registrar(p); }
        catch (Exception ex) { r.Log(nome, "[pit] AVISO cache do build não gravado: " + ex.Message); }
    }

    public override void AoFalharBuild(Runner r, string nome, Perfil p)
    {
        if (p.Tipo == TipoPerfil.Tomcat) PreparacaoTomcat.Invalidar(p);
    }

    protected override string MotivoSemSync(Perfil p) => SemSyncPacote;

    public override int Sync(Runner r, string nome, Perfil p, bool automatico = false)
    {
        if (p.EhWar) throw new ErroRunner(SemSyncPacote);
        lock (r.TravaSync(nome))
        {
            var total = 0;
            var houveFalha = false;
            foreach (var a in p.Artefatos)
                foreach (var s in a.Sync)
                {
                    var (copiados, excluidos, falhas) = SyncTomcat.Executar(p, a, s);
                    if (falhas.Count > 0) houveFalha = true;
                    if (copiados > 0 || excluidos > 0 || falhas.Count > 0)
                    {
                        r.Log(nome, "[pit] sync " + a.Contexto + " " + s.De + " -> " +
                            (s.Para == "" ? "." : s.Para) + ": " + copiados + " atualizado(s), " +
                            excluidos + " removido(s)" + (falhas.Count > 0 ? ", " + falhas.Count + " falha(s)" : ""));
                        foreach (var f in falhas.Take(10)) r.Log(nome, "[pit]   " + f);
                    }
                    total += copiados + excluidos;
                }
            if (!houveFalha && p.Artefatos.Count > 0 && (!automatico || total > 0))
                Servido.Registrar(p, "sync");
            return total;
        }
    }

    public override List<Publicado> Preparar(Perfil p) => Tomcat.PrepararBase(p);

    // ---------------------------------------------------------------- status

    public override async Task<DetalheStatus> Status(Perfil p, ContextoStatus c)
    {
        var portaAberta = await Proc.PortaOcupada(p.Porta).ConfigureAwait(false);
        var externo = c.Externo(p, portaAberta);
        return new DetalheStatus
        {
            Porta = p.Porta, PortaDebug = p.PortaDebug, Url = p.Url,
            Pacote = p.EhWar ? string.Join("; ", p.Artefatos.Select(a => a.War)) : null,
            EmUso = c.RodandoNoRunner || externo != null || portaAberta,
            Externo = externo,
            // perfil "war": o war no lugar do repo (a tela casa o cartão por ele)
            Artefatos = p.Artefatos.Select(a => new StatusArtefato(a.War ?? a.Repo, a.Modulo, a.Contexto, Tomcat.ResolverDocBase(a))).ToList(),
        };
    }

    // ---------------------------------------------------------------- parada

    public override PlanoParada PlanoParada(Runner r, string nome, Perfil p, Execucao? e) => new PlanoTomcat(r, nome, p, e);

    /// <summary>
    /// Subiu pelo terminal (pit up), por outra instância ou o wrapper morreu antes da JVM: identifica a árvore via
    /// processo local, pit.pid, pit.arvore e -Dcatalina.base da base do perfil. Sem nenhum processo com ownership
    /// confirmado, nunca envia stop para porta de outro Tomcat (ex.: IntelliJ).
    /// </summary>
    sealed class PlanoTomcat(Runner r, string nome, Perfil p, Execucao? e) : PlanoParada
    {
        readonly Dictionary<int, PidArquivo.EntradaArvore> conhecidos = new();
        readonly int timeoutSeg = r.TimeoutParadaSeg;
        List<PidArquivo.EntradaArvore> iniciais = [];
        int? pidStop;
        Process? stop;
        bool enviouGracioso;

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
                long? inicioChild = null;
                try
                {
                    if (!e.Child.HasExited && So.ProcessoVivo(e.Child.Id))
                    {
                        inicioChild = So.TentarInicio(e.Child.Id);
                        conhecidos[e.Child.Id] = new PidArquivo.EntradaArvore(e.Child.Id, inicioChild, PidArquivo.NomeProcessoSeguro(e.Child));
                    }
                }
                catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* o processo acoplado saiu agora: os descendentes abaixo cobrem o resto */ }
                inicioChild ??= conhecidos.TryGetValue(e.Child.Id, out var prevChild) ? prevChild.Inicio : null;
                foreach (var d in PidArquivo.DescendentesVivos(e.Child.Id, arvore, inicioChild))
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
                foreach (var d in PidArquivo.DescendentesVivos(v.Pid, arvore, v.Inicio))
                {
                    if (ignorar != null && ignorar.Contains(d.Pid)) continue;
                    conhecidos[d.Pid] = d;
                    if (vivos.All(x => x.Pid != d.Pid)) vivos.Add(d);
                }
            }
            return vivos;
        }

        public override Task<bool> Preparar()
        {
            iniciais = ColetarVivos();
            if (e == null && iniciais.Count == 0)
            {
                r.Log(nome, "[pit] " + nome + " não está no ar pelo runner (sem processo nem pit.pid vivo): stop não enviado");
                return Task.FromResult(false);
            }
            return Task.FromResult(true);
        }

        public override string MensagemParando
        {
            get
            {
                var pids = iniciais.Select(x => x.Pid).Distinct().ToList();
                return pids.Count > 0 ? "[pit] parando (pid " + string.Join(", ", pids) + ")..." : "[pit] parando...";
            }
        }

        public override Task Sinalizar()
        {
            if (Ferramentas.Valida(Ferramenta.Tomcat, p.Home))
            {
                try
                {
                    stop = Tomcat.Catalina(p, "stop", false, redirecionar: true);
                    pidStop = stop.Id;
                    r.Encaminhar(nome, stop, null);
                }
                catch (Exception ex)
                {
                    r.Log(nome, "[pit] AVISO falha ao executar catalina stop: " + ex.Message);
                }
            }
            if (stop == null)
            {
                enviouGracioso = true;
                foreach (var v in iniciais) r.EncerrarProcesso(v.Pid, false);
            }
            return Task.CompletedTask;
        }

        bool AcopladoVivo() => e != null && r.Em(nome)?.Child == e.Child;

        public override async Task<bool> NoAr()
        {
            if (AcopladoVivo()) return true;
            if (ColetarVivos().Count > 0) return true;
            if (p.Porta > 0 && await Proc.PortaOcupada(p.Porta).ConfigureAwait(false)) return true;
            return false;
        }

        public override TimeSpan Prazo => TimeSpan.FromSeconds(timeoutSeg);
        public override TimeSpan Sonda => Tempos.SondaParadaTomcat;

        // o catalina stop falhou (código != 0): cai para o sinal gracioso direto nos processos
        public override Task AoEsperar()
        {
            if (!enviouGracioso && stop is { HasExited: true } && stop.ExitCode != 0)
            {
                enviouGracioso = true;
                foreach (var v in ColetarVivos()) r.EncerrarProcesso(v.Pid, false);
            }
            return Task.CompletedTask;
        }

        public override Task<bool> Forcar()
        {
            var vivosParaMatar = ColetarVivos();
            if (vivosParaMatar.Count == 0) return Task.FromResult(false);
            var listaPids = string.Join(", ", vivosParaMatar.Select(x => x.Pid));
            r.Log(nome, "[pit] não parou em " + timeoutSeg + "s, matando a árvore do processo " + listaPids);
            foreach (var v in vivosParaMatar) r.EncerrarProcesso(v.Pid, true);
            return Task.FromResult(true);
        }

        public override async Task Finalizar()
        {
            if (stop != null)
            {
                try { if (!stop.HasExited) So.Encerrar(stop.Id, true); }
                catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* a JVM do "catalina stop" já saiu */ }
                stop.Dispose();
                pidStop = null;
            }
            await r.FinalizarParada(nome, p, ColetarVivos(), checarPorta: true).ConfigureAwait(false);
        }
    }
}
