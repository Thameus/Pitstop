using System.Runtime.InteropServices;
using System.Text;
using Pitstop;
using Pitstop.Cli;

// pit — linha de comando do Pitstop (pit.cmd no Windows, ./pit no Linux, na raiz):
//   pit ui [porta]                      tela web em http://localhost:9999 (fechar o console para tudo)
//   pit up|start|restart <perfil> ...   sobe no terminal atual (Ctrl+C para parar)
//   pit down|build|sync|status|projetos ...
// Comandos, opções e apelidos: a tabela Cli.Comandos (Comandos.cs); o texto completo: pit --help.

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

static partial class Cli
{
    public static async Task<int> Rodar(string[] argv)
    {
        var cmd = argv.ElementAtOrDefault(0);
        // sem comando: a ajuda, mas com código de saída de erro
        if (cmd is null) { Ajuda(); return 1; }
        // Comando ou opção desconhecida falha antes de exigir perfil ou iniciar o Runner.
        var comando = Achar(cmd);
        if (comando is null)
        {
            var tipo = cmd.StartsWith('-') ? "opção desconhecida" : "comando desconhecido";
            throw new ErroRunner($"{tipo}: {cmd}. Use 'pit --help' para ver os comandos disponíveis.");
        }
        var args = argv.Skip(1).ToArray();
        if (comando.ArgsProprios)
            return await comando.Executar(new ContextoCli(cmd, null, null, null, new HashSet<string>(StringComparer.Ordinal), args));
        var opcoes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in args.Where(a => a.StartsWith('-')))
        {
            if (comando.Opcao(a) is { } o) opcoes.Add(o.Oficial);
            else if (!comando.IgnoraOpcoes)
                throw new ErroRunner($"opção desconhecida para {cmd}: {a}. Use 'pit --help' para ver as opções disponíveis.");
        }
        var nome = args.FirstOrDefault(a => !a.StartsWith('-'));
        var runner = comando.UsaRunner ? new Runner() : null;
        // no terminal o log vai direto para o console
        if (runner != null && comando.LogNoConsole) runner.Logs.Direto = Console.WriteLine;

        Perfil? perfil = null;
        if (comando.Posicional == Posicional.Perfil && !(comando.DispensaPerfil is { } d && opcoes.Contains(d)))
        {
            // A opção que dispensa o perfil já foi vista: `pit down --todos` não procura um perfil chamado --todos.
            if (nome == null) throw new ErroRunner($"informe o perfil. Ex.: pit {cmd} meu-tomcat");
            if (comando.Nome != "remover") perfil = Config.LerPerfil(Config.Ler(), nome);
        }
        return await comando.Executar(new ContextoCli(cmd, nome, runner, perfil, opcoes));
    }

    static string Versao() => typeof(Cli).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}"
        : "0.0.0";

    static Task<int> ListarProjetos(ContextoCli c)
    {
        foreach (var pr in Projetos.Listar())
        {
            Console.WriteLine(pr.Nome + "  (" + pr.Artefatos.Count + " war)");
            foreach (var a in pr.Artefatos)
                Console.WriteLine("    " + (a.Modulo == "" ? "." : a.Modulo) + "  " + a.Contexto + "  " + (a.DocBase ?? "(sem pasta explodida)"));
        }
        return Task.FromResult(0);
    }

    static Task<int> MostrarAjustes(ContextoCli c)
    {
        Console.WriteLine("raiz:   " + Raiz.Dir);
        Console.WriteLine(".env:   " + Env.Arquivo + (File.Exists(Env.Arquivo) ? "" : "  (não existe: abra o Pitstop para o assistente)"));
        Console.WriteLine("perfis: " + Config.Arquivo);
        foreach (var (k, v) in Ajustes.Ler()) Console.WriteLine("  " + k.PadRight(20) + (v == "" ? "(padrão)" : v));
        return Task.FromResult(0);
    }

    static async Task<int> Status(ContextoCli c)
    {
        var status = await c.Runner.Status();
        if (c.Tem("--json"))
        {
            Console.WriteLine(JsonAux.Serializar(status.Select(ResumoStatus.Json)));
            return 0;
        }
        foreach (var s in status)
        {
            Console.WriteLine(ResumoStatus.Linha(s));
            if (s.Erro != null) continue;
            foreach (var a in s.Artefatos)
                Console.WriteLine("          " + a.Contexto + " -> " + (a.DocBase ?? "(sem pasta explodida)"));
        }
        return 0;
    }

    static Task<int> Logs(ContextoCli c)
    {
        var p = c.Perfil;
        IEnumerable<string> linhas;
        if (p.EhTomcat)
            linhas = Tomcat.LerUltimoLog(p, Config.ReplayMax);
        else if (p.EhComando)
            linhas = LogArquivoComando.LerUltimo(p, Config.ReplayMax);
        else if (LogArquivoComando.Arquivos(p).Length > 0)
            linhas = LogArquivoComando.LerUltimo(p, Config.ReplayMax);
        else
            throw new ErroRunner("nenhum log persistido encontrado para " + p.Nome + " (disponível para Comando, Tomcat ou perfis iniciados com --detach)");
        foreach (var l in linhas) Console.WriteLine(l);
        return Task.FromResult(0);
    }

    static async Task<int> Remover(ContextoCli c)
    {
        var apagarBase = c.Tem("--apagar-base");
        var resultado = await Task.Run(() => c.Runner.Remover(c.Nome!, Config.Versao(), apagarBase));
        Console.WriteLine($"[pit] perfil '{c.Nome}' removido com sucesso.");
        if (resultado.BaseApagada != null)
            Console.WriteLine($"[pit] pasta da base apagada: {resultado.BaseApagada}");
        else if (apagarBase)
            Console.WriteLine("[pit] pasta da base não existia no disco.");
        return 0;
    }

    static Task<int> PerfilCmd(ContextoCli c)
    {
        if (c.Args.Length == 0)
            throw new ErroRunner("informe o subcomando de perfil: copiar ou vmarg. Use 'pit --help' para ver o uso.");
        var sub = c.Args[0];
        var resto = c.Args.Skip(1).ToArray();
        return sub switch
        {
            "copiar" => PerfilCopiar(resto),
            "vmarg" => PerfilVmArg(resto),
            _ => throw new ErroRunner($"subcomando desconhecido para perfil: {sub}. Use 'pit --help' para ver os subcomandos disponíveis."),
        };
    }

    static int LerPortaCli(string valor)
    {
        if (!int.TryParse(valor, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var porta))
            throw new ErroRunner($"porta inválida em --porta: '{valor}' (informe um número inteiro entre 1 e 65535)");
        return porta;
    }

    static Task<int> PerfilCopiar(string[] args)
    {
        string? repo = null;
        int? porta = null;
        var posicionais = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--repo")
            {
                if (repo != null) throw new ErroRunner("opção --repo informada mais de uma vez");
                if (i + 1 >= args.Length) throw new ErroRunner("informe a pasta após --repo");
                repo = args[++i];
            }
            else if (a.StartsWith("--repo=", StringComparison.Ordinal))
            {
                if (repo != null) throw new ErroRunner("opção --repo informada mais de uma vez");
                repo = a["--repo=".Length..];
                if (string.IsNullOrWhiteSpace(repo)) throw new ErroRunner("informe a pasta em --repo");
            }
            else if (a == "--porta")
            {
                if (porta != null) throw new ErroRunner("opção --porta informada mais de uma vez");
                if (i + 1 >= args.Length) throw new ErroRunner("informe o número da porta após --porta");
                porta = LerPortaCli(args[++i]);
            }
            else if (a.StartsWith("--porta=", StringComparison.Ordinal))
            {
                if (porta != null) throw new ErroRunner("opção --porta informada mais de uma vez");
                porta = LerPortaCli(a["--porta=".Length..]);
            }
            else if (a.StartsWith('-'))
            {
                throw new ErroRunner($"opção desconhecida para perfil copiar: {a}. Use 'pit --help' para ver as opções disponíveis.");
            }
            else
            {
                posicionais.Add(a);
            }
        }

        if (posicionais.Count < 2)
            throw new ErroRunner("informe o perfil de origem e o nome do novo perfil. Ex.: pit perfil copiar origem novo");
        if (posicionais.Count > 2)
            throw new ErroRunner($"argumento extra em perfil copiar: {posicionais[2]}. Uso: pit perfil copiar <origem> <novo> [--repo <pasta>] [--porta <n>]");

        var origem = posicionais[0];
        var novo = posicionais[1];
        var r = OperacoesPerfil.Copiar(origem, novo, Config.Versao(), repo, porta);
        var detalhes = new List<string>();
        if (r.Porta is int p) detalhes.Add("porta " + p);
        if (r.Repo != null) detalhes.Add("repo " + r.Repo);
        detalhes.Add("base " + r.Base);
        Console.WriteLine($"[pit] perfil '{novo}' criado a partir de '{origem}' ({string.Join(", ", detalhes)}).");
        return Task.FromResult(0);
    }

    static Task<int> PerfilVmArg(string[] args)
    {
        string? nomePerfil = null;
        string? vmArg = null;
        var remover = false;
        var fimOpcoes = false;

        foreach (var a in args)
        {
            if (!fimOpcoes)
            {
                if (a == "--") { fimOpcoes = true; continue; }
                if (a is "--remover" or "-r") { remover = true; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal))
                    throw new ErroRunner($"opção desconhecida para perfil vmarg: {a}. Use 'pit --help' para ver as opções disponíveis.");
            }

            if (nomePerfil == null)
            {
                if (a.StartsWith('-'))
                    throw new ErroRunner($"informe o perfil antes do argumento '{a}'. Ex.: pit perfil vmarg meu-tomcat -Dchave=valor");
                nomePerfil = a;
            }
            else if (vmArg == null)
            {
                vmArg = a;
            }
            else
            {
                throw new ErroRunner($"argumento extra em perfil vmarg: {a}. Uso: pit perfil vmarg <perfil> <-Dx=y> [--remover|-r]");
            }
        }

        if (nomePerfil == null)
            throw new ErroRunner("informe o perfil e o argumento de JVM. Ex.: pit perfil vmarg meu-tomcat -Dchave=valor");
        if (vmArg == null)
            throw new ErroRunner($"informe o argumento de JVM para o perfil '{nomePerfil}'. Ex.: pit perfil vmarg {nomePerfil} -Dchave=valor");

        var r = OperacoesPerfil.DefinirVmArg(nomePerfil, vmArg, Config.Versao(), remover);
        if (remover && !r.Alterado)
            Console.WriteLine($"[pit] argumento '{vmArg.Trim()}' não estava em vmArgs de '{nomePerfil}'.");
        else
            Console.WriteLine($"[pit] vmArgs de '{nomePerfil}' atualizado: {(r.VmArgs == "" ? "(vazio)" : r.VmArgs)}");
        return Task.FromResult(0);
    }

    static async Task<int> Build(ContextoCli c)
    {
        var forcar = c.Tem("--forcar");
        var reiniciar = c.Tem("--reiniciar");
        if (forcar && reiniciar)
            throw new ErroRunner("não é possível combinar --forcar (-f) com --reiniciar (-r)");
        var nome = c.Nome!;
        if (reiniciar)
        {
            if (c.Perfil.EhComando) throw new ErroRunner("perfil Comando não tem Build");
            if (PidArquivo.ResolverPrincipal(c.Perfil) != null)
                await c.Runner.Parar(nome);
            await c.Runner.Build(nome, console: true);
            return await NoTerminal(c.Runner, nome, c.Tem("--debug"), build: false, c.Tem("--sem-compilar"), detach: false);
        }
        await c.Runner.Build(nome, console: true, forcar: forcar);
        return 0;
    }

    /// <summary>
    /// pit up/start/restart: o mesmo início do Runner que a tela usa (<see cref="Runner.IniciarNoConsole"/>), com o processo
    /// neste console. O Ctrl+C chega também ao Tomcat/java (mesmo console): aqui só espera ele sair. Sem isso o pit.exe
    /// morreria antes e (no Windows) o Job Object derrubaria o filho sem o shutdown dele.
    /// </summary>
    static async Task<int> NoTerminal(Runner runner, string nome, bool debug, bool build, bool semCompilar, bool detach)
    {
        // --detach: o processo sobe fora deste console e a CLI sai logo (sem Ctrl+C a repassar)
        if (detach) return await runner.IniciarNoConsole(nome, new OpcoesConsole(debug, build, semCompilar, Desacoplar: true));
        using var cancelamento = new CancellationTokenSource();
        using var sinal = PosixSignalRegistration.Create(PosixSignal.SIGINT, c =>
        {
            c.Cancel = true;
            cancelamento.Cancel();
        });
        return await runner.IniciarNoConsole(nome, new OpcoesConsole(debug, build, semCompilar), cancelamento.Token);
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
}
