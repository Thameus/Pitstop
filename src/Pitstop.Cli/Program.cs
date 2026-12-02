using System.Runtime.InteropServices;
using System.Text;
using Pitstop;
using Pitstop.Cli;

// pit — linha de comando do Pitstop (pit.cmd no Windows, ./pit no Linux, na raiz):
//   pit ui [porta]                      tela web em http://localhost:9999 (fechar o console para tudo)
//   pit up <perfil> [--debug] [--build] [--detach|-d] sobe no terminal (ou em segundo plano com --detach)
//        [--sem-compilar]              app Java: não compila antes (roda o target/classes como está)
//   pit down <perfil>                   mesmo Stop da tela
//   pit build <perfil> [--forcar|-f] [--reiniciar|-r] build dos artefatos ativos (recusa se no ar)
//   pit sync <perfil>                   copia estáticos/classes para a pasta explodida
//   pit status                          perfis, NO AR/parado, docBase resolvido
//   pit projetos                        repositórios e módulos war encontrados

// console do Windows em cp850/cp1252: sem o provedor o .NET não tem essas páginas de código
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

try
{
    return await Cli.Rodar(args);
}
catch (Exception e)
{
    Console.Error.WriteLine("[pit] ERRO " + e.Message);
    return 1;
}

static class Cli
{
    public static async Task<int> Rodar(string[] argv)
    {
        var cmd = argv.ElementAtOrDefault(0);
        var nome = argv.Skip(1).FirstOrDefault(a => !a.StartsWith('-'));
        bool Flag(string f) => argv.Contains(f);
        if (cmd is null or "-h" or "--help" or "/?") { Ajuda(); return cmd is null ? 1 : 0; }
        if (cmd is "--version" or "-v" or "-V" or "--versao" or "version")
        {
            Console.WriteLine(Versao());
            return 0;
        }
        if (cmd == "mcp") return await Mcp.Rodar();
        if (cmd == "capabilities")
        {
            Console.WriteLine(Mcp.CatalogoJson());
            return 0;
        }
        // Opções ou comandos desconhecidos falham antes de exigir perfil ou iniciar o Runner.
        if (cmd is not ("ui" or "projetos" or "ajustes" or "status" or "remover" or "remove"
            or "logs" or "build" or "sync" or "down" or "stop" or "restart" or "up" or "start"))
        {
            var tipo = cmd.StartsWith('-') ? "opção desconhecida" : "comando desconhecido";
            throw new ErroRunner($"{tipo}: {cmd}. Use 'pit --help' para ver os comandos disponíveis.");
        }
        var runner = new Runner();

        if (cmd == "ui") return await Tela(runner, int.TryParse(nome, out var pt) ? pt : Env.Num("RUNNER_PORTA", 9999));

        // no terminal o log vai direto para o console
        runner.Logs.Direto = Console.WriteLine;

        if (cmd == "projetos")
        {
            foreach (var pr in Projetos.Listar())
            {
                Console.WriteLine(pr.Nome + "  (" + pr.Artefatos.Count + " war)");
                foreach (var a in pr.Artefatos)
                    Console.WriteLine("    " + (a.Modulo == "" ? "." : a.Modulo) + "  " + a.Contexto + "  " + (a.DocBase ?? "(sem pasta explodida)"));
            }
            return 0;
        }
        if (cmd == "ajustes")
        {
            Console.WriteLine("raiz:   " + Raiz.Dir);
            Console.WriteLine(".env:   " + Env.Arquivo + (File.Exists(Env.Arquivo) ? "" : "  (não existe: abra o Pitstop para o assistente)"));
            Console.WriteLine("perfis: " + Config.Arquivo);
            foreach (var (k, v) in Ajustes.Ler()) Console.WriteLine("  " + k.PadRight(18) + (v == "" ? "(padrão)" : v));
            return 0;
        }
        if (cmd == "status")
        {
            var status = await runner.Status();
            if (Flag("--json"))
            {
                Console.WriteLine(JsonAux.Serializar(status.Select(s => new
                {
                    nome = s.Nome,
                    tipo = s.Tipo,
                    porta = s.Porta,
                    portaDebug = s.PortaDebug,
                    emUso = s.EmUso,
                    pid = s.Execucao?.Pid,
                    memoriaBytes = s.Execucao?.MemoriaBytes,
                    estadoMemoria = s.Execucao?.EstadoMemoria ?? "semPid",
                    @base = s.Base,
                    falha = s.Execucao?.Falha ?? s.Ultimo?.Falha,
                    linhaFalha = s.Execucao?.LinhaFalha ?? s.Ultimo?.LinhaFalha,
                    motivo = s.Execucao?.Motivo ?? s.Ultimo?.Motivo
                })));
                return 0;
            }
            foreach (var s in status)
            {
                var motivo = s.Execucao?.Motivo ?? s.Ultimo?.Motivo;
                Console.WriteLine((s.EmUso ? "NO AR " : "parado") + "  " + s.Nome +
                    s.Tipo switch
                    {
                        "java" => "  [java] " + (s.MainClass ?? s.Pacote),
                        "npm" => "  [npm] " + s.Script + "  :" + s.Porta + "  " + s.Url,
                        "comando" => "  [comando] " + (s.Comando ?? "") + (s.Porta is int pc ? "  :" + pc : ""),
                         _ => "  :" + s.Porta + "  " + s.Url,
                      } + (s.Execucao is { Pid: > 0 } ? "  pid " + s.Execucao.Pid : "") +
                      (MemoriaTexto(s.Execucao) is { Length: > 0 } ram ? "  " + ram : "") + (motivo != null ? "  motivo: " + motivo : ""));
                foreach (var a in s.Artefatos)
                    Console.WriteLine("          " + a.Contexto + " -> " + (a.DocBase ?? "(sem pasta explodida)"));
            }
            return 0;
        }
        // A flag precisa ser tratada antes de interpretar o segundo argumento como nome de perfil:
        // `pit down --todos` percorre a configuração, não procura um perfil chamado --todos.
        if ((cmd is "down" or "stop") && Flag("--todos"))
        {
            await runner.PararTodos(Config.NomesPerfis(Config.Ler()));
            return 0;
        }
        if (nome == null) throw new ErroRunner($"informe o perfil. Ex.: pit {cmd} meu-tomcat");
        if (cmd is "remover" or "remove")
        {
            var flagDesconhecida = argv.Skip(1).FirstOrDefault(a =>
                a.StartsWith('-') && a is not ("--apagar-base" or "--com-base" or "-b"));
            if (flagDesconhecida != null)
                throw new ErroRunner($"opção desconhecida para {cmd}: {flagDesconhecida}. Use 'pit --help' para ver as opções disponíveis.");
            var apagarBase = Flag("--apagar-base") || Flag("--com-base") || Flag("-b");
            var resultado = await Task.Run(() => runner.Remover(nome, Config.Versao(), apagarBase));
            Console.WriteLine($"[pit] perfil '{nome}' removido com sucesso.");
            if (resultado.BaseApagada != null)
                Console.WriteLine($"[pit] pasta da base apagada: {resultado.BaseApagada}");
            else if (apagarBase)
                Console.WriteLine("[pit] pasta da base não existia no disco.");
            return 0;
        }
        var p = Config.LerPerfil(Config.Ler(), nome);

        if (cmd == "logs")
        {
            if (!p.EhComando && !p.EhTomcat) throw new ErroRunner("logs persistidos estão disponíveis para perfis Comando e Tomcat");
            var linhas = p.EhComando ? LogArquivoComando.LerUltimo(p, Config.ReplayMax) : Tomcat.LerUltimoLog(p, Config.ReplayMax);
            foreach (var l in linhas) Console.WriteLine(l);
            return 0;
        }

        switch (cmd)
        {
            case "build":
            {
                var flagDesconhecida = argv.Skip(1).FirstOrDefault(a =>
                    a.StartsWith('-') && a is not ("--forcar" or "-f" or "--reiniciar" or "-r" or "--debug" or "--sem-compilar"));
                if (flagDesconhecida != null)
                    throw new ErroRunner($"opção desconhecida para build: {flagDesconhecida}. Use 'pit --help' para ver as opções disponíveis.");
                var forcar = Flag("--forcar") || Flag("-f");
                var reiniciar = Flag("--reiniciar") || Flag("-r");
                if (forcar && reiniciar)
                    throw new ErroRunner("não é possível combinar --forcar (-f) com --reiniciar (-r)");
                if (reiniciar)
                {
                    if (p.EhComando) throw new ErroRunner("perfil Comando não tem Build");
                    if (PidArquivo.ResolverPrincipal(p) != null)
                        await runner.Parar(nome);
                    await runner.Build(nome, console: true);
                    p = Config.LerPerfil(Config.Ler(), nome);
                    return await Up(runner, p, Flag("--debug"), build: false, Flag("--sem-compilar"));
                }
                await runner.Build(nome, console: true, forcar: forcar);
                return 0;
            }
            case "sync":
                runner.Sync(nome);
                return 0;
            case "down":
            case "stop":
                await runner.Parar(nome);
                return 0;
            case "restart":
                ValidarFlagsUp(cmd, argv);
                await runner.Parar(nome);
                p = Config.LerPerfil(Config.Ler(), nome);
                return await Up(runner, p, Flag("--debug"), Flag("--build"), Flag("--sem-compilar"), Flag("--detach") || Flag("-d"));
            case "up":
            case "start":
                ValidarFlagsUp(cmd, argv);
                return await Up(runner, p, Flag("--debug"), Flag("--build"), Flag("--sem-compilar"), Flag("--detach") || Flag("-d"));
            default:
                throw new ErroRunner($"comando desconhecido: {cmd}. Use 'pit --help' para ver os comandos disponíveis.");
        }
    }

    static string Versao() => typeof(Cli).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}"
        : "0.0.0";

    static string MemoriaTexto(StatusExecucao? exec) => exec == null ? "" : exec.MemoriaBytes is long bytes
        ? "RAM: " + (bytes < 1024 * 1024 ? bytes + " B" : (bytes / 1024d / 1024d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB")
        : "RAM: indisponível";

    static void ValidarFlagsUp(string cmd, string[] argv)
    {
        var flagDesconhecida = argv.Skip(1).FirstOrDefault(a =>
            a.StartsWith('-') && a is not ("--debug" or "--build" or "--sem-compilar" or "--detach" or "-d"));
        if (flagDesconhecida != null)
            throw new ErroRunner($"opção desconhecida para {cmd}: {flagDesconhecida}. Use 'pit --help' para ver as opções disponíveis.");
    }

    static void EncerrarDescendentesELimpar(Perfil p, int pidPai)
    {
        try
        {
            var ativos = PidArquivo.ResolverAtivos(p, ignorar: new HashSet<int> { pidPai });
            foreach (var item in ativos) So.Encerrar(item.Pid, forcar: true);
            So.Encerrar(pidPai, forcar: true);
        }
        catch { }
        PidArquivo.Limpar(p);
    }

    static string LerResumoLog(string? arquivoLog)
    {
        if (string.IsNullOrWhiteSpace(arquivoLog)) return "";
        var linhas = LogArquivoComando.LerUltimasLinhas(arquivoLog, 10)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();
        return linhas.Length == 0 ? "" : string.Join(Environment.NewLine, linhas);
    }

    static void ImprimirInicioDesacoplado(Perfil p, int pid, string? arquivoLog)
    {
        var partes = new List<string> { $"[pit] {p.Nome} iniciado em segundo plano (pid {pid})" };
        if (!string.IsNullOrWhiteSpace(p.Url)) partes.Add(p.Url);
        if (!string.IsNullOrWhiteSpace(arquivoLog)) partes.Add("log: " + arquivoLog);
        Console.WriteLine(string.Join(" | ", partes));
    }

    static async Task<int> Up(Runner runner, Perfil p, bool debug, bool build, bool semCompilar, bool detach = false)
    {
        if (detach) return await UpDesacoplado(runner, p, debug, build, semCompilar);

        // Ctrl+C chega também ao Tomcat/java (mesmo console): aqui só espera ele sair. Sem isso o pit.exe
        // morreria antes e (no Windows) o Job Object derrubaria o filho sem o shutdown dele.
        using var cancelamento = new CancellationTokenSource();
        using var sinal = PosixSignalRegistration.Create(PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            cancelamento.Cancel();
        });
        System.Diagnostics.Process child;
        string? scriptComando = null;
        Uri? prontidao = null;
        if (p.EhComando)
        {
            if (debug) throw new ErroRunner("perfil Comando não tem modo Depurar");
            if (build) throw new ErroRunner("perfil Comando não tem Build");
            await Runner.ChecarLivre(p, false);
            child = runner.LancarComandoConsole(p, out scriptComando);
        }
        else if (p.EhJava)
        {
            // app Java no terminal: compila o que mudou (ou tudo com --build), sobe com a saída aqui
            Runner.ValidarJava(p);
            await Runner.ChecarLivre(p, debug);   // mesma checagem da tela: porta de debug e java.exe do pit.pid
            Directory.CreateDirectory(p.Cache);
            if (p.EhZip)
            {
                // pacote pronto: extrai se preciso (--build extrai de novo), sem Maven
                var (jarPacote, trabalho) = runner.PrepararZip(p.Nome, p, build, null);
                child = runner.LancarJava(p.Nome, p, jarPacote, debug, console: true, trabalho);
            }
            else
            {
                var jar = await runner.PrepararJava(p.Nome, p, build, semCompilar || !p.CompilarAntes, console: true);
                child = runner.LancarJava(p.Nome, p, jar, debug, console: true);
            }
        }
        else if (p.EhNpm)
        {
            // npm no terminal: --build roda o comando de build do perfil antes
            if (build) await runner.Build(p.Nome, console: true);
            await Runner.ValidarNpm(p, debug);   // mesma checagem da tela: package.json, script, node_modules, porta
            child = runner.LancarNpm(p.Nome, p, console: true);
        }
        else
        {
            prontidao = Tomcat.ValidarProntoUrl(p);
            if (build) await runner.Build(p.Nome, console: true);
            await Runner.ChecarLivre(p, debug);   // mesma checagem da tela: HTTP, shutdown, debug, JMX, AJP
            if (p.EhWar) runner.PrepararWar(p.Nome, p, false, null);   // war ainda não extraído
            foreach (var x in Tomcat.PrepararBase(p)) Console.WriteLine("[pit] " + x.Contexto + " -> " + x.DocBase);
            child = Tomcat.Catalina(p, debug ? "jpda run" : "run", debug, redirecionar: false);
            PidArquivo.Gravar(p, child);
        }
        try
        {
            if (prontidao != null)
            {
                var pronto = Tomcat.AguardarPronto(child, prontidao, cancelamento.Token);
                var saida = child.WaitForExitAsync();
                if (await Task.WhenAny(pronto, saida) == pronto)
                {
                    if (await pronto is long ms)
                        Console.WriteLine("[pit] pronto em " + Agora.Duracao(ms) + " (" + prontidao + ")");
                    await saida;
                }
                else
                {
                    cancelamento.Cancel();
                    await pronto;
                }
            }
            else
            {
                await child.WaitForExitAsync();
            }
            return child.ExitCode;
        }
        finally
        {
            child.Dispose();
            if (scriptComando != null) ComandoApp.ApagarScript(scriptComando);
        }
    }

    static async Task<int> UpDesacoplado(Runner runner, Perfil p, bool debug, bool build, bool semCompilar)
    {
        ProcessoDesacoplado proc;
        string? scriptComando = null;
        string? arquivoLog = null;
        if (p.EhComando)
        {
            if (debug) throw new ErroRunner("perfil Comando não tem modo Depurar");
            if (build) throw new ErroRunner("perfil Comando não tem Build");
            await Runner.ChecarLivre(p, false);
            proc = runner.LancarComandoDesacoplado(p, out scriptComando, out arquivoLog);
        }
        else if (p.EhJava)
        {
            Runner.ValidarJava(p);
            await Runner.ChecarLivre(p, debug);
            Directory.CreateDirectory(p.Cache);
            arquivoLog = Path.Combine(p.Cache, "logs", "detach.log");
            if (p.EhZip)
            {
                var (jarPacote, trabalho) = runner.PrepararZip(p.Nome, p, build, null);
                proc = runner.LancarJavaDesacoplado(p.Nome, p, jarPacote, debug, trabalho, arquivoLog);
            }
            else
            {
                var jar = await runner.PrepararJava(p.Nome, p, build, semCompilar || !p.CompilarAntes, console: true);
                proc = runner.LancarJavaDesacoplado(p.Nome, p, jar, debug, null, arquivoLog);
            }
        }
        else if (p.EhNpm)
        {
            if (build) await runner.Build(p.Nome, console: true);
            await Runner.ValidarNpm(p, debug);
            arquivoLog = Path.Combine(p.Cache, "logs", "detach.log");
            proc = runner.LancarNpmDesacoplado(p.Nome, p, arquivoLog);
        }
        else
        {
            _ = Tomcat.ValidarProntoUrl(p);
            if (build) await runner.Build(p.Nome, console: true);
            await Runner.ChecarLivre(p, debug);
            if (p.EhWar) runner.PrepararWar(p.Nome, p, false, null);
            foreach (var x in Tomcat.PrepararBase(p)) Console.WriteLine("[pit] " + x.Contexto + " -> " + x.DocBase);
            arquivoLog = Path.Combine(p.Base, "logs", "pit-detach.log");
            proc = Tomcat.CatalinaDesacoplado(p, debug ? "jpda run" : "run", debug, arquivoLog);
            PidArquivo.Gravar(p, proc);
        }

        var manterScript = false;
        try
        {
            if (proc.AguardarSaida(500, out var codigo))
            {
                if (codigo != 0)
                {
                    EncerrarDescendentesELimpar(p, proc.Pid);
                    var resumo = LerResumoLog(arquivoLog);
                    var detalhe = resumo != "" ? Environment.NewLine + resumo : "";
                    throw new ErroRunner($"{p.Nome} falhou logo ao iniciar (código {codigo}){detalhe}");
                }
                PidArquivo.CapturarDescendentesAgora(p, proc.Pid, proc.NomeProcesso());
                var sobreviventes = PidArquivo.ResolverAtivos(p, ignorar: new HashSet<int> { proc.Pid });
                if (sobreviventes.Count > 0)
                {
                    PidArquivo.AtualizarPrincipal(p, sobreviventes);
                    var principal = PidArquivo.EscolherPrincipal(sobreviventes);
                    manterScript = true;
                    ImprimirInicioDesacoplado(p, principal.Pid, arquivoLog);
                    return 0;
                }
                PidArquivo.Limpar(p);
                Console.WriteLine($"[pit] {p.Nome} concluiu logo ao iniciar (código 0)");
                return 0;
            }

            PidArquivo.CapturarDescendentesAgora(p, proc.Pid, proc.NomeProcesso());
            var pidExibir = PidArquivo.ResolverPrincipal(p)?.Pid ?? proc.Pid;
            manterScript = true;
            ImprimirInicioDesacoplado(p, pidExibir, arquivoLog);
            return 0;
        }
        finally
        {
            proc.Dispose();
            if (scriptComando != null && !manterScript) ComandoApp.ApagarScript(scriptComando);
        }
    }

    /// <summary>Tela com console: fechar a janela ou Ctrl+C derruba o runner e os Tomcats dele.</summary>
    static async Task<int> Tela(Runner runner, int porta)
    {
        var srv = new Servidor(runner, porta);
        var abrirVar = Environment.GetEnvironmentVariable("RUNNER_ABRIR_NAVEGADOR");
        void Abrir()
        {
            // variável de ambiente do processo manda sobre o .env
            if (Env.Sim(string.IsNullOrEmpty(abrirVar) ? Env.Txt("RUNNER_ABRIR_NAVEGADOR", "true") : abrirVar)) Proc.AbrirUrl(srv.Endereco);
        }
        if (!await srv.Iniciar())
        {
            Console.WriteLine("Runner já está no ar em " + srv.Endereco);
            Abrir();
            return 0;
        }
        void Encerrar()
        {
            // stop gracioso de cada perfil (Tomcat: catalina stop) e só então sai; o que não parar no prazo morre
            runner.IniciarSaida();
            try { runner.PararTodos().Wait(TimeSpan.FromSeconds(Config.StopTimeout + 5)); } catch { }
            runner.MatarTodos();
            Environment.Exit(0);
        }
        srv.Encerrar = Encerrar;
        // Ctrl+C, Ctrl+Break e fechar a janela (SIGHUP = CTRL_CLOSE_EVENT no Windows); SIGTERM no Linux (kill, systemd)
        using var s1 = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; Encerrar(); });
        using var s2 = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => { c.Cancel = true; Encerrar(); });
        using var s3 = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => { c.Cancel = true; Encerrar(); });
        using var s4 = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; Encerrar(); });
        try { await runner.IniciarAutomaticos(); }
        catch (Exception ex) { Console.Error.WriteLine("[pit] ERRO início automático: " + ex.Message); }
        Console.WriteLine("Pitstop em " + srv.Endereco + "  (Ctrl+C ou fechar o terminal para o runner e o que ele subiu)");
        Abrir();
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    static void Ajuda() => Console.WriteLine("""
        uso: pit <comando> [perfil] [flags]
          ui [porta]                                     tela web (padrão 9999 / RUNNER_PORTA)
          up <perfil> [--debug] [--build] [--detach|-d]  sobe no terminal (ou em segundo plano com --detach)
          up <app> [--sem-compilar]                      app Java: não compila antes
          down|stop <perfil>                             para o perfil
          down|stop --todos                              para todos os perfis com ownership confirmado
          remover|remove <perfil> [--apagar-base|-b]     remove o perfil (recusa se no ar; opção de apagar a base)
          start|up <perfil> [--detach|-d]                inicia no terminal atual (ou em segundo plano)
          restart <perfil> [--detach|-d]                 para e inicia novamente (ou em segundo plano)
          logs <perfil>                                  último log persistido de Comando ou Tomcat
          build <perfil> [--forcar|-f] [--reiniciar|-r]  build dos artefatos ativos (recusa se no ar)
          sync <perfil>                                  copia estáticos/classes para a pasta explodida
          status                                         perfis, NO AR/parado, docBase resolvido
          projetos                                       repositórios e módulos war encontrados
          ajustes                                        ajustes globais (.env) e onde ficam os arquivos
          capabilities                                   catálogo JSON de ferramentas para agentes de IA
          mcp                                            servidor MCP stdio para agentes locais (requer UI rodando)
          version|-v|--version                           exibe a versão instalada do Pitstop
          -h|--help                                      exibe esta ajuda
        """);
}
