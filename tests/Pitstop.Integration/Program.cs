using Pitstop;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

if (args is ["--readiness-helper"])
{
    await Task.Delay(TimeSpan.FromSeconds(30));
    return;
}
if (args.Length > 0 && args[0] == "--fake-tomcat-jvm")
{
    var portaArg = 0;
    var fecharPortaMs = 0;
    string? pidOut = null;
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--porta" && i + 1 < args.Length) int.TryParse(args[++i], out portaArg);
        else if (args[i] == "--fechar-porta-ms" && i + 1 < args.Length) int.TryParse(args[++i], out fecharPortaMs);
        else if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
    }
    TcpListener? listener = null;
    try
    {
        if (portaArg > 0)
        {
            listener = new TcpListener(IPAddress.Loopback, portaArg);
            listener.Start();
        }
        if (!string.IsNullOrWhiteSpace(pidOut)) File.WriteAllText(pidOut, Environment.ProcessId.ToString());
        if (listener != null && fecharPortaMs > 0)
        {
            await Task.Delay(fecharPortaMs);
            listener.Stop();
            listener = null;
        }
        await Task.Delay(TimeSpan.FromSeconds(60));
    }
    finally
    {
        try { listener?.Stop(); } catch { }
    }
    return;
}
if (args.Length > 0 && args[0] == "--fake-wrapper")
{
    string baseArg = "";
    var portaArg = 0;
    var sairAposMs = 300;
    string? pidOut = null;
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--base" && i + 1 < args.Length) baseArg = args[++i];
        else if (args[i] == "--porta" && i + 1 < args.Length) int.TryParse(args[++i], out portaArg);
        else if (args[i] == "--sair-apos-ms" && i + 1 < args.Length) int.TryParse(args[++i], out sairAposMs);
        else if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
    }
    var psiFilho = new ProcessStartInfo
    {
        FileName = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado"),
        UseShellExecute = false,
        CreateNoWindow = true,
    };
    psiFilho.ArgumentList.Add("--fake-tomcat-jvm");
    psiFilho.ArgumentList.Add("-Dcatalina.base=" + baseArg);
    if (portaArg > 0) { psiFilho.ArgumentList.Add("--porta"); psiFilho.ArgumentList.Add(portaArg.ToString()); }
    if (!string.IsNullOrWhiteSpace(pidOut)) { psiFilho.ArgumentList.Add("--pid-out"); psiFilho.ArgumentList.Add(pidOut); }
    using var filho = Process.Start(psiFilho) ?? throw new Exception("não iniciou filho simulado");
    if (sairAposMs > 0) await Task.Delay(sairAposMs);
    return;
}

static void Checar(bool condicao, string mensagem)
{
    if (!condicao) throw new Exception("FALHA: " + mensagem);
}
var raiz = Path.Combine(Path.GetTempPath(), "pitstop-integration-" + Guid.NewGuid().ToString("N"));
var raizAnterior = Environment.GetEnvironmentVariable("PIT_RAIZ");
try
{
    Directory.CreateDirectory(raiz);
    // Fixture isolada para a parada em lote; nenhum perfil real ou processo real é usado.
    Environment.SetEnvironmentVariable("PIT_RAIZ", raiz);
    // #36: remoção isolada altera somente o registro e exige a versão lida.
    var configDir = Path.Combine(raiz, "config");
    Directory.CreateDirectory(configDir);
    var dados = Path.Combine(raiz, "cache", "RemoverTeste");
    Directory.CreateDirectory(dados);
    var arquivoDados = Path.Combine(dados, "nao-apagar.txt");
    File.WriteAllText(arquivoDados, "preservar");
    File.WriteAllText(Path.Combine(configDir, "perfis.json"), "{\n  \"perfis\": {\n    \"RemoverTeste\": { \"tipo\": \"comando\", \"comando\": \"echo teste\" }\n  }\n}\n");
    var versaoRemover = Config.Versao();
    new Runner().Remover("RemoverTeste", versaoRemover);
    Checar(!Config.NomesPerfis(Config.Ler()).Contains("RemoverTeste"), "remover deve apagar somente o registro");
    Checar(File.Exists(arquivoDados), "remover não pode apagar cache/base/dados");
    var perfilParaConflito = Path.Combine(configDir, "perfis.json");
    File.WriteAllText(perfilParaConflito, "{\n  \"perfis\": {\n    \"Conflito\": { \"tipo\": \"comando\", \"comando\": \"echo teste\" }\n  }\n}\n");
    var versaoAntiga = Config.Versao();
    File.AppendAllText(perfilParaConflito, "\n");
    File.SetLastWriteTimeUtc(perfilParaConflito, DateTime.UtcNow.AddSeconds(2));
    var recusouConflito = false;
    try { Config.Remover("Conflito", versaoAntiga); } catch (ErroRunner) { recusouConflito = true; }
    Checar(recusouConflito && Config.NomesPerfis(Config.Ler()).Contains("Conflito"), "versão concorrente deve recusar remoção");
    Console.WriteLine("OK #36 remoção somente da configuração, preservação de dados e versão concorrente");
    // #40: o marcador de falha é literal, guarda a primeira linha e vence prontidão na mesma linha.
    using var processoTeste = new Process();
    var execucaoTeste = new Execucao
    {
        Child = processoTeste, Tipo = "teste", FalhaLog = "ERROR [x]",
        ProntoRe = new System.Text.RegularExpressions.Regex("pronto"),
    };
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, "iniciando"), "linha sem marcador não pode marcar pronto");
    var linhaComAmbos = "ERROR [x] pronto";
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, linhaComAmbos) && execucaoTeste.LinhaFalha == linhaComAmbos,
        "falhaLog deve vencer prontoLog na mesma linha no estado do Runner");
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, "ERROR [x] pronto novamente") &&
        execucaoTeste.LinhaFalha == linhaComAmbos, "falhaLog deve guardar a primeira linha correspondente");
    Checar(!Runner.LinhaCasaFalha("ERROR [x]", "ERROR x"), "falhaLog não deve interpretar regex");
    var novaExecucao = new Execucao { Child = processoTeste, Tipo = "teste", FalhaLog = "ERROR [x]" };
    Checar(novaExecucao.LinhaFalha == null, "nova execução deve limpar falha anterior");
    Console.WriteLine("OK #40 falhaLog literal, primeira linha e precedência sobre prontoLog");
    Checar(MemoriaProcessos.Medir(0) is { MemoriaBytes: null, Estado: "semPid" },
        "memória sem PID deve ser explicitamente indisponível");
    Checar(MemoriaProcessos.Medir(-1) is { MemoriaBytes: null, Estado: "semPid" },
        "PID inválido não pode virar zero");
    Checar(MemoriaProcessos.SomarDeterministico([10, 20, 30]) == 60, "soma determinística de memória");
    Checar(MemoriaProcessos.SomarDeterministico([10, null]) == null, "soma parcial deve ser recusada");
    Console.WriteLine("OK #41 contrato de memória: sem PID, indisponibilidade e soma determinística");
    var repo = Path.Combine(raiz, "repo");
    var src = Path.Combine(repo, "src", "main", "webapp");
    var doc = Path.Combine(repo, "target", "app");
    var webinf = Path.Combine(doc, "WEB-INF");
    Directory.CreateDirectory(src);
    Directory.CreateDirectory(webinf);
    var fonte = Path.Combine(src, "index.html");
    File.WriteAllText(fonte, "versao 1");
    var art = new Artefato
    {
        Repo = repo, Contexto = "/app", Modulo = "", Build = "mvn package",
        Sync = [new RegraSync("src/main/webapp", "")],
    };
    var p = new Perfil { Nome = "Teste", Tipo = "tomcat", Cache = Path.Combine(raiz, "cache"), Artefatos = [art] };
    Checar(!PreparacaoTomcat.Atualizado(p), "cache inicial não pode existir");
    PreparacaoTomcat.Registrar(p);
    Checar(PreparacaoTomcat.Atualizado(p), "cache de build após sucesso");
    var texto = Path.Combine(src, "new.txt");
    File.WriteAllText(texto, "adicionado");
    Checar(!PreparacaoTomcat.Atualizado(p), "inclusão de arquivo precisa invalidar cache");
    PreparacaoTomcat.Registrar(p);
    File.Delete(texto);
    Checar(!PreparacaoTomcat.Atualizado(p), "exclusão de arquivo precisa invalidar cache");
    PreparacaoTomcat.Registrar(p);
    File.WriteAllText(Path.Combine(webinf, "new.class"), "alterado");
    Checar(!PreparacaoTomcat.Atualizado(p), "mudança de saída precisa invalidar cache");
    PreparacaoTomcat.Invalidar(p);
    Checar(!PreparacaoTomcat.Atualizado(p), "cache inválido nunca pode ser reaproveitado");
    Console.WriteLine("OK cache Maven: inclusão, exclusão, saída e invalidação");

    var primeiro = SyncTomcat.Executar(p, art, art.Sync[0]);
    Checar(primeiro.Copiados == 1 && File.Exists(Path.Combine(doc, "index.html")), "primeiro Sync");
    Checar(SyncTomcat.Executar(p, art, art.Sync[0]).Copiados == 0, "sync inalterado deve pular");
    File.WriteAllText(fonte, "versao 2 mais longa");
    File.SetLastWriteTimeUtc(fonte, DateTime.UtcNow.AddSeconds(3));
    var segundo = SyncTomcat.Executar(p, art, art.Sync[0]);
    Checar(segundo.Copiados == 1 && File.ReadAllText(Path.Combine(doc, "index.html")) == "versao 2 mais longa", "Sync atualizado");
    File.Delete(fonte);
    var remocao = SyncTomcat.Executar(p, art, art.Sync[0]);
    Checar(remocao.Excluidos == 1 && !File.Exists(Path.Combine(doc, "index.html")), "Sync removido");
    Checar(SyncTomcat.Executar(p, art, art.Sync[0]).Excluidos == 0, "remoção repetida deve ser idempotente");
    Console.WriteLine("OK sync gerenciado: inclusão, atualização, exclusão e idempotência");

    File.WriteAllText(fonte, "arquivo de teste");
    SyncTomcat.Executar(p, art, art.Sync[0]);
    File.WriteAllText(Path.Combine(doc, "index.html"), "alterado pelo usuário");
    File.Delete(fonte);
    var protegido = SyncTomcat.Executar(p, art, art.Sync[0]);
    Checar(protegido.Excluidos == 0 && File.Exists(Path.Combine(doc, "index.html")), "não apagar alteração externa");
    Directory.Move(src, src + "-movida");
    Checar(SyncTomcat.Executar(p, art, art.Sync[0]).Excluidos == 0, "não apagar se pasta origem sumiu");
    bool rejeitou = false;
    try { SyncTomcat.Executar(p, art, new RegraSync("src/main/webapp", "../fora")); }
    catch (ErroRunner) { rejeitou = true; }
    Checar(rejeitou, "Sync fora do destino deve ser recusado");
    Console.WriteLine("OK proteções: edição externa, origem indisponível e path traversal");
    // Contexto direto: Tomcat 9 fictício, sem iniciar nenhum serviço real.
    Directory.Move(src + "-movida", src);
    var tomcat = Path.Combine(raiz, "tomcat");
    Directory.CreateDirectory(Path.Combine(tomcat, "bin"));
    Directory.CreateDirectory(Path.Combine(tomcat, "conf"));
    Directory.CreateDirectory(Path.Combine(tomcat, "lib"));
    Directory.CreateDirectory(Path.Combine(repo, "target", "classes"));
    Directory.CreateDirectory(Path.Combine(webinf, "lib"));
    Directory.CreateDirectory(Path.Combine(src, "WEB-INF"));
    File.WriteAllText(Path.Combine(src, "WEB-INF", "web.xml"), "<web-app/>");
    File.WriteAllText(Path.Combine(webinf, "web.xml"), "<web-app/>");
    File.WriteAllText(Path.Combine(webinf, "lib", "dependencia.jar"), "teste");
    File.WriteAllText(Path.Combine(tomcat, "bin", "catalina.bat"), "@echo off");
    File.WriteAllText(Path.Combine(tomcat, "bin", "catalina.sh"), "#!/bin/sh\nexit 0\n");
    File.WriteAllText(Path.Combine(tomcat, "conf", "server.xml"),
        "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");
    using (var jar = System.IO.Compression.ZipFile.Open(Path.Combine(tomcat, "lib", "catalina.jar"), System.IO.Compression.ZipArchiveMode.Create))
    {
        var entry = jar.CreateEntry("org/apache/catalina/util/ServerInfo.properties");
        using var writer = new StreamWriter(entry.Open());
        writer.WriteLine("server.number=9.0.99.0");
    }
    var pd = new Perfil
    {
        Nome = "TesteDireto", Tipo = "tomcat", Home = tomcat, JavaHome = tomcat,
        Base = Path.Combine(raiz, "base"), ConfOrigem = Path.Combine(tomcat, "conf"),
        Cache = Path.Combine(raiz, "cache-direto"), Porta = 18080, PortaShutdown = 18005,
        PublicacaoDireta = true, ReloadAutomatico = true, Artefatos = [art],
    };
    var publicados = Tomcat.PrepararBase(pd);
    var ctxXml = File.ReadAllText(Path.Combine(pd.Base, "conf", "Catalina", "localhost", "app.xml"));
    Checar(publicados.Count == 1 && publicados[0].Modo.StartsWith("direto"), "publicação direta habilitada");
    Checar(ctxXml.Contains("DirResourceSet") && ctxXml.Contains("FileResourceSet") &&
        ctxXml.Contains("reloadable=\"true\"") && !ctxXml.Contains("allowLinking"), "ResourceSets/classes/libs e reload");
    Directory.Delete(Path.Combine(repo, "target", "classes"));
    var fallback = Tomcat.PrepararBase(pd);
    Checar(fallback[0].Modo.Contains("fallback"), "fallback quando classes diretas não existem");
    Console.WriteLine("OK publicação direta, resource sets, recarga opcional e fallback");
    var health = new Perfil { Porta = 18080, ProntoUrl = "http://localhost:18080/health" };
    Checar(Tomcat.ValidarProntoUrl(health)?.AbsolutePath == "/health", "health URL localhost");
    var recusou = false;
    try { Tomcat.ValidarProntoUrl(new Perfil { Porta = 18080, ProntoUrl = "http://example.com:18080/" }); }
    catch (ErroRunner) { recusou = true; }
    Checar(recusou, "health URL remota deve ser recusada");
    Console.WriteLine("OK healthcheck restrito ao localhost");

    // Polling de readiness: resposta transitória 503 não conclui; a seguinte 200 conclui sem perfil Tomcat.
    using (var servidor = new TcpListener(IPAddress.Loopback, 0))
    {
        servidor.Start();
        var portaPronto = ((IPEndPoint)servidor.LocalEndpoint).Port;
        var respostas = new[] { 503, 200 };
        var atendimento = Task.Run(async () =>
        {
            foreach (var status in respostas)
            {
                using var conexao = await servidor.AcceptTcpClientAsync();
                using var fluxo = conexao.GetStream();
                var resposta = Encoding.ASCII.GetBytes("HTTP/1.0 " + status + (status == 503 ? " Service Unavailable" : " OK") +
                    "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await fluxo.WriteAsync(resposta);
                await fluxo.FlushAsync();
                await Task.Delay(100);
            }
        });
        var auxiliar = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado"),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        auxiliar.ArgumentList.Add("--readiness-helper");
        using var processo = Process.Start(auxiliar) ?? throw new Exception("não iniciou processo auxiliar do teste");
        try
        {
            var urlPronto = Tomcat.ValidarProntoUrl(new Perfil
            {
                Porta = portaPronto,
                ProntoUrl = "http://127.0.0.1:" + portaPronto + "/health",
            })!;
            Checar(await Tomcat.AguardarPronto(processo, urlPronto, CancellationToken.None) is long,
                "readiness deve ignorar 503 e concluir em 200");
            await atendimento;
        }
        finally
        {
            servidor.Stop();
            if (!processo.HasExited) processo.Kill(true);
        }
    }
    Console.WriteLine("OK polling readiness 503 -> 200");

    var eventos = 0;
    using (var watcher = new ObservadorSync(p, () => Interlocked.Increment(ref eventos)))
    {
        File.WriteAllText(Path.Combine(src, "watcher.txt"), "mudança");
        Thread.Sleep(2200);
    }
    Checar(eventos > 0, "FileSystemWatcher deve detectar alteração");
    Console.WriteLine("OK watcher automático");
    // Reactor com mais de dois níveis, anteriormente limitado por profundidade fixa.
    var raizMaven = Path.Combine(raiz, "reactor");
    var nivel1 = Path.Combine(raizMaven, "a");
    var nivel2 = Path.Combine(nivel1, "b");
    var nivel3 = Path.Combine(nivel2, "c");
    Directory.CreateDirectory(nivel3);
    static void Pom(string dir, string packaging, string modulo = "")
    {
        File.WriteAllText(Path.Combine(dir, "pom.xml"),
            "<project><modelVersion>4.0.0</modelVersion><groupId>test</groupId><artifactId>" +
            Path.GetFileName(dir) + "</artifactId><version>1</version><packaging>" + packaging +
            "</packaging>" + (modulo == "" ? "" : "<modules><module>" + modulo + "</module></modules>") + "</project>");
    }
    Pom(raizMaven, "pom", "a");
    Pom(nivel1, "pom", "b");
    Pom(nivel2, "pom", "c");
    Pom(nivel3, "war");
    var descobertos = Projetos.Listar(raizMaven);
    Checar(descobertos.Count == 1 && descobertos[0].Artefatos.Count == 1, "reactor Maven profundo");
    Console.WriteLine("OK descoberta reactor Maven com múltiplos níveis");
    // Os perfis Tomcat antigos não podem ganhar Maven/Sync automático silenciosamente.
    var cfgLegado = System.Text.Json.Nodes.JsonNode.Parse("""
        {"perfis":{"legado":{"artefatos":[]},"novo":{"prepararAoIniciar":true,"syncAutomatico":true,"artefatos":[]}}}
        """) as System.Text.Json.Nodes.JsonObject ?? throw new Exception("fixture JSON inválida");
    var legado = Config.LerPerfil(cfgLegado, "legado");
    var novo = Config.LerPerfil(cfgLegado, "novo");
    Checar(!legado.PrepararAoIniciar && !legado.SyncAutomatico, "preservação de perfil legado");
    Checar(novo.PrepararAoIniciar && novo.SyncAutomatico, "preparação e sync de perfil novo");
    Console.WriteLine("OK compatibilidade dos perfis antigos");

    // Issues #22 e #23: dois repositórios independentes, contextos isolados e JVM persistente.
    var repoA = Path.Combine(raiz, "workspace-a", "mesmo-nome");
    var repoB = Path.Combine(raiz, "workspace-b", "mesmo-nome");
    Directory.CreateDirectory(repoA);
    Directory.CreateDirectory(repoB);
    Pom(repoA, "war");
    Pom(repoB, "war");
    var combinados = Projetos.Listar(repoA, [repoB, repoB, repoA]);
    Checar(combinados.Count == 2, "dois caminhos independentes, sem duplicar repositórios");
    Checar(combinados.All(x => x.Erro == null && x.Artefatos.Count == 1), "artefatos Maven de ambos os discos");
    Checar(combinados.Select(x => x.Repo).Distinct(So.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() == 2,
        "projetos com o mesmo nome devem manter identidades por caminho");
    var perdido = Path.Combine(raiz, "workspace-offline", "projeto");
    var comAusente = Projetos.Listar(repoA, [repoB, perdido]);
    Checar(comAusente.Count == 3 && comAusente.Single(x => x.Repo == perdido).Erro != null,
        "projeto temporariamente indisponível deve continuar visível para preservar configuração");
    var docA = Path.Combine(repoA, "target", "app-a");
    var docB = Path.Combine(repoB, "target", "app-b");
    Directory.CreateDirectory(Path.Combine(docA, "WEB-INF"));
    Directory.CreateDirectory(Path.Combine(docB, "WEB-INF"));
    var artA = new Artefato { Repo = repoA, Contexto = "/sistema", Build = "mvn package", DocBase = docA };
    var artB = new Artefato { Repo = repoB, Contexto = "/api", Build = "mvn package", DocBase = docB };
    var multi = new Perfil
    {
        Nome = "MultiRepositorio", Tipo = "tomcat", Home = tomcat, JavaHome = tomcat, ConfOrigem = Path.Combine(tomcat, "conf"),
        Base = Path.Combine(raiz, "base-multirepo"), Cache = Path.Combine(raiz, "cache-multirepo"),
        Porta = 18080, PortaShutdown = 18005, Artefatos = [artA, artB]
    };
    var conflito = new Perfil
    {
        Nome = "Conflito", Tipo = "tomcat", Home = tomcat, JavaHome = tomcat,
        ConfOrigem = Path.Combine(tomcat, "conf"), Base = Path.Combine(raiz, "base-conflito"),
        Artefatos = [artA, new Artefato { Repo = repoB, Contexto = "/SISTEMA", DocBase = docB }]
    };
    var bloqueouConflito = false;
    try { Tomcat.PrepararBase(conflito); }
    catch (ErroRunner) { bloqueouConflito = true; }
    Checar(bloqueouConflito, "contextos duplicados por caixa devem falhar antes da publicação");
    var publicadosMulti = Tomcat.PrepararBase(multi);
    Checar(publicadosMulti.Count == 2 && publicadosMulti.Any(x => x.Contexto == "/sistema") &&
        publicadosMulti.Any(x => x.Contexto == "/api"), "mesmo Tomcat deve publicar dois contextos");
    Checar(File.Exists(Path.Combine(multi.Base, "conf", "Catalina", "localhost", "sistema.xml")) &&
        File.Exists(Path.Combine(multi.Base, "conf", "Catalina", "localhost", "api.xml")),
        "dois descritores Tomcat devem coexistir");
    PreparacaoTomcat.Registrar(multi);
    Checar(PreparacaoTomcat.Atualizado(multi), "cache Maven para dois repositórios");
    File.WriteAllText(Path.Combine(repoB, "arquivo-novo.txt"), "alterado");
    Checar(!PreparacaoTomcat.Atualizado(multi), "alteração no segundo repositório invalida cache conjunto");
    Console.WriteLine("OK #22 dois repositórios, descoberta, indisponibilidade, publicação e cache");

    var configJvm = System.Text.Json.Nodes.JsonNode.Parse("""
        {"perfis":{"dev":{"tipo":"tomcat","vmArgs":"-Xmx512m -Dvalidar-xxxxx=true","artefatos":[]},
                   "prod":{"tipo":"tomcat","vmArgs":"-Dvalidar-xxxxx=false","artefatos":[]}}}
        """) as System.Text.Json.Nodes.JsonObject ?? throw new Exception("fixture JVM inválida");
    Checar(Config.LerPerfil(configJvm, "dev").VmArgs == "-Xmx512m -Dvalidar-xxxxx=true" &&
        Config.LerPerfil(configJvm, "prod").VmArgs == "-Dvalidar-xxxxx=false",
        "argumentos JVM persistem por perfil sem compartilhar valores");
    var baseJvm = Path.Combine(raiz, "base-jvm");
    Directory.CreateDirectory(baseJvm);
    var script = Path.Combine(tomcat, "bin", So.Catalina);
    if (So.Windows)
        File.WriteAllText(script, "@echo off\r\necho %CATALINA_OPTS% > \"%CATALINA_BASE%\\jvm-args.txt\"\r\n");
    else
        File.WriteAllText(script, "#!/bin/sh\nprintf '%s' \"$CATALINA_OPTS\" > \"$CATALINA_BASE/jvm-args.txt\"\n");
    var perfilJvm = new Perfil
    {
        Nome = "Jvm", Tipo = "tomcat", Home = tomcat, JavaHome = tomcat, Base = baseJvm,
        VmArgs = Config.LerPerfil(configJvm, "dev").VmArgs
    };
    using (var filho = Tomcat.Catalina(perfilJvm, "run", false, false))
    {
        Checar(filho.WaitForExit(10000) && filho.ExitCode == 0, "script Tomcat simulado deve terminar");
    }
    Checar(File.ReadAllText(Path.Combine(baseJvm, "jvm-args.txt")).Contains("-Dvalidar-xxxxx=true"),
        "CATALINA_OPTS deve chegar ao script Tomcat");
    using (var filho = Tomcat.Catalina(perfilJvm, "jpda run", true, false))
    {
        Checar(filho.WaitForExit(10000) && filho.ExitCode == 0, "Tomcat Debug simulado deve terminar");
    }
    Checar(File.ReadAllText(Path.Combine(baseJvm, "jvm-args.txt")).Contains("-Dvalidar-xxxxx=true"),
        "CATALINA_OPTS deve chegar também no modo Debug");
    Console.WriteLine("OK #23 vmArgs isolados e encaminhados ao Tomcat normal e Debug");

    // #42: fixture Comando isolado; o prazo começa no pronto e só afeta a execução gerenciada.
    static async Task<bool> EsperarAsync(Func<Task<bool>> condicao, int timeoutMs = 25000, int intervaloMs = 50)
    {
        var relogio = Stopwatch.StartNew();
        while (relogio.ElapsedMilliseconds < timeoutMs)
        {
            if (await condicao()) return true;
            await Task.Delay(intervaloMs);
        }
        return await condicao();
    }

    var comandoFixture = So.Windows ? "ping -n 30 127.0.0.1 > nul" : "sleep 30";
    var shellFixture = So.Windows ? "cmd" : "sh";
    var configAuto = new System.Text.Json.Nodes.JsonObject
    {
        ["perfis"] = new System.Text.Json.Nodes.JsonObject
        {
            ["auto-fixture"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "comando", ["comando"] = comandoFixture, ["shell"] = shellFixture, ["autoPararAposSeg"] = 1,
            },
            ["auto-manual-fixture"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "comando", ["comando"] = comandoFixture, ["shell"] = shellFixture, ["autoPararAposSeg"] = 30,
            },
            ["auto-reinicio-fixture"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "comando", ["comando"] = comandoFixture, ["shell"] = shellFixture, ["autoPararAposSeg"] = 2,
            },
            ["sem-auto-fixture"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "comando", ["comando"] = comandoFixture, ["shell"] = shellFixture,
            },
        },
    };
    File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), configAuto.ToJsonString());
    var runnerAuto = new Runner();
    await runnerAuto.Iniciar("auto-fixture", false);
    Ultimo? ultimoAuto = null;
    await EsperarAsync(async () =>
    {
        var st = (await runnerAuto.Status()).Single(s => s.Nome == "auto-fixture");
        ultimoAuto = st.Ultimo;
        return st.Execucao == null && ultimoAuto != null;
    }, timeoutMs: 25000);
    Checar(ultimoAuto?.Motivo == "auto-duracao", "auto-parada deve encerrar o Comando fixture com motivo próprio (motivo=" + ultimoAuto?.Motivo + ")");

    await runnerAuto.Iniciar("sem-auto-fixture", false);
    var semAutoPronto = await EsperarAsync(async () =>
        (await runnerAuto.Status()).Single(s => s.Nome == "sem-auto-fixture").Execucao?.Pronto != null, timeoutMs: 10000);
    Checar(semAutoPronto, "sem-auto-fixture deve ficar pronto ao iniciar");
    // Aguarda além da janela de 1 s de auto-parada para confirmar que perfil opt-out não é encerrado.
    await Task.Delay(1200);
    var semAuto = (await runnerAuto.Status()).Single(s => s.Nome == "sem-auto-fixture");
    Checar(semAuto.Execucao != null && semAuto.Ultimo == null, "perfil sem autoPararAposSeg não pode ser afetado");
    await runnerAuto.Parar("sem-auto-fixture");
    var semAutoParou = await EsperarAsync(async () =>
        (await runnerAuto.Status()).Single(s => s.Nome == "sem-auto-fixture").Execucao == null, timeoutMs: 20000);
    Checar(semAutoParou, "sem-auto-fixture deve encerrar após Parar");

    await runnerAuto.Iniciar("auto-manual-fixture", false);
    long? inicioManual = null;
    await EsperarAsync(async () =>
    {
        var exec = (await runnerAuto.Status()).Single(s => s.Nome == "auto-manual-fixture").Execucao;
        inicioManual = exec?.Desde;
        return inicioManual != null && exec?.Pronto != null;
    }, timeoutMs: 10000);
    await runnerAuto.Parar("auto-manual-fixture");
    StatusPerfil estadoManual = null!;
    await EsperarAsync(async () =>
    {
        estadoManual = (await runnerAuto.Status()).Single(s => s.Nome == "auto-manual-fixture");
        return estadoManual.Execucao == null && estadoManual.Ultimo != null;
    }, timeoutMs: 25000);
    var manual = estadoManual.Ultimo;
    Checar(inicioManual != null && estadoManual.Execucao == null && manual?.Fim >= inicioManual && manual.Motivo == "usuario",
        "stop manual antes do prazo deve concluir a execução atual e vencer a auto-parada (motivo=" + manual?.Motivo + ")");

    await runnerAuto.Iniciar("auto-reinicio-fixture", false);
    int? pidAntesReinicio = null;
    await EsperarAsync(async () =>
    {
        pidAntesReinicio = (await runnerAuto.Status()).Single(s => s.Nome == "auto-reinicio-fixture").Execucao?.Pid;
        return pidAntesReinicio != null;
    }, timeoutMs: 10000);
    runnerAuto.ReservarReinicio("auto-reinicio-fixture");
    Ultimo? depoisReinicio = null;
    var viuIntervaloParado = false;
    var viuNovoProcesso = false;
    await EsperarAsync(async () =>
    {
        var estadoReinicio = (await runnerAuto.Status()).Single(s => s.Nome == "auto-reinicio-fixture");
        viuIntervaloParado |= estadoReinicio.Execucao == null;
        viuNovoProcesso |= estadoReinicio.Execucao?.Pid is int pid && pid != pidAntesReinicio;
        depoisReinicio = estadoReinicio.Ultimo;
        return viuNovoProcesso && estadoReinicio.Execucao == null && depoisReinicio?.Motivo == "auto-duracao";
    }, timeoutMs: 30000);
    Checar(viuNovoProcesso && depoisReinicio?.Motivo == "auto-duracao",
        "reinício deve criar novo prazo sem corrida com o stop anterior (intervalo=" + viuIntervaloParado +
        ", novo=" + viuNovoProcesso + ", motivo=" + depoisReinicio?.Motivo + ")");
    Console.WriteLine("OK #42 auto-parada desde pronto, opt-in, stop/restart e ownership do Runner");

    // #43: falha ao parar automaticamente desfaz a marcação e o monitor tenta de novo (perfil removido e depois restaurado).
    {
        var perfilFalha = new System.Text.Json.Nodes.JsonObject
        {
            ["tipo"] = "comando", ["comando"] = comandoFixture, ["shell"] = shellFixture, ["autoPararAposSeg"] = 1,
        };
        string Config43(bool comPerfil)
        {
            var c = new System.Text.Json.Nodes.JsonObject { ["perfis"] = new System.Text.Json.Nodes.JsonObject() };
            if (comPerfil) c["perfis"]!["auto-falha"] = perfilFalha.DeepClone();
            else c["perfis"]!["outro"] = perfilFalha.DeepClone();
            return c.ToJsonString();
        }
        var arquivoPerfis = Path.Combine(raiz, "config", "perfis.json");
        File.WriteAllText(arquivoPerfis, Config43(true));
        var runnerFalha = new Runner();
        var viuErroAutoParada = 0;
        using var escutaFalha = runnerFalha.Logs.Assinar("auto-falha", lote =>
        {
            if (lote.Any(l => l.Contains("ERRO auto-parada"))) Interlocked.Exchange(ref viuErroAutoParada, 1);
        });
        await runnerFalha.Iniciar("auto-falha", false);
        File.WriteAllText(arquivoPerfis, Config43(false)); // LerPerfil passa a falhar na hora da parada
        var falhouAutoParada = await EsperarAsync(() => Task.FromResult(Volatile.Read(ref viuErroAutoParada) == 1), timeoutMs: 20000);
        Checar(falhouAutoParada, "auto-parada deve registrar erro quando o perfil some da configuração");
        Checar(runnerFalha.EmExecucao().Contains("auto-falha"), "processo deve continuar vivo enquanto a parada automática falha");
        File.WriteAllText(arquivoPerfis, Config43(true));
        Ultimo? ultimoFalha = null;
        await EsperarAsync(async () =>
        {
            var st = (await runnerFalha.Status()).Single(s => s.Nome == "auto-falha");
            ultimoFalha = st.Ultimo;
            return st.Execucao == null && ultimoFalha != null;
        }, timeoutMs: 30000);
        Checar(ultimoFalha?.Motivo == "auto-duracao", "auto-parada deve tentar de novo após falha e encerrar o processo (motivo=" + ultimoFalha?.Motivo + ")");
        Console.WriteLine("OK #43 auto-parada com falha reverte Parando e repete com recuo");

        // falhaLog já casado: o timer de 3 s não pode marcar pronto
        using var procFalha = Process.GetCurrentProcess();
        var comFalha = new Execucao { Child = procFalha, Tipo = "teste", FalhaLog = "ERRO" };
        Checar(Runner.PodeMarcarProntoPorTempo(comFalha), "sem falha detectada o timer pode marcar pronto");
        Runner.ProcessarLinhaSaida(comFalha, "ERRO fatal");
        Checar(!Runner.PodeMarcarProntoPorTempo(comFalha), "após falhaLog o timer não pode marcar pronto");
        Console.WriteLine("OK #44 timer de 3 s respeita falhaLog");

        // filho que sumiu entre snapshot e leitura é ignorado; a raiz continua exigida
        var eu = Environment.ProcessId;
        var arvoreFalsa = new ArvoreProcessos(new Dictionary<int, List<int>> { [eu] = [int.MaxValue - 7] });
        var medida = MemoriaProcessos.MedirComArvore(eu, arvoreFalsa);
        Checar(medida is { Estado: "disponivel", MemoriaBytes: > 0 }, "filho inexistente não pode invalidar a medição: " + medida.Estado);
        var semRaiz = MemoriaProcessos.MedirComArvore(int.MaxValue - 7, arvoreFalsa);
        Checar(semRaiz.MemoriaBytes == null && semRaiz.Estado == "indisponivel", "raiz ilegível deve ser indisponível");
        Console.WriteLine("OK #45 medição de memória tolera filho que sumiu");
    }

    // #39: uma porta ocupada sem pit.pid/ownership não pode ser parada em lote.
    using (var portaAlheia = new TcpListener(IPAddress.Loopback, 0))
    {
        portaAlheia.Start();
        var porta = ((IPEndPoint)portaAlheia.LocalEndpoint).Port;
        Directory.CreateDirectory(Path.Combine(raiz, "config"));
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"),
            "{\"perfis\":{\"sem-dono\":{\"tipo\":\"tomcat\",\"porta\":" + porta +
            ",\"portaShutdown\":" + (porta + 1) + ",\"artefatos\":[]}}}");
        await new Runner().PararTodos(["sem-dono"]);
        using var prova = new TcpClient();
        await prova.ConnectAsync(IPAddress.Loopback, porta);
        Console.WriteLine("OK #39 parada em lote não usa porta sem ownership");
    }

    var dll = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "src", "Pitstop.Cli", "bin", "Release", "net10.0", "pit.dll"));
    Checar(File.Exists(dll), "binário da CLI não encontrado em: " + dll);
    async Task<(int Codigo, string Stdout, string Stderr)> ExecutarCliComEnv(IReadOnlyDictionary<string, string>? envExtra, params string[] argumentos)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(dll);
        foreach (var arg in argumentos) psi.ArgumentList.Add(arg);
        psi.Environment["PIT_RAIZ"] = raiz;
        if (envExtra != null)
            foreach (var (k, v) in envExtra) psi.Environment[k] = v;
        using var proc = Process.Start(psi) ?? throw new Exception("não iniciou a CLI do Pitstop");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, (await stdoutTask).Trim(), (await stderrTask).Trim());
    }
    Task<(int Codigo, string Stdout, string Stderr)> ExecutarCli(params string[] argumentos) =>
        ExecutarCliComEnv(null, argumentos);

    // #63: pit --version / -v / -V / --versao / version imprime a versão da CLI; opções e comandos desconhecidos não caem em pit up.
    var versaoEsperada = typeof(Runner).Assembly.GetName().Version is { } vCli
        ? $"{vCli.Major}.{vCli.Minor}.{vCli.Build}"
        : throw new Exception("versão do Core indisponível");
    foreach (var flagVersao in new[] { "--version", "-v", "-V", "--versao", "version" })
    {
        var ver = await ExecutarCli(flagVersao);
        Checar(ver.Codigo == 0 && ver.Stdout == versaoEsperada && ver.Stderr == "",
            $"pit {flagVersao} deve retornar '{versaoEsperada}' com exit code 0 e stderr vazio, obtido: code={ver.Codigo} out='{ver.Stdout}' err='{ver.Stderr}'");
    }
    foreach (var opcaoInvalida in new[] { "--invalida", "-x" })
    {
        var opt = await ExecutarCli(opcaoInvalida);
        Checar(opt.Codigo != 0 && opt.Stderr.Contains("[pit] ERRO") && opt.Stderr.Contains("desconhecida") &&
            opt.Stderr.Contains(opcaoInvalida) && opt.Stderr.Contains("--help") &&
            !opt.Stderr.Contains("informe o perfil") && !opt.Stderr.Contains("pit up"),
            $"pit {opcaoInvalida} deve falhar como opção desconhecida sem cair em up, obtido: code={opt.Codigo} err='{opt.Stderr}'");
    }
    foreach (var argsCmd in new[] { new[] { "comando-inexistente" }, new[] { "comando-inexistente", "meu-perfil" } })
    {
        var cmdInv = await ExecutarCli(argsCmd);
        Checar(cmdInv.Codigo != 0 && cmdInv.Stderr.Contains("[pit] ERRO") && cmdInv.Stderr.Contains("comando desconhecido") &&
            cmdInv.Stderr.Contains("comando-inexistente") && cmdInv.Stderr.Contains("--help") &&
            !cmdInv.Stderr.Contains("informe o perfil") && !cmdInv.Stderr.Contains("pit up"),
            $"pit {string.Join(' ', argsCmd)} deve falhar como comando desconhecido, obtido: code={cmdInv.Codigo} err='{cmdInv.Stderr}'");
    }
    var downSemPerfil = await ExecutarCli("down");
    Checar(downSemPerfil.Codigo != 0 && downSemPerfil.Stderr.Contains("informe o perfil") && downSemPerfil.Stderr.Contains("pit down"),
        $"pit down sem perfil deve indicar exemplo do próprio comando, obtido: code={downSemPerfil.Codigo} err='{downSemPerfil.Stderr}'");
    var upSemPerfil = await ExecutarCli("up");
    Checar(upSemPerfil.Codigo != 0 && upSemPerfil.Stderr.Contains("informe o perfil") && upSemPerfil.Stderr.Contains("pit up"),
        $"pit up sem perfil deve indicar exemplo do próprio comando, obtido: code={upSemPerfil.Codigo} err='{upSemPerfil.Stderr}'");
    var ajudaCli = await ExecutarCli("--help");
    Checar(ajudaCli.Codigo == 0 && ajudaCli.Stdout.Contains("--version") && ajudaCli.Stderr == "",
        $"pit --help deve retornar ajuda com --version e exit code 0, obtido: code={ajudaCli.Codigo} err='{ajudaCli.Stderr}'");
    var downTodos = await ExecutarCli("down", "--todos");
    Checar(downTodos.Codigo == 0 && downTodos.Stderr == "",
        $"pit down --todos deve funcionar sem exigir nome de perfil, obtido: code={downTodos.Codigo} err='{downTodos.Stderr}'");
    Console.WriteLine("OK #63 pit --version/-v/version, --help, down --todos e erro específico para opções e comandos desconhecidos");

    // #58 e #34: proteção contra sobrescrita de perfis.json com cópia antiga, versão obrigatória e gravação atômica.
    {
        var arqPerfis = Config.Arquivo;
        var bakPerfis = arqPerfis + ".bak";
        File.WriteAllText(arqPerfis, "{\n  \"perfis\": {\n    \"orig\": { \"tipo\": \"comando\", \"comando\": \"echo orig\" }\n  }\n}\n");
        var cfgAntiga = Config.Ler();

        // Alteração externa no disco (mesmo no mesmo segundo) deve ser detectada e não sobrescrita.
        File.WriteAllText(arqPerfis, "{\n  \"perfis\": {\n    \"orig\": { \"tipo\": \"comando\", \"comando\": \"echo orig\" },\n    \"externo\": { \"tipo\": \"comando\", \"comando\": \"echo externo\" }\n  }\n}\n");
        ((System.Text.Json.Nodes.JsonObject)cfgAntiga["perfis"]!)["stale"] = new System.Text.Json.Nodes.JsonObject
        {
            ["tipo"] = "comando", ["comando"] = "echo stale",
        };
        var recusouDesatualizada = false;
        try { Config.Gravar(cfgAntiga); }
        catch (ErroRunner) { recusouDesatualizada = true; }
        Checar(recusouDesatualizada, "Config.Gravar deve recusar versão desatualizada");
        var aposRecusa = Config.NomesPerfis(Config.Ler()).ToList();
        Checar(aposRecusa.Contains("externo") && !aposRecusa.Contains("stale"),
            "gravação recusada não pode sobrescrever alteração externa no disco");

        // Gravação sem _versao (ausente, nula ou em branco) deve ser recusada.
        foreach (var versaoInvalida in new string?[] { null, "", "   " })
        {
            var semVersao = Config.Ler();
            if (versaoInvalida is null) semVersao.Remove("_versao");
            else semVersao["_versao"] = versaoInvalida;
            var recusouSemVersao = false;
            try { Config.Gravar(semVersao); }
            catch (ErroRunner) { recusouSemVersao = true; }
            Checar(recusouSemVersao, "Config.Gravar deve recusar configuração sem _versao válida");
        }

        // #34: Runner.Renomear exige versão e recusa versão desatualizada sem sobrescrever alteração externa.
        var runnerRen = new Runner();
        foreach (var vInv in new string?[] { null, "", "   " })
        {
            var recusouRenSemVersao = false;
            try { runnerRen.Renomear("orig", "orig-novo", vInv); }
            catch (ErroRunner) { recusouRenSemVersao = true; }
            Checar(recusouRenSemVersao, "Runner.Renomear deve recusar chamada sem versão");
        }
        var versaoAntesRen = Config.Versao();
        File.WriteAllText(arqPerfis, "{\n  \"perfis\": {\n    \"orig\": { \"tipo\": \"comando\", \"comando\": \"echo orig\" },\n    \"externo\": { \"tipo\": \"comando\", \"comando\": \"echo externo\" },\n    \"externo-ren\": { \"tipo\": \"comando\", \"comando\": \"echo ren\" }\n  }\n}\n");
        var recusouRenConflito = false;
        try { runnerRen.Renomear("orig", "orig-novo", versaoAntesRen); }
        catch (ErroRunner) { recusouRenConflito = true; }
        Checar(recusouRenConflito, "Runner.Renomear deve recusar versão desatualizada");
        var aposRenRecusado = Config.NomesPerfis(Config.Ler()).ToList();
        Checar(aposRenRecusado.Contains("orig") && aposRenRecusado.Contains("externo-ren") && !aposRenRecusado.Contains("orig-novo"),
            "renomeação recusada deve preservar disco intacto");

        // Renomeação com versão atualizada funciona e preserva demais perfis.
        runnerRen.Renomear("orig", "orig-novo", Config.Versao());
        var aposRenOk = Config.NomesPerfis(Config.Ler()).ToList();
        Checar(aposRenOk.Contains("orig-novo") && aposRenOk.Contains("externo-ren") && !aposRenOk.Contains("orig"),
            "Runner.Renomear com versão atual deve renomear preservando outros perfis");

        // Gravação atômica atualiza perfis.json, preserva conteúdo anterior em .bak e não deixa .tmp-*.
        var cfgAtomica = Config.Ler();
        var conteudoAntes = File.ReadAllText(arqPerfis);
        ((System.Text.Json.Nodes.JsonObject)cfgAtomica["perfis"]!)["atomico"] = new System.Text.Json.Nodes.JsonObject
        {
            ["tipo"] = "comando", ["comando"] = "echo atomico",
        };
        var novaVersao = Config.Gravar(cfgAtomica);
        Checar(!string.IsNullOrWhiteSpace(novaVersao) && novaVersao == Config.Versao(), "Gravar deve devolver a nova versão");
        Checar(File.Exists(bakPerfis) && File.ReadAllText(bakPerfis) == conteudoAntes,
            "gravação atômica deve preservar a versão anterior em perfis.json.bak");
        Checar(Config.NomesPerfis(Config.Ler()).Contains("atomico"), "gravação atômica deve persistir o novo perfil");
        Checar(Directory.GetFiles(Path.GetDirectoryName(arqPerfis)!, "*.tmp-*").Length == 0,
            "gravação atômica não pode deixar arquivos temporários .tmp-*");

        // Concorrência no mesmo processo: duas gravações paralelas com a mesma versão — exatamente 1 vence e 1 falha.
        var cfgA = Config.Ler();
        var cfgB = (System.Text.Json.Nodes.JsonObject)cfgA.DeepClone();
        ((System.Text.Json.Nodes.JsonObject)cfgA["perfis"]!)["concorrente-a"] = new System.Text.Json.Nodes.JsonObject
        {
            ["tipo"] = "comando", ["comando"] = "echo a",
        };
        ((System.Text.Json.Nodes.JsonObject)cfgB["perfis"]!)["concorrente-b"] = new System.Text.Json.Nodes.JsonObject
        {
            ["tipo"] = "comando", ["comando"] = "echo b",
        };
        using var barreira = new Barrier(2);
        var tarefas = new[] { cfgA, cfgB }.Select(c => Task.Run(() =>
        {
            barreira.SignalAndWait();
            try { Config.Gravar(c); return true; }
            catch (ErroRunner) { return false; }
        })).ToArray();
        var resultados = await Task.WhenAll(tarefas);
        Checar(resultados.Count(x => x) == 1 && resultados.Count(x => !x) == 1,
            "em gravação concorrente com a mesma versão, exatamente 1 deve vencer e 1 deve ser recusada");
        var nomesFinais = Config.NomesPerfis(Config.Ler()).ToList();
        Checar(nomesFinais.Contains("concorrente-a") ^ nomesFinais.Contains("concorrente-b"),
            "disco deve conter exatamente o perfil da gravação vencedora sem corrupção");
        Checar(Directory.GetFiles(Path.GetDirectoryName(arqPerfis)!, "*.tmp-*").Length == 0,
            "gravação concorrente não pode deixar arquivos temporários .tmp-*");

        // Compatibilidade com Ajustes.Gravar (GravarAtomico com backup: false).
        Ajustes.Gravar(new Dictionary<string, string?> { ["RUNNER_PORTA"] = "9999" });
        Ajustes.Gravar(new Dictionary<string, string?> { ["RUNNER_PORTA"] = "9998" });
        Checar(File.Exists(Env.Arquivo) && File.ReadAllText(Env.Arquivo).Contains("RUNNER_PORTA=9998"),
            "Ajustes.Gravar deve atualizar .env via GravarAtomico");
        Checar(!File.Exists(Env.Arquivo + ".bak"), "GravarAtomico com backup=false não deve criar .bak");
        Checar(Directory.GetFiles(raiz, "*.tmp-*").Length == 0, "Ajustes.Gravar não pode deixar arquivos .tmp-*");
        Console.WriteLine("OK #58/#34 versão obrigatória em Gravar/Renomear, recusa de cópia antiga e gravação atômica com .bak");
    }

    // #54: pit down deve encerrar a árvore completa do Tomcat (inclusive quando wrapper sai antes da JVM,
    // sem pit.pid ou com porta já fechada) e só reportar parado após processo encerrar e porta liberar.
    {
        static int PortaLivre()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static bool ProcessoExiste(int pid)
        {
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (pr.HasExited) return false;
                if (OperatingSystem.IsLinux())
                {
                    var st = File.ReadAllText($"/proc/{pid}/stat");
                    var estado = st[(st.LastIndexOf(')') + 2)..].Split(' ')[0];
                    if (estado is "Z" or "X") return false;
                }
                return true;
            }
            catch { return false; }
        }
        static void MatarSeVivo(int pid)
        {
            if (pid <= 0) return;
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
            }
            catch { }
        }

        var tomcatFake54 = Path.Combine(raiz, "tomcat-54");
        Directory.CreateDirectory(Path.Combine(tomcatFake54, "bin"));
        Directory.CreateDirectory(Path.Combine(tomcatFake54, "conf"));
        File.WriteAllText(Path.Combine(tomcatFake54, "bin", "catalina.bat"), "@echo off\r\nexit /b 0\r\n");
        File.WriteAllText(Path.Combine(tomcatFake54, "bin", "catalina.sh"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(tomcatFake54, "conf", "server.xml"),
            "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");

        var portaWrapper = PortaLivre();
        var portaSemPid = PortaLivre();
        var portaFechaAntes = PortaLivre();
        var cfg54 = new System.Text.Json.Nodes.JsonObject
        {
            ["tomcatHome"] = tomcatFake54,
            ["javaHome"] = tomcatFake54,
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tc-wrapper"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = portaWrapper, ["portaShutdown"] = PortaLivre(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["tc-sem-pid"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = portaSemPid, ["portaShutdown"] = PortaLivre(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["tc-porta-fecha"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = portaFechaAntes, ["portaShutdown"] = PortaLivre(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
            },
        };
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), cfg54.ToJsonString());
        var envTimeoutCurto = new Dictionary<string, string> { ["STOP_TIMEOUT_SEG"] = "2" };
        var exeTeste = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado");
        var pidsLimpar = new List<int>();
        try
        {
            // Cenário 1: wrapper lança JVM com porta aberta e sai antes da JVM.
            var pWrapper = Config.LerPerfil(Config.Ler(), "tc-wrapper");
            Directory.CreateDirectory(pWrapper.Base);
            var arqPidFilho1 = Path.Combine(raiz, "filho1.pid");
            var psiW = new ProcessStartInfo { FileName = exeTeste, UseShellExecute = false, CreateNoWindow = true };
            psiW.ArgumentList.Add("--fake-wrapper");
            psiW.ArgumentList.Add("--base"); psiW.ArgumentList.Add(pWrapper.Base);
            psiW.ArgumentList.Add("--porta"); psiW.ArgumentList.Add(portaWrapper.ToString());
            psiW.ArgumentList.Add("--sair-apos-ms"); psiW.ArgumentList.Add("300");
            psiW.ArgumentList.Add("--pid-out"); psiW.ArgumentList.Add(arqPidFilho1);
            using var procWrapper = Process.Start(psiW) ?? throw new Exception("não iniciou wrapper #54");
            pidsLimpar.Add(procWrapper.Id);
            PidArquivo.Gravar(pWrapper, procWrapper);
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(arqPidFilho1) && !string.IsNullOrWhiteSpace(File.ReadAllText(arqPidFilho1))), 10000),
                "#54 filho da simulação de wrapper deveria gravar seu PID");
            var pidJvm1 = int.Parse(File.ReadAllText(arqPidFilho1).Trim());
            pidsLimpar.Add(pidJvm1);
            Checar(await EsperarAsync(() => Proc.PortaOcupada(portaWrapper), 10000), "#54 porta do filho deveria abrir");
            Checar(procWrapper.WaitForExit(5000), "#54 wrapper deveria sair deixando o filho vivo");
            await Task.Delay(150);
            Checar(ProcessoExiste(pidJvm1), "#54 JVM simulada deveria continuar viva após saída do wrapper");

            var stWrapper = await ExecutarCliComEnv(envTimeoutCurto, "status", "--json");
            Checar(stWrapper.Codigo == 0, "#54 pit status --json deve retornar 0");
            var itemW = System.Text.Json.Nodes.JsonNode.Parse(stWrapper.Stdout)!.AsArray()
                .OfType<System.Text.Json.Nodes.JsonObject>()
                .Single(x => x["nome"]?.ToString() == "tc-wrapper");
            Checar(itemW["emUso"]?.GetValue<bool>() == true && itemW["pid"]?.GetValue<int>() == pidJvm1,
                $"#54 status deve reconhecer JVM viva (pid={pidJvm1}) mesmo após saída do wrapper; obtido: {itemW.ToJsonString()}");

            var down1 = await ExecutarCliComEnv(envTimeoutCurto, "down", "tc-wrapper");
            Checar(down1.Codigo == 0, $"#54 pit down deve encerrar JVM sobrevivente (code={down1.Codigo}, out={down1.Stdout}, err={down1.Stderr})");
            Checar(!ProcessoExiste(pidJvm1), $"#54 JVM (pid={pidJvm1}) não pode continuar viva após pit down");
            Checar(!await Proc.PortaOcupada(portaWrapper), "#54 porta do perfil deve estar livre após pit down");

            // Cenário 2: sem pit.pid e porta já livre, mas JVM com -Dcatalina.base segue viva.
            var pSemPid = Config.LerPerfil(Config.Ler(), "tc-sem-pid");
            Directory.CreateDirectory(pSemPid.Base);
            var arqPidFilho2 = Path.Combine(raiz, "filho2.pid");
            var psiJ2 = new ProcessStartInfo { FileName = exeTeste, UseShellExecute = false, CreateNoWindow = true };
            psiJ2.ArgumentList.Add("--fake-tomcat-jvm");
            psiJ2.ArgumentList.Add("-Dcatalina.base=" + pSemPid.Base);
            psiJ2.ArgumentList.Add("--porta"); psiJ2.ArgumentList.Add("0");
            psiJ2.ArgumentList.Add("--pid-out"); psiJ2.ArgumentList.Add(arqPidFilho2);
            using var procJvm2 = Process.Start(psiJ2) ?? throw new Exception("não iniciou JVM sem pit.pid");
            pidsLimpar.Add(procJvm2.Id);
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(arqPidFilho2)), 10000), "#54 JVM sem pit.pid deveria iniciar");
            var stSemPid = await ExecutarCliComEnv(envTimeoutCurto, "status", "--json");
            var itemS = System.Text.Json.Nodes.JsonNode.Parse(stSemPid.Stdout)!.AsArray()
                .OfType<System.Text.Json.Nodes.JsonObject>()
                .Single(x => x["nome"]?.ToString() == "tc-sem-pid");
            Checar(itemS["emUso"]?.GetValue<bool>() == true && itemS["pid"]?.GetValue<int>() == procJvm2.Id,
                $"#54 status não pode mostrar parado quando JVM está viva sem pit.pid e com porta livre; obtido: {itemS.ToJsonString()}");

            var down2 = await ExecutarCliComEnv(envTimeoutCurto, "down", "tc-sem-pid");
            Checar(down2.Codigo == 0 && !ProcessoExiste(procJvm2.Id),
                $"#54 pit down deve encerrar JVM sem pit.pid e com porta livre (code={down2.Codigo}, vivo={ProcessoExiste(procJvm2.Id)}, out={down2.Stdout}, err={down2.Stderr})");

            // Cenário 3: porta HTTP fecha durante a parada, mas a JVM continua viva e precisa ser encerrada.
            var pFecha = Config.LerPerfil(Config.Ler(), "tc-porta-fecha");
            Directory.CreateDirectory(pFecha.Base);
            var arqPidFilho3 = Path.Combine(raiz, "filho3.pid");
            var psiJ3 = new ProcessStartInfo { FileName = exeTeste, UseShellExecute = false, CreateNoWindow = true };
            psiJ3.ArgumentList.Add("--fake-tomcat-jvm");
            psiJ3.ArgumentList.Add("-Dcatalina.base=" + pFecha.Base);
            psiJ3.ArgumentList.Add("--porta"); psiJ3.ArgumentList.Add(portaFechaAntes.ToString());
            psiJ3.ArgumentList.Add("--fechar-porta-ms"); psiJ3.ArgumentList.Add("400");
            psiJ3.ArgumentList.Add("--pid-out"); psiJ3.ArgumentList.Add(arqPidFilho3);
            using var procJvm3 = Process.Start(psiJ3) ?? throw new Exception("não iniciou JVM porta-fecha");
            pidsLimpar.Add(procJvm3.Id);
            Checar(await EsperarAsync(() => Proc.PortaOcupada(portaFechaAntes), 10000), "#54 porta do cenário 3 deveria abrir");
            var down3 = await ExecutarCliComEnv(envTimeoutCurto, "down", "tc-porta-fecha");
            Checar(down3.Codigo == 0 && !ProcessoExiste(procJvm3.Id) && !await Proc.PortaOcupada(portaFechaAntes),
                $"#54 pit down não pode retornar cedo só porque a porta fechou (code={down3.Codigo}, vivo={ProcessoExiste(procJvm3.Id)})");

            // Cenário 4: processo persiste após tentativa de kill forçado -> Parar NÃO declara parado e informa o PID.
            var arqPidFilho4 = Path.Combine(raiz, "filho4.pid");
            var psiJ4 = new ProcessStartInfo { FileName = exeTeste, UseShellExecute = false, CreateNoWindow = true };
            psiJ4.ArgumentList.Add("--fake-tomcat-jvm");
            psiJ4.ArgumentList.Add("-Dcatalina.base=" + pSemPid.Base);
            psiJ4.ArgumentList.Add("--porta"); psiJ4.ArgumentList.Add("0");
            psiJ4.ArgumentList.Add("--pid-out"); psiJ4.ArgumentList.Add(arqPidFilho4);
            using var procJvm4 = Process.Start(psiJ4) ?? throw new Exception("não iniciou JVM persistente");
            pidsLimpar.Add(procJvm4.Id);
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(arqPidFilho4)), 10000), "#54 JVM persistente deveria iniciar");
            var runnerSemKill = new Runner((_, _) => { /* simula processo que resistiu ao kill */ }, stopTimeoutSeg: 1);
            var logsPersistente = new List<string>();
            runnerSemKill.Logs.Direto = l => { lock (logsPersistente) logsPersistente.Add(l); };
            string? erroPersistente = null;
            try { await runnerSemKill.Parar("tc-sem-pid"); }
            catch (ErroRunner ex) { erroPersistente = ex.Message; }
            Checar(erroPersistente != null && erroPersistente.Contains(procJvm4.Id.ToString(), StringComparison.Ordinal) &&
                erroPersistente.Contains("ainda está no ar", StringComparison.OrdinalIgnoreCase),
                $"#54 Parar deve falhar informando o PID ({procJvm4.Id}) quando o processo persiste; obtido: '{erroPersistente}'");
            lock (logsPersistente)
            {
                Checar(logsPersistente.Any(l => l.Contains(procJvm4.Id.ToString(), StringComparison.Ordinal) && l.Contains("AVISO", StringComparison.Ordinal)),
                    "#54 log deve registrar aviso explícito com o PID persistente");
            }
            var stAposFalha = (await runnerSemKill.Status()).Single(s => s.Nome == "tc-sem-pid");
            Checar(stAposFalha.EmUso && stAposFalha.Execucao?.Pid == procJvm4.Id,
                "#54 status após falha de parada deve continuar mostrando o perfil em uso com o PID real");
            MatarSeVivo(procJvm4.Id);

            // Cenário 5: divisão de argumentos, exclusão de Bootstrap stop e proteção contra colisão de prefixo de base.
            var argsComEspaco = So.DividirArgumentos("\"C:\\Program Files\\Java\\bin\\java.exe\" \"-Dcatalina.base=C:\\meus perfis\\app\" org.apache.catalina.startup.Bootstrap start");
            Checar(So.ExtrairCatalinaBase(argsComEspaco)?.EndsWith("app", StringComparison.OrdinalIgnoreCase) == true &&
                !So.EhComandoStopTomcat(argsComEspaco),
                "#54 parser de argumentos deve extrair -Dcatalina.base com espaço sem marcar como stop");
            var argsStop = So.DividirArgumentos("java -Dcatalina.base=/tmp/app org.apache.catalina.startup.Bootstrap stop");
            Checar(So.EhComandoStopTomcat(argsStop), "#54 Bootstrap stop deve ser ignorado na descoberta de servidor");
            var snapFalso = new[]
            {
                new So.ProcessoTomcat(Environment.ProcessId, null, So.NormalizarCaminho(Path.Combine(raiz, "bases", "app2")), "java"),
            };
            Checar(So.EncontrarProcessosTomcat(Path.Combine(raiz, "bases", "app"), snapFalso).Count == 0,
                "#54 prefixo de base (app vs app2) não pode causar falso positivo");

            Console.WriteLine("OK #54 pit down e pit status rastreiam JVM sem pit.pid, pós-wrapper, após fechar porta e avisam PID se persistir");
        }
        finally
        {
            foreach (var pid in pidsLimpar) MatarSeVivo(pid);
        }
    }

    // #55: pit build recusa perfil no ar com PID e orientações por padrão, aceita --forcar/-f e recicla com --reiniciar/-r.
    {
        static int PortaLivre55()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static bool ProcessoExiste55(int pid) => So.ProcessoVivo(pid);
        static void MatarSeVivo55(int pid)
        {
            if (pid <= 0) return;
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
            }
            catch { }
        }

        var tomcatFake55 = Path.Combine(raiz, "tomcat-55");
        var mavenFake55 = Path.Combine(raiz, "maven-55");
        var repo55 = Path.Combine(raiz, "repo-55");
        var doc55 = Path.Combine(repo55, "target", "app-55");
        Directory.CreateDirectory(Path.Combine(tomcatFake55, "bin"));
        Directory.CreateDirectory(Path.Combine(tomcatFake55, "conf"));
        Directory.CreateDirectory(Path.Combine(mavenFake55, "bin"));
        Directory.CreateDirectory(Path.Combine(doc55, "WEB-INF"));

        var marcadorBuild = Path.Combine(raiz, "build55-rodou.txt");
        var marcadorFalha = Path.Combine(raiz, "build55-falhar.flag");
        var marcadorRun = Path.Combine(raiz, "catalina55-run.txt");

        if (So.Windows)
        {
            File.WriteAllText(Path.Combine(tomcatFake55, "bin", "catalina.bat"),
                $"@echo off\r\nif \"%1\"==\"stop\" exit /b 0\r\necho run > \"{marcadorRun}\"\r\nexit /b 0\r\n");
            File.WriteAllText(Path.Combine(mavenFake55, "bin", "mvn.cmd"),
                $"@echo off\r\nif exist \"{marcadorFalha}\" exit /b 1\r\necho ok > \"{marcadorBuild}\"\r\nexit /b 0\r\n");
        }
        else
        {
            File.WriteAllText(Path.Combine(tomcatFake55, "bin", "catalina.sh"),
                $"#!/bin/sh\nif [ \"$1\" = \"stop\" ]; then exit 0; fi\nprintf 'run' > \"{marcadorRun}\"\nexit 0\n");
            File.WriteAllText(Path.Combine(mavenFake55, "bin", "mvn"),
                $"#!/bin/sh\nif [ -f \"{marcadorFalha}\" ]; then exit 1; fi\nprintf 'ok' > \"{marcadorBuild}\"\nexit 0\n");
        }
        File.WriteAllText(Path.Combine(tomcatFake55, "conf", "server.xml"),
            "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");
        File.WriteAllText(Path.Combine(repo55, "pom.xml"),
            "<project><modelVersion>4.0.0</modelVersion><groupId>test</groupId><artifactId>app55</artifactId><version>1</version><packaging>war</packaging></project>");

        var porta55 = PortaLivre55();
        var cfg55 = new System.Text.Json.Nodes.JsonObject
        {
            ["tomcatHome"] = tomcatFake55,
            ["javaHome"] = tomcatFake55,
            ["mavenHome"] = mavenFake55,
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tc-build-55"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = porta55,
                    ["portaShutdown"] = PortaLivre55(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["ativo"] = true,
                            ["repo"] = repo55,
                            ["modulo"] = "",
                            ["contexto"] = "/app55",
                            ["build"] = "mvn package",
                            ["docBase"] = doc55,
                        },
                    },
                },
            },
        };
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), cfg55.ToJsonString());
        var envAnterior = File.Exists(Env.Arquivo) ? File.ReadAllText(Env.Arquivo) : null;
        File.WriteAllText(Env.Arquivo, "STOP_TIMEOUT_SEG=2\n");

        var exeTeste55 = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado");
        var p55 = Config.LerPerfil(Config.Ler(), "tc-build-55");
        Directory.CreateDirectory(p55.Base);
        var pids55 = new List<int>();
        try
        {
            Process SubirJvmSimulada55(string arqPid)
            {
                var psi = new ProcessStartInfo { FileName = exeTeste55, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("--fake-tomcat-jvm");
                psi.ArgumentList.Add("-Dcatalina.base=" + p55.Base);
                psi.ArgumentList.Add("--porta"); psi.ArgumentList.Add(porta55.ToString());
                psi.ArgumentList.Add("--pid-out"); psi.ArgumentList.Add(arqPid);
                var pr = Process.Start(psi) ?? throw new Exception("não iniciou JVM simulada #55");
                pids55.Add(pr.Id);
                return pr;
            }

            // Cenário 1: pit build sem flags recusa perfil no ar com PID e orientações claras.
            var arqPid55A = Path.Combine(raiz, "jvm55-a.pid");
            using (var jvm1 = SubirJvmSimulada55(arqPid55A))
            {
                Checar(await EsperarAsync(() => Proc.PortaOcupada(porta55), 10000), "#55 porta deveria abrir");
                var recusado = await ExecutarCli("build", "tc-build-55");
                Checar(recusado.Codigo != 0, "#55 pit build deve recusar com perfil no ar");
                Checar(!File.Exists(marcadorBuild), "#55 build recusado não pode disparar Maven");
                Checar(recusado.Stderr.Contains(jvm1.Id.ToString(), StringComparison.Ordinal) &&
                    recusado.Stderr.Contains("pit down tc-build-55", StringComparison.Ordinal) &&
                    recusado.Stderr.Contains("--forcar", StringComparison.Ordinal) &&
                    recusado.Stderr.Contains("--reiniciar", StringComparison.Ordinal),
                    $"#55 erro de recusa deve informar PID ({jvm1.Id}), pit down, --forcar e --reiniciar; obtido: '{recusado.Stderr}'");

                // Cenário 2: pit build --forcar e -f compilam deliberadamente mantendo a JVM ativa.
                var forcado = await ExecutarCli("build", "tc-build-55", "--forcar");
                Checar(forcado.Codigo == 0 && File.Exists(marcadorBuild) && ProcessoExiste55(jvm1.Id),
                    $"#55 pit build --forcar deve compilar com perfil ativo (code={forcado.Codigo}, out={forcado.Stdout}, err={forcado.Stderr})");
                File.Delete(marcadorBuild);

                var forcadoCurto = await ExecutarCli("build", "-f", "tc-build-55");
                Checar(forcadoCurto.Codigo == 0 && File.Exists(marcadorBuild) && ProcessoExiste55(jvm1.Id),
                    $"#55 pit build -f deve compilar com perfil ativo (code={forcadoCurto.Codigo}, out={forcadoCurto.Stdout}, err={forcadoCurto.Stderr})");
                File.Delete(marcadorBuild);

                // Cenário 3a: pit build --reiniciar com falha no build para o perfil e NÃO reinicia artefato quebrado.
                File.WriteAllText(marcadorFalha, "falhar");
                var reinicioFalho = await ExecutarCli("build", "tc-build-55", "--reiniciar");
                Checar(reinicioFalho.Codigo != 0 && !ProcessoExiste55(jvm1.Id) && !File.Exists(marcadorRun),
                    $"#55 pit build --reiniciar com falha no build deve parar o perfil e não reiniciar (code={reinicioFalho.Codigo}, vivo={ProcessoExiste55(jvm1.Id)}, run={File.Exists(marcadorRun)}, err={reinicioFalho.Stderr})");
                File.Delete(marcadorFalha);
            }

            // Cenário 3b: pit build -r com sucesso para a JVM ativa, compila e sobe novamente.
            var arqPid55B = Path.Combine(raiz, "jvm55-b.pid");
            using (var jvm2 = SubirJvmSimulada55(arqPid55B))
            {
                Checar(await EsperarAsync(() => Proc.PortaOcupada(porta55), 10000), "#55 porta cenário 3b deveria abrir");
                var reinicioOk = await ExecutarCli("build", "tc-build-55", "-r");
                Checar(reinicioOk.Codigo == 0 && !ProcessoExiste55(jvm2.Id) &&
                    File.Exists(marcadorBuild) && File.Exists(marcadorRun),
                    $"#55 pit build -r deve parar JVM anterior, compilar e subir novamente (code={reinicioOk.Codigo}, vivo={ProcessoExiste55(jvm2.Id)}, build={File.Exists(marcadorBuild)}, run={File.Exists(marcadorRun)}, out={reinicioOk.Stdout}, err={reinicioOk.Stderr})");
            }

            // Cenário 4: combinação inválida, flag desconhecida e documentação no --help.
            var conflitoFlags = await ExecutarCli("build", "tc-build-55", "--forcar", "--reiniciar");
            Checar(conflitoFlags.Codigo != 0 && conflitoFlags.Stderr.Contains("--forcar") && conflitoFlags.Stderr.Contains("--reiniciar"),
                $"#55 combinar --forcar e --reiniciar deve falhar; obtido: code={conflitoFlags.Codigo} err='{conflitoFlags.Stderr}'");
            var flagDesconhecida = await ExecutarCli("build", "tc-build-55", "--invalida-build");
            Checar(flagDesconhecida.Codigo != 0 && flagDesconhecida.Stderr.Contains("--invalida-build"),
                $"#55 flag desconhecida em build deve falhar; obtido: code={flagDesconhecida.Codigo} err='{flagDesconhecida.Stderr}'");
            var ajuda55 = await ExecutarCli("--help");
            Checar(ajuda55.Codigo == 0 && ajuda55.Stdout.Contains("--forcar") && ajuda55.Stdout.Contains("--reiniciar"),
                "#55 pit --help deve documentar --forcar e --reiniciar");

            // Cenário 5: Core Runner.Build e Runner.Acao("build") recusam por padrão com PID/orientações e aceitam forcar=true.
            var arqPid55C = Path.Combine(raiz, "jvm55-c.pid");
            using (var jvm3 = SubirJvmSimulada55(arqPid55C))
            {
                Checar(await EsperarAsync(() => Proc.PortaOcupada(porta55), 10000), "#55 porta cenário 5 deveria abrir");
                var runner55 = new Runner();
                string? erroCore = null;
                try { await runner55.Build("tc-build-55"); }
                catch (ErroRunner ex) { erroCore = ex.Message; }
                Checar(erroCore != null &&
                    erroCore.Contains(jvm3.Id.ToString(), StringComparison.Ordinal) &&
                    erroCore.Contains("pit down tc-build-55", StringComparison.Ordinal) &&
                    erroCore.Contains("--forcar", StringComparison.Ordinal) &&
                    erroCore.Contains("--reiniciar", StringComparison.Ordinal),
                    $"#55 Runner.Build padrão deve recusar com PID e orientações; obtido: '{erroCore}'");

                string? erroAcao = null;
                try { await runner55.Acao("tc-build-55", "build"); }
                catch (ErroRunner ex) { erroAcao = ex.Message; }
                Checar(erroAcao != null && erroAcao.Contains(jvm3.Id.ToString(), StringComparison.Ordinal) &&
                    erroAcao.Contains("--forcar", StringComparison.Ordinal),
                    $"#55 Runner.Acao(build) (UI/API/MCP) deve retornar erro padronizado com PID; obtido: '{erroAcao}'");

                if (File.Exists(marcadorBuild)) File.Delete(marcadorBuild);
                await runner55.Build("tc-build-55", forcar: true);
                Checar(File.Exists(marcadorBuild) && ProcessoExiste55(jvm3.Id),
                    "#55 Runner.Build(..., forcar: true) deve compilar mesmo com perfil ativo");
                MatarSeVivo55(jvm3.Id);
            }

            Console.WriteLine("OK #55 pit build recusa perfil no ar com PID/orientações, aceita --forcar/-f e recicla com --reiniciar/-r");
        }
        finally
        {
            foreach (var pid in pids55) MatarSeVivo55(pid);
            if (envAnterior != null) File.WriteAllText(Env.Arquivo, envAnterior);
            else try { File.Delete(Env.Arquivo); } catch { }
        }
    }

    // #37: pit up|start|restart --detach / -d sobe em segundo plano sem travar pipes, mantém pit.pid/status/logs e para via pit down.
    {
        static int PortaLivre37()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static void MatarSeVivo37(int pid)
        {
            if (pid <= 0) return;
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
            }
            catch { }
        }
        async Task<(int Codigo, string Stdout, string Stderr)> ExecutarCli37(params string[] argumentos)
        {
            var tarefa = ExecutarCli(argumentos);
            var concluida = await Task.WhenAny(tarefa, Task.Delay(25000));
            Checar(concluida == tarefa,
                $"#37 CLI travou (provável vazamento de pipe de stdout/stderr em --detach): pit {string.Join(' ', argumentos)}");
            return await tarefa;
        }
        static System.Text.Json.Nodes.JsonObject ItemStatus37(string json, string nomePerfil) =>
            System.Text.Json.Nodes.JsonNode.Parse(json)!.AsArray()
                .OfType<System.Text.Json.Nodes.JsonObject>()
                .Single(x => x["nome"]?.ToString() == nomePerfil);

        var pastaCmd37 = Path.Combine(raiz, "cmd-37");
        Directory.CreateDirectory(pastaCmd37);
        var tomcatFake37 = Path.Combine(raiz, "tomcat-37");
        Directory.CreateDirectory(Path.Combine(tomcatFake37, "bin"));
        Directory.CreateDirectory(Path.Combine(tomcatFake37, "conf"));
        var exeTeste37 = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado");
        var portaTc37 = PortaLivre37();
        var arqPidTc37 = Path.Combine(raiz, "tc37.pid");

        if (So.Windows)
        {
            File.WriteAllText(Path.Combine(tomcatFake37, "bin", "catalina.bat"),
                $"@echo off\r\nif \"%1\"==\"stop\" exit /b 0\r\n\"{exeTeste37}\" --fake-tomcat-jvm \"-Dcatalina.base=%CATALINA_BASE%\" --porta {portaTc37} --pid-out \"{arqPidTc37}\"\r\n");
        }
        else
        {
            File.WriteAllText(Path.Combine(tomcatFake37, "bin", "catalina.sh"),
                $"#!/bin/sh\nif [ \"$1\" = \"stop\" ]; then exit 0; fi\nexec \"{exeTeste37}\" --fake-tomcat-jvm \"-Dcatalina.base=$CATALINA_BASE\" --porta {portaTc37} --pid-out \"{arqPidTc37}\"\n");
        }
        File.WriteAllText(Path.Combine(tomcatFake37, "conf", "server.xml"),
            "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");

        var cmdLongo37 = So.Windows
            ? "echo detach-ativo-37\nping 127.0.0.1 -t >nul"
            : "echo detach-ativo-37\nsleep 60";
        var cmdFalha37 = So.Windows
            ? "echo falha-imediata-37 1>&2\nexit /b 7"
            : "echo falha-imediata-37 1>&2\nexit 7";

        var cfg37 = new System.Text.Json.Nodes.JsonObject
        {
            ["tomcatHome"] = tomcatFake37,
            ["javaHome"] = tomcatFake37,
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["cmd-detach-37"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdLongo37,
                    ["shell"] = "auto",
                    ["pasta"] = pastaCmd37,
                },
                ["cmd-falha-37"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdFalha37,
                    ["shell"] = "auto",
                    ["pasta"] = pastaCmd37,
                },
                ["tc-detach-37"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = portaTc37,
                    ["portaShutdown"] = PortaLivre37(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
            },
        };
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), cfg37.ToJsonString());
        var envAnterior37 = File.Exists(Env.Arquivo) ? File.ReadAllText(Env.Arquivo) : null;
        File.WriteAllText(Env.Arquivo, "STOP_TIMEOUT_SEG=2\n");

        var pids37 = new List<int>();
        try
        {
            // Cenário 1: pit up <comando> --detach devolve o terminal sem travar pipes, mantém processo vivo, status, logs e down.
            var up1 = await ExecutarCli37("up", "cmd-detach-37", "--detach");
            Checar(up1.Codigo == 0 && up1.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal),
                $"#37 pit up --detach deve retornar 0 e informar início em segundo plano (code={up1.Codigo}, out='{up1.Stdout}', err='{up1.Stderr}')");

            var pCmd37 = Config.LerPerfil(Config.Ler(), "cmd-detach-37");
            var reg1 = PidArquivo.Ler(pCmd37);
            Checar(reg1 is { Pid: > 0 }, "#37 pit.pid deve existir após pit up --detach");
            pids37.Add(reg1!.Value.Pid);
            Checar(So.ProcessoVivo(reg1.Value.Pid), $"#37 processo desacoplado (pid={reg1.Value.Pid}) deve permanecer vivo após saída da CLI");

            var st1 = await ExecutarCli37("status", "--json");
            Checar(st1.Codigo == 0, "#37 pit status --json deve retornar 0");
            var item1 = ItemStatus37(st1.Stdout, "cmd-detach-37");
            Checar(item1["emUso"]?.GetValue<bool>() == true && item1["pid"]?.GetValue<int>() == reg1.Value.Pid,
                $"#37 pit status deve mostrar cmd-detach-37 emUso com pid {reg1.Value.Pid}; obtido: {item1.ToJsonString()}");

            // Aguarda a linha de saída aparecer em pit logs (flush inicial do shell)
            var logOk = await EsperarAsync(async () =>
            {
                var l = await ExecutarCli37("logs", "cmd-detach-37");
                return l.Codigo == 0 && l.Stdout.Contains("detach-ativo-37", StringComparison.Ordinal);
            }, 8000);
            Checar(logOk, "#37 pit logs deve ler a saída do perfil Comando iniciado com --detach");

            // Cenário 4a: subir novamente com --detach quando já está no ar deve recusar preservando a instância ativa.
            var duplicado = await ExecutarCli37("up", "cmd-detach-37", "--detach");
            Checar(duplicado.Codigo != 0 && So.ProcessoVivo(reg1.Value.Pid),
                $"#37 pit up --detach com perfil já no ar deve falhar preservando pid {reg1.Value.Pid} (code={duplicado.Codigo}, err='{duplicado.Stderr}')");

            var down1 = await ExecutarCli37("down", "cmd-detach-37");
            Checar(down1.Codigo == 0 && !So.ProcessoVivo(reg1.Value.Pid),
                $"#37 pit down deve encerrar processo desacoplado (code={down1.Codigo}, vivo={So.ProcessoVivo(reg1.Value.Pid)}, out='{down1.Stdout}', err='{down1.Stderr}')");
            var st1Depois = await ExecutarCli37("status", "--json");
            Checar(ItemStatus37(st1Depois.Stdout, "cmd-detach-37")["emUso"]?.GetValue<bool>() == false,
                "#37 pit status deve mostrar emUso=false após pit down");

            // Cenário 2: alias -d em pit start, reinício com pit restart --detach (novo PID) e parada via pit down --todos.
            var startCurto = await ExecutarCli37("start", "cmd-detach-37", "-d");
            Checar(startCurto.Codigo == 0, $"#37 pit start -d deve subir em segundo plano (code={startCurto.Codigo}, err='{startCurto.Stderr}')");
            var reg2 = PidArquivo.Ler(pCmd37);
            Checar(reg2 is { Pid: > 0 } && So.ProcessoVivo(reg2.Value.Pid), "#37 processo de pit start -d deve permanecer vivo");
            pids37.Add(reg2!.Value.Pid);

            var restartDetach = await ExecutarCli37("restart", "cmd-detach-37", "--detach");
            Checar(restartDetach.Codigo == 0, $"#37 pit restart --detach deve reiniciar em segundo plano (code={restartDetach.Codigo}, err='{restartDetach.Stderr}')");
            var reg3 = PidArquivo.Ler(pCmd37);
            Checar(reg3 is { Pid: > 0 } && reg3.Value.Pid != reg2.Value.Pid && !So.ProcessoVivo(reg2.Value.Pid) && So.ProcessoVivo(reg3.Value.Pid),
                $"#37 pit restart --detach deve encerrar pid anterior ({reg2.Value.Pid}) e manter novo pid ({reg3?.Pid}) vivo");
            pids37.Add(reg3!.Value.Pid);

            var downTodos37 = await ExecutarCli37("down", "--todos");
            Checar(downTodos37.Codigo == 0 && !So.ProcessoVivo(reg3.Value.Pid),
                $"#37 pit down --todos deve encerrar perfil subido com --detach (code={downTodos37.Codigo}, vivo={So.ProcessoVivo(reg3.Value.Pid)})");

            // Cenário 3: perfil Tomcat simulado com --detach (sobe, abre porta, status NO AR e pit down encerra tudo).
            var upTc = await ExecutarCli37("up", "tc-detach-37", "--detach");
            Checar(upTc.Codigo == 0 && upTc.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal),
                $"#37 pit up <tomcat> --detach deve retornar 0 (code={upTc.Codigo}, out='{upTc.Stdout}', err='{upTc.Stderr}')");
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(arqPidTc37) && !string.IsNullOrWhiteSpace(File.ReadAllText(arqPidTc37))), 10000),
                "#37 Tomcat simulado em --detach deve iniciar e gravar seu PID");
            var pidTc37 = int.Parse(File.ReadAllText(arqPidTc37).Trim());
            pids37.Add(pidTc37);
            Checar(await EsperarAsync(() => Proc.PortaOcupada(portaTc37), 10000), "#37 Tomcat simulado em --detach deve abrir sua porta HTTP");
            var stTc = await ExecutarCli37("status", "--json");
            var itemTc = ItemStatus37(stTc.Stdout, "tc-detach-37");
            Checar(itemTc["emUso"]?.GetValue<bool>() == true && itemTc["pid"]?.GetValue<int>() > 0,
                $"#37 pit status deve reconhecer Tomcat desacoplado como emUso; obtido: {itemTc.ToJsonString()}");
            var downTc = await ExecutarCli37("down", "tc-detach-37");
            Checar(downTc.Codigo == 0 && !So.ProcessoVivo(pidTc37) && !await Proc.PortaOcupada(portaTc37),
                $"#37 pit down deve encerrar Tomcat desacoplado e liberar porta (code={downTc.Codigo}, vivo={So.ProcessoVivo(pidTc37)}, out='{downTc.Stdout}', err='{downTc.Stderr}')");

            // Cenário 4b e 4c: falha imediata na inicialização (sem órfão nem pit.pid sujo) e flag desconhecida.
            var falha37 = await ExecutarCli37("up", "cmd-falha-37", "--detach");
            var pFalha37 = Config.LerPerfil(Config.Ler(), "cmd-falha-37");
            Checar(falha37.Codigo != 0 &&
                falha37.Stderr.Contains("falhou logo ao iniciar", StringComparison.Ordinal) &&
                falha37.Stderr.Contains("falha-imediata-37", StringComparison.Ordinal) &&
                PidArquivo.Ler(pFalha37) == null && PidArquivo.ResolverAtivos(pFalha37).Count == 0,
                $"#37 falha imediata em --detach deve retornar erro com resumo do log e limpar pit.pid (code={falha37.Codigo}, err='{falha37.Stderr}')");

            var flagInv37 = await ExecutarCli37("up", "cmd-detach-37", "--flag-invalida");
            Checar(flagInv37.Codigo != 0 && flagInv37.Stderr.Contains("--flag-invalida", StringComparison.Ordinal) &&
                PidArquivo.ResolverAtivos(pCmd37).Count == 0,
                $"#37 flag desconhecida em pit up deve falhar antes de subir (code={flagInv37.Codigo}, err='{flagInv37.Stderr}')");

            var ajuda37 = await ExecutarCli37("--help");
            Checar(ajuda37.Codigo == 0 && ajuda37.Stdout.Contains("--detach|-d", StringComparison.Ordinal),
                "#37 pit --help deve documentar --detach|-d");

            Console.WriteLine("OK #37 pit up|start|restart --detach/-d sobe sem travar pipes, mantém status/logs e encerra com pit down");
        }
        finally
        {
            foreach (var pid in pids37) MatarSeVivo37(pid);
            if (envAnterior37 != null) File.WriteAllText(Env.Arquivo, envAnterior37);
            else try { File.Delete(Env.Arquivo); } catch { }
        }
    }

    // #36: pit remover/remove pelo terminal, recusa se perfil no ar e opção segura para apagar pasta bases/<perfil>.
    {
        static int PortaLivre36()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static void MatarSeVivo36(int pid)
        {
            if (pid <= 0) return;
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
            }
            catch { }
        }

        var cfg36 = new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["rem-padrao"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["rem-com-base"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["rem-alias"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["rem-no-ar"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
            },
        };
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), cfg36.ToJsonString());

        var basePadrao = Path.Combine(raiz, "bases", "rem-padrao");
        var baseComBase = Path.Combine(raiz, "bases", "rem-com-base");
        var baseAlias = Path.Combine(raiz, "bases", "rem-alias");
        var baseNoAr = Path.Combine(raiz, "bases", "rem-no-ar");
        foreach (var d in new[] { basePadrao, baseComBase, baseAlias, baseNoAr })
        {
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "sentinel.txt"), "base");
        }

        // 1. pit remover sem flag: remove do perfis.json, imprime confirmação clara e PRESERVA bases/<perfil>.
        var rPadrao = await ExecutarCli("remover", "rem-padrao");
        Checar(rPadrao.Codigo == 0 && rPadrao.Stdout.Contains("rem-padrao", StringComparison.Ordinal),
            $"#36 pit remover deve remover e informar sucesso no stdout (code={rPadrao.Codigo}, out='{rPadrao.Stdout}', err='{rPadrao.Stderr}')");
        Checar(!Config.NomesPerfis(Config.Ler()).Contains("rem-padrao"), "#36 rem-padrao deve sair de perfis.json");
        Checar(Directory.Exists(basePadrao) && File.Exists(Path.Combine(basePadrao, "sentinel.txt")),
            "#36 pit remover sem flag deve preservar bases/<perfil>");

        // 2. pit remover --apagar-base: remove do perfis.json e apaga bases/<perfil>.
        var rBase = await ExecutarCli("remover", "rem-com-base", "--apagar-base");
        Checar(rBase.Codigo == 0 && rBase.Stdout.Contains("rem-com-base", StringComparison.Ordinal) &&
            rBase.Stdout.Contains("base", StringComparison.OrdinalIgnoreCase),
            $"#36 pit remover --apagar-base deve remover perfil e informar exclusão da base (code={rBase.Codigo}, out='{rBase.Stdout}', err='{rBase.Stderr}')");
        Checar(!Config.NomesPerfis(Config.Ler()).Contains("rem-com-base"), "#36 rem-com-base deve sair de perfis.json");
        Checar(!Directory.Exists(baseComBase), "#36 pit remover --apagar-base deve apagar bases/rem-com-base");

        // 3. Alias `pit remove -b <perfil>` (flag antes do nome) também apaga a base.
        var rAlias = await ExecutarCli("remove", "-b", "rem-alias");
        Checar(rAlias.Codigo == 0 && !Config.NomesPerfis(Config.Ler()).Contains("rem-alias") && !Directory.Exists(baseAlias),
            $"#36 pit remove -b deve funcionar como alias apagando a base (code={rAlias.Codigo}, out='{rAlias.Stdout}', err='{rAlias.Stderr}')");

        // 4. Recusa obrigatória quando o perfil está no ar (JVM ativa).
        var exe36 = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado");
        var arqPid36 = Path.Combine(raiz, "jvm36.pid");
        var psi36 = new ProcessStartInfo { FileName = exe36, UseShellExecute = false, CreateNoWindow = true };
        psi36.ArgumentList.Add("--fake-tomcat-jvm");
        psi36.ArgumentList.Add("-Dcatalina.base=" + baseNoAr);
        psi36.ArgumentList.Add("--porta"); psi36.ArgumentList.Add("0");
        psi36.ArgumentList.Add("--pid-out"); psi36.ArgumentList.Add(arqPid36);
        using var jvm36 = Process.Start(psi36) ?? throw new Exception("não iniciou JVM simulada #36");
        try
        {
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(arqPid36)), 10000), "#36 JVM simulada deveria iniciar");
            var rNoAr = await ExecutarCli("remover", "rem-no-ar", "--apagar-base");
            Checar(rNoAr.Codigo != 0 && rNoAr.Stderr.Contains("pare o rem-no-ar", StringComparison.OrdinalIgnoreCase) &&
                rNoAr.Stderr.Contains(jvm36.Id.ToString(), StringComparison.Ordinal),
                $"#36 pit remover deve recusar perfil no ar informando o PID (code={rNoAr.Codigo}, err='{rNoAr.Stderr}')");
            Checar(Config.NomesPerfis(Config.Ler()).Contains("rem-no-ar") && Directory.Exists(baseNoAr),
                "#36 remoção recusada não pode alterar perfis.json nem apagar a pasta da base");
        }
        finally
        {
            MatarSeVivo36(jvm36.Id);
        }

        // 5. Flag desconhecida, ajuda e schema MCP (pit capabilities).
        var rFlagInv = await ExecutarCli("remover", "rem-no-ar", "--flag-desconhecida");
        Checar(rFlagInv.Codigo != 0 && rFlagInv.Stderr.Contains("--flag-desconhecida", StringComparison.Ordinal),
            $"#36 pit remover deve rejeitar opção desconhecida (code={rFlagInv.Codigo}, err='{rFlagInv.Stderr}')");
        var ajuda36 = await ExecutarCli("--help");
        Checar(ajuda36.Codigo == 0 && ajuda36.Stdout.Contains("--apagar-base", StringComparison.Ordinal),
            "#36 pit --help deve documentar --apagar-base");
        var caps36 = await ExecutarCli("capabilities");
        Checar(caps36.Codigo == 0 && caps36.Stdout.Contains("pitstop_delete_profile", StringComparison.Ordinal) &&
            caps36.Stdout.Contains("apagarBase", StringComparison.Ordinal),
            "#36 pit capabilities (MCP) deve expor parâmetro apagarBase em pitstop_delete_profile");

        // 6. Core Runner.Remover(apagarBase: false/true), recusa local no Runner e proteção contra path traversal e symlink.
        var runner36 = new Runner();
        var resSemBase = runner36.Remover("rem-no-ar", Config.Versao(), apagarBase: false);
        Checar(resSemBase.BaseApagada == null && Directory.Exists(baseNoAr),
            "#36 Runner.Remover(apagarBase: false) deve preservar bases/<perfil>");

        var cfg36Core = new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["rem-core-base"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["rem-http-base"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["rem-local-ativo"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["comando"] = So.Windows ? "ping -n 30 127.0.0.1 > nul" : "sleep 30", ["shell"] = So.Windows ? "cmd" : "sh",
                },
            },
        };
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), cfg36Core.ToJsonString());
        var baseCore = Path.Combine(raiz, "bases", "rem-core-base");
        var baseHttp = Path.Combine(raiz, "bases", "rem-http-base");
        Directory.CreateDirectory(baseCore);
        Directory.CreateDirectory(baseHttp);
        File.WriteAllText(Path.Combine(baseCore, "a.txt"), "apagar");
        File.WriteAllText(Path.Combine(baseHttp, "b.txt"), "apagar-http");

        var resComBase = runner36.Remover("rem-core-base", Config.Versao(), apagarBase: true);
        Checar(resComBase.BaseApagada != null && !Directory.Exists(baseCore) && !Config.NomesPerfis(Config.Ler()).Contains("rem-core-base"),
            "#36 Runner.Remover(apagarBase: true) deve remover configuração e apagar bases/<perfil>");

        // Recusa quando o perfil está em execução local no mesmo Runner.
        await runner36.Iniciar("rem-local-ativo", false);
        try
        {
            var recusouLocal = false;
            try { runner36.Remover("rem-local-ativo", Config.Versao(), apagarBase: true); }
            catch (ErroRunner ex) { recusouLocal = ex.Message.Contains("pare o rem-local-ativo", StringComparison.OrdinalIgnoreCase); }
            Checar(recusouLocal && Config.NomesPerfis(Config.Ler()).Contains("rem-local-ativo"),
                "#36 Runner.Remover deve recusar perfil com execução local ativa no Runner");
        }
        finally
        {
            await runner36.Parar("rem-local-ativo");
        }

        // Proteção contra path traversal e diretórios inválidos em ResolverPastaBaseSegura.
        foreach (var nomeMalicioso in new[] { "..", "../fora", "a/b", "a\\b", ".", "", ".oculto" })
        {
            var bloqueouNome = false;
            try { Runner.ResolverPastaBaseSegura(Config.BasesPadrao, nomeMalicioso); }
            catch (ErroRunner) { bloqueouNome = true; }
            Checar(bloqueouNome, $"#36 ResolverPastaBaseSegura deve rejeitar nome inseguro '{nomeMalicioso}'");
        }
        var bloqueouRaizFs = false;
        try { Runner.ResolverPastaBaseSegura(Path.GetPathRoot(raiz)!, "perfil"); }
        catch (ErroRunner) { bloqueouRaizFs = true; }
        Checar(bloqueouRaizFs, "#36 ResolverPastaBaseSegura deve rejeitar raiz do sistema de arquivos como basesDir");

        // Proteção contra link simbólico em bases/<perfil> (no Linux sempre suportado; no Windows depende de privilégio).
        if (!So.Windows)
        {
            var alvoExterno = Path.Combine(raiz, "pasta-externa-protegida");
            Directory.CreateDirectory(alvoExterno);
            File.WriteAllText(Path.Combine(alvoExterno, "preservar.txt"), "intacto");
            var linkBase = Path.Combine(raiz, "bases", "rem-symlink");
            Directory.CreateDirectory(Path.Combine(raiz, "bases"));
            Directory.CreateSymbolicLink(linkBase, alvoExterno);
            var cfgSym = Config.Ler();
            ((System.Text.Json.Nodes.JsonObject)cfgSym["perfis"]!)["rem-symlink"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "tomcat", ["porta"] = PortaLivre36(), ["portaShutdown"] = PortaLivre36(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
            };
            var vSym = Config.Gravar(cfgSym);
            var bloqueouSymlink = false;
            try { runner36.Remover("rem-symlink", vSym, apagarBase: true); }
            catch (ErroRunner) { bloqueouSymlink = true; }
            Checar(bloqueouSymlink && File.Exists(Path.Combine(alvoExterno, "preservar.txt")) && Config.NomesPerfis(Config.Ler()).Contains("rem-symlink"),
                "#36 Runner.Remover(apagarBase: true) deve recusar link simbólico sem apagar o alvo externo");
            Directory.Delete(linkBase);
        }

        // Rota HTTP /api/p/{nome}/remover com apagarBase=true.
        var portaSrv36 = PortaLivre36();
        var srv36 = new Servidor(runner36, portaSrv36);
        Checar(await srv36.Iniciar(), "#36 servidor HTTP isolado deveria iniciar");
        try
        {
            using var http36 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + portaSrv36) };
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/p/rem-http-base/remover");
            req.Headers.Add("X-PIT", "1");
            req.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { versao = Config.Versao(), apagarBase = true }),
                Encoding.UTF8, "application/json");
            using var resp = await http36.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            Checar(resp.IsSuccessStatusCode && body.Contains("baseApagada", StringComparison.Ordinal) &&
                !Directory.Exists(baseHttp) && !Config.NomesPerfis(Config.Ler()).Contains("rem-http-base"),
                $"#36 POST /api/p/rem-http-base/remover com apagarBase=true falhou: {(int)resp.StatusCode} {body}");
        }
        finally
        {
            await srv36.Parar();
        }

        Console.WriteLine("OK #36 CLI pit remover/remove, opção --apagar-base/-b, recusa no ar, proteção contra traversal/symlink, API HTTP e schema MCP");
    }

    Console.WriteLine("INTEGRATION OK");
}
finally
{
    Environment.SetEnvironmentVariable("PIT_RAIZ", raizAnterior);
    try { if (Directory.Exists(raiz)) Directory.Delete(raiz, true); }
    catch (IOException) { }
}
