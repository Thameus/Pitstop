using Pitstop;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

if (Pitstop.Integration.DetachTestes.TentarHelperAsync(args).GetAwaiter().GetResult())
    return;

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
    // #88: o stop do Comando segue STOP_TIMEOUT_SEG; os cenários com comandos que ignoram o sinal foram escritos com os 5 s de antes.
    // Escrito direto (não por Env.Arquivo): o Env lê o arquivo uma vez, na primeira consulta.
    File.WriteAllText(Path.Combine(raiz, ".env"), "STOP_TIMEOUT_SEG=5" + Environment.NewLine);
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
        Child = processoTeste, Tipo = TipoExecucao.Tomcat, FalhaLog = "ERROR [x]",
        ProntoRe = new System.Text.RegularExpressions.Regex("pronto"),
    };
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, "iniciando"), "linha sem marcador não pode marcar pronto");
    var linhaComAmbos = "ERROR [x] pronto";
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, linhaComAmbos) && execucaoTeste.LinhaFalha == linhaComAmbos,
        "falhaLog deve vencer prontoLog na mesma linha no estado do Runner");
    Checar(!Runner.ProcessarLinhaSaida(execucaoTeste, "ERROR [x] pronto novamente") &&
        execucaoTeste.LinhaFalha == linhaComAmbos, "falhaLog deve guardar a primeira linha correspondente");
    Checar(!Runner.LinhaCasaFalha("ERROR [x]", "ERROR x"), "falhaLog não deve interpretar regex");
    var novaExecucao = new Execucao { Child = processoTeste, Tipo = TipoExecucao.Tomcat, FalhaLog = "ERROR [x]" };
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
    var p = new Perfil { Nome = "Teste", Tipo = TipoPerfil.Tomcat, Cache = Path.Combine(raiz, "cache"), Artefatos = [art] };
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
    File.WriteAllText(Path.Combine(tomcat, "bin", So.Exe("java")), "fake");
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
        Nome = "TesteDireto", Tipo = TipoPerfil.Tomcat, Home = tomcat, JavaHome = tomcat,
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
        Nome = "MultiRepositorio", Tipo = TipoPerfil.Tomcat, Home = tomcat, JavaHome = tomcat, ConfOrigem = Path.Combine(tomcat, "conf"),
        Base = Path.Combine(raiz, "base-multirepo"), Cache = Path.Combine(raiz, "cache-multirepo"),
        Porta = 18080, PortaShutdown = 18005, Artefatos = [artA, artB]
    };
    var conflito = new Perfil
    {
        Nome = "Conflito", Tipo = TipoPerfil.Tomcat, Home = tomcat, JavaHome = tomcat,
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
        Nome = "Jvm", Tipo = TipoPerfil.Tomcat, Home = tomcat, JavaHome = tomcat, Base = baseJvm,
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
    var runnerAuto = new Runner(stopTimeoutSeg: 5);   // #88: o stop do Comando segue STOP_TIMEOUT_SEG; o cenário foi escrito com os 5 s de antes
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

        // #88: o stop do Comando espera STOP_TIMEOUT_SEG (aqui 1 s injetado), não 5 s fixos
        var perfilPrazo = (System.Text.Json.Nodes.JsonObject)perfilFalha.DeepClone();
        perfilPrazo.Remove("autoPararAposSeg");
        File.WriteAllText(arquivoPerfis, new System.Text.Json.Nodes.JsonObject { ["perfis"] = new System.Text.Json.Nodes.JsonObject { ["cmd-prazo"] = perfilPrazo } }.ToJsonString());
        var runnerPrazo = new Runner((_, _) => { /* o processo resiste ao stop */ }, stopTimeoutSeg: 1);
        var logsPrazo = new List<string>();
        runnerPrazo.Logs.Direto = l => { lock (logsPrazo) logsPrazo.Add(l); };
        await runnerPrazo.Iniciar("cmd-prazo", false);
        var pidPrazo = (await runnerPrazo.Status()).Single(s => s.Nome == "cmd-prazo").Execucao!.Pid;
        try { await runnerPrazo.Parar("cmd-prazo"); } catch (ErroRunner) { /* esperado: o kill injetado não mata */ }
        lock (logsPrazo)
            Checar(logsPrazo.Any(l => l.Contains("não encerrou em 1s", StringComparison.Ordinal)),
                "#88 stop do Comando deve usar o prazo do Runner (STOP_TIMEOUT_SEG), não 5 s fixos");
        So.Encerrar(pidPrazo, true);
        Console.WriteLine("OK #88 prazo de parada do Comando segue STOP_TIMEOUT_SEG");

        // falhaLog já casado: o timer de 3 s não pode marcar pronto
        using var procFalha = Process.GetCurrentProcess();
        var comFalha = new Execucao { Child = procFalha, Tipo = TipoExecucao.Tomcat, FalhaLog = "ERRO" };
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
        File.WriteAllText(Path.Combine(tomcatFake54, "bin", So.Exe("java")), "fake");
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
            var argsComEspaco = JavaApp.DividirArgs("\"C:\\Program Files\\Java\\bin\\java.exe\" \"-Dcatalina.base=C:\\meus perfis\\app\" org.apache.catalina.startup.Bootstrap start");
            Checar(So.ExtrairCatalinaBase(argsComEspaco)?.EndsWith("app", StringComparison.OrdinalIgnoreCase) == true &&
                !So.EhComandoStopTomcat(argsComEspaco),
                "#54 parser de argumentos deve extrair -Dcatalina.base com espaço sem marcar como stop");
            var argsStop = JavaApp.DividirArgs("java -Dcatalina.base=/tmp/app org.apache.catalina.startup.Bootstrap stop");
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
        File.WriteAllText(Path.Combine(tomcatFake55, "bin", So.Exe("java")), "fake");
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
        File.WriteAllText(Path.Combine(tomcatFake37, "bin", So.Exe("java")), "fake");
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

            // o script temporário do --detach fica enquanto o processo roda e some no pit down (não vaza o comando do usuário)
            var pastaScripts37 = Path.Combine(pCmd37.Cache, "comando");
            Checar(Directory.Exists(pastaScripts37) && Directory.GetFiles(pastaScripts37, "exec-*").Length > 0,
                "#37 script temporário deve existir enquanto o processo desacoplado roda");

            var down1 = await ExecutarCli37("down", "cmd-detach-37");
            Checar(down1.Codigo == 0 && !So.ProcessoVivo(reg1.Value.Pid),
                $"#37 pit down deve encerrar processo desacoplado (code={down1.Codigo}, vivo={So.ProcessoVivo(reg1.Value.Pid)}, out='{down1.Stdout}', err='{down1.Stderr}')");
            Checar(!Directory.Exists(pastaScripts37) || Directory.GetFiles(pastaScripts37, "exec-*").Length == 0,
                "#37 pit down deve apagar o script temporário do perfil desacoplado");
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

        // #83: perfil de tipo desconhecido no meio de dois bons não derruba status, início automático nem remoção
        {
            var autoAntes = Environment.GetEnvironmentVariable("PIT_SEM_AUTOSTART");
            Environment.SetEnvironmentVariable("PIT_SEM_AUTOSTART", null);
            File.WriteAllText(Config.Arquivo, """{"perfis":{"bom-a":{"tipo":"comando","comando":"echo a","autoIniciar":true},"ruim":{"tipo":"Tomcat"},"bom-b":{"tipo":"npm","pasta":"x"}}}""");
            try
            {
                var runner83 = new Runner();
                var st83 = await runner83.Status();
                var ruim83 = st83.Single(s => s.Nome == "ruim");
                Checar(st83.Count == 3 && ruim83.Erro!.Contains("Tomcat", StringComparison.Ordinal) && ruim83.Erro.Contains("ruim", StringComparison.Ordinal)
                    && st83.Where(s => s.Nome != "ruim").All(s => s.Erro == null && s.Info != null), "#83 Status: bons normais, ruim com erro");
                var json83 = JsonAux.Serializar(st83);
                Checar(json83.Contains("\"erro\":", StringComparison.Ordinal) && json83.Contains("\"nome\":\"bom-b\",\"tipo\":\"npm\"", StringComparison.Ordinal), "#83 JSON do status mantém os campos e acrescenta erro: " + json83);
                var cli83 = await ExecutarCli("status");
                Checar(cli83.Codigo == 0 && cli83.Stdout.Contains("INVÁLIDO  ruim", StringComparison.Ordinal) && cli83.Stdout.Contains("bom-a", StringComparison.Ordinal)
                    && cli83.Stdout.Contains("bom-b", StringComparison.Ordinal), "#83 pit status lista os bons e marca o ruim: " + cli83.Stdout + cli83.Stderr);
                await runner83.IniciarAutomaticos();
                var subiu83 = await EsperarAsync(async () =>
                {
                    var a = (await runner83.Status()).Single(s => s.Nome == "bom-a");
                    return a.Execucao != null || a.Ultimo != null;
                }, timeoutMs: 15000);
                Checar(subiu83, "#83 IniciarAutomaticos deve subir o bom mesmo com um perfil ruim");
                await runner83.Parar("bom-a");
                var erroGravar83 = "";
                try { var c83 = Config.Ler(); Config.Gravar(c83); } catch (ErroRunner e) { erroGravar83 = e.Message; }
                Checar(erroGravar83.Contains("ruim", StringComparison.Ordinal) && erroGravar83.Contains("Tomcat", StringComparison.Ordinal), "#83 Gravar nomeia perfil e tipo");
                var rem83 = await ExecutarCli("remover", "ruim");
                Checar(rem83.Codigo == 0 && !Config.NomesPerfis(Config.Ler()).Contains("ruim") && Config.NomesPerfis(Config.Ler()).Count() == 2,
                    "#83 pit remover remove o perfil de tipo inválido: " + rem83.Stdout + rem83.Stderr);
                Console.WriteLine("OK #83 perfil de tipo inválido isolado: status, pit status, início automático, Gravar e pit remover");
            }
            finally { Environment.SetEnvironmentVariable("PIT_SEM_AUTOSTART", autoAntes); }
        }
    }

    // #83: registro único de tipos de perfil (padrões, capacidades, pasta de ferramenta, tipo desconhecido)
    {
        Checar(Tipos.Todos.Select(t => t.Id).SequenceEqual(["tomcat", "java", "war", "zip", "npm", "comando"]), "#83 registro deve listar os seis tipos");
        Checar(Tipos.Ler(null) == TipoPerfil.Tomcat && Tipos.Ler("") == TipoPerfil.Tomcat && Tipos.Ler("war") == TipoPerfil.War,
            "#83 tipo ausente é Tomcat (perfis antigos) e id conhecido vira o enum");
        var desconhecido = "";
        try { _ = Tipos.Ler("tomcta", "p1"); } catch (ErroRunner e) { desconhecido = e.Message; }
        Checar(desconhecido.Contains("p1", StringComparison.Ordinal) && desconhecido.Contains("tomcta", StringComparison.Ordinal) &&
            desconhecido.Contains("válidos: tomcat, java, war, zip, npm, comando", StringComparison.Ordinal),
            "#83 tipo desconhecido deve ser erro claro, não Tomcat: " + desconhecido);
        var cfg83 = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            """{"perfis":{"ok":{"tipo":"npm","pasta":"x"},"a":{"tipo":"tomcta"}}}""")!;
        var erroLer = "";
        try { _ = Config.LerPerfil(cfg83, "a"); } catch (ErroRunner e) { erroLer = e.Message; }
        Checar(erroLer.Contains("tomcta", StringComparison.Ordinal), "#83 LerPerfil com tipo desconhecido deve falhar com erro claro");
        cfg83["_versao"] = Config.Versao();
        var erroGravar = "";
        try { Config.Gravar(cfg83); } catch (ErroRunner e) { erroGravar = e.Message; }
        Checar(erroGravar.Contains("tomcta", StringComparison.Ordinal), "#83 Gravar com tipo desconhecido deve ser recusado");

        // padrões por tipo vêm do registro (o perfis.json não grava porta/script)
        var cfgPadroes = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            """{"perfis":{"t":{},"w":{"tipo":"war"},"j":{"tipo":"java"},"z":{"tipo":"zip"},"n":{"tipo":"npm","pasta":"x"},"c":{"tipo":"comando","comando":"echo"},"n2":{"tipo":"npm","pasta":"x","porta":4300,"script":"dev"}}}""")!;
        var tomcat83 = Config.LerPerfil(cfgPadroes, "t");
        Checar(tomcat83.Tipo == TipoPerfil.Tomcat && tomcat83.Porta == 8080 && tomcat83.PortaShutdown == 8005 && tomcat83.PortaDebug == 5005,
            "#83 Tomcat: HTTP 8080, shutdown HTTP-75, debug 5005");
        var war83 = Config.LerPerfil(cfgPadroes, "w");
        Checar(war83.Tipo == TipoPerfil.War && war83.EhTomcat && war83.Porta == 8080 && war83.PortaDebug == 5005, "#83 war: padrões do Tomcat");
        Checar(Config.LerPerfil(cfgPadroes, "j").PortaDebug == 5006 && Config.LerPerfil(cfgPadroes, "z").PortaDebug == 5006,
            "#83 java e zip: debug 5006");
        var npm83 = Config.LerPerfil(cfgPadroes, "n");
        Checar(npm83.Porta == 4200 && npm83.Script == "start" && npm83.Url == "http://localhost:4200/", "#83 npm: porta 4200, script start");
        var npm83b = Config.LerPerfil(cfgPadroes, "n2");
        Checar(npm83b.Porta == 4300 && npm83b.Script == "dev", "#83 npm: o perfil sobrepõe o padrão");
        Checar(Config.LerPerfil(cfgPadroes, "c").Porta == 0, "#83 comando: sem porta padrão");

        // capacidades
        var comando83 = TipoPerfil.Comando.Info();
        Checar(comando83.TemTerminal && !comando83.TemBuild && !comando83.TemDebug && !comando83.TemSync && comando83.AbrirSoComUrl,
            "#83 comando: terminal sim; build, debug e sync não; abrir só com url");
        Checar(TipoPerfil.Tomcat.Info().TemSync && !TipoPerfil.War.Info().TemSync && !TipoPerfil.Npm.Info().TemDebug
            && TipoPerfil.Npm.Info().TemBuild && TipoPerfil.War.Info().PacotePronto && TipoPerfil.Java.Info().TemDebug,
            "#83 capacidades por tipo");
        Checar(TipoPerfil.Tomcat.Info().Aceita("start") && !TipoPerfil.Npm.Info().Aceita("debug"), "#83 Aceita: start vale para todos; debug não vale para npm");

        // perfil novo e catálogo da tela web
        var novoNpm = Tipos.NovoPerfil(TipoPerfil.Npm, (_, inicio) => inicio);
        Checar(novoNpm.ToJsonString() == """{"tipo":"npm","script":"start","porta":4200,"build":"npm run build"}""", "#83 perfil npm novo: " + novoNpm.ToJsonString());
        var novoTomcat = Tipos.NovoPerfil(TipoPerfil.Tomcat, (_, inicio) => inicio);
        Checar(novoTomcat["tipo"] == null && (int?)novoTomcat["porta"] == 8080 && novoTomcat["projetos"] is System.Text.Json.Nodes.JsonArray, "#83 Tomcat novo não grava tipo");
        var catalogo = JsonAux.Serializar(Tipos.Catalogo());
        Checar(catalogo.Contains("\"id\":\"npm\"", StringComparison.Ordinal) && catalogo.Contains("\"porta\":4200", StringComparison.Ordinal)
            && catalogo.Contains("\"shutdownDelta\":75", StringComparison.Ordinal), "#83 catálogo /api/tipos: " + catalogo);

        // pasta de ferramenta válida (um critério só)
        var fer83 = Path.Combine(raiz, "ferramentas-83");
        Directory.CreateDirectory(Path.Combine(fer83, "jdk", "bin"));
        File.WriteAllText(Path.Combine(fer83, "jdk", "bin", So.Exe("java")), "");
        Directory.CreateDirectory(Path.Combine(fer83, "node"));
        File.WriteAllText(Path.Combine(fer83, "node", So.Exe("node")), "");
        Checar(Ferramentas.Valida(Ferramenta.Java, Path.Combine(fer83, "jdk")) && !Ferramentas.Valida(Ferramenta.Tomcat, Path.Combine(fer83, "jdk"))
            && Ferramentas.Valida(Ferramenta.Node, Path.Combine(fer83, "node")) && !Ferramentas.Valida(Ferramenta.Java, null),
            "#83 Ferramentas.Valida por tipo de ferramenta");
        Checar(Ferramentas.Erro(Ferramenta.Java, Path.Combine(fer83, "node"))!.StartsWith("não achei bin/", StringComparison.Ordinal), "#83 mensagem de pasta inválida");
        Console.WriteLine("OK #83 registro único de tipos de perfil: padrões, capacidades, tipo desconhecido e pasta de ferramenta");
    }

    // #84: o tipo da execução é enum no código, mas o JSON (tela, CLI, MCP, HTTP) mantém o texto de sempre;
    // todo tipo de perfil tem a sua estratégia no runner (ExePid passa por ela).
    {
        var textos84 = new (TipoExecucao Tipo, string Texto)[]
        {
            (TipoExecucao.Build, "build"), (TipoExecucao.Tomcat, "tomcat"), (TipoExecucao.Debug, "debug"), (TipoExecucao.Java, "java"),
            (TipoExecucao.Npm, "npm"), (TipoExecucao.Comando, "comando"), (TipoExecucao.Externo, "externo"),
            (TipoExecucao.Reinicio, "reinicio"), (TipoExecucao.Renomear, "renomear"), (TipoExecucao.Remover, "remover"),
        };
        Checar(textos84.Length == Enum.GetValues<TipoExecucao>().Length, "#84 todo TipoExecucao tem texto no teste");
        foreach (var (tipo84, texto84) in textos84)
        {
            var json84 = JsonAux.Serializar(new StatusExecucao { Tipo = tipo84, Pid = 7 });
            Checar(tipo84.Id() == texto84 && json84.Contains("\"tipo\":\"" + texto84 + "\"", StringComparison.Ordinal), "#84 JSON da execução: " + json84);
            Checar(System.Text.Json.JsonSerializer.Deserialize<StatusExecucao>(json84, JsonAux.Opcoes)!.Tipo == tipo84, "#84 JSON volta ao mesmo tipo: " + texto84);
        }
        Checar(JsonAux.Serializar(new Ultimo { Tipo = TipoExecucao.Build, Ok = false }).Contains("\"tipo\":\"build\"", StringComparison.Ordinal), "#84 JSON do último resultado");
        foreach (var info84 in Tipos.Todos)
            Checar(Runner.ExePid(new Perfil { Tipo = info84.Tipo }) is { Length: > 0 }, "#84 estratégia do tipo " + info84.Id);
        Console.WriteLine("OK #84 tipo da execução em enum com o mesmo texto no JSON e estratégia para todo tipo de perfil");
    }

    // #82: X-PIT checado num ponto central (inclui GET /api/versoes) e separação 400 / 500.
    {
        var l82 = new TcpListener(IPAddress.Loopback, 0); l82.Start(); var porta82 = ((IPEndPoint)l82.LocalEndpoint).Port; l82.Stop();
        var srv82 = new Servidor(new Runner(), porta82);
        Checar(await srv82.Iniciar(), "#82 servidor HTTP isolado deveria iniciar");
        try
        {
            using var http82 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + porta82) };
            async Task<(int Codigo, string Corpo)> Pedir82(HttpMethod metodo, string rota, bool xpit, string? corpo = null)
            {
                using var rq = new HttpRequestMessage(metodo, rota);
                if (xpit) rq.Headers.Add("X-PIT", "1");
                if (corpo != null) rq.Content = new StringContent(corpo, Encoding.UTF8, "application/json");
                using var rs = await http82.SendAsync(rq);
                return ((int)rs.StatusCode, await rs.Content.ReadAsStringAsync());
            }

            // todo GET que recebe caminho local recusa sem X-PIT (versoes era o furo)
            var arq82 = Uri.EscapeDataString(Path.Combine(raiz, "pasta82", "v1", "app.war"));
            foreach (var rota in new[] { "/api/versoes?arq=" + arq82, "/api/pastas", "/api/inspecionar?dir=x", "/api/projetos", "/api/mains?modulo=x", "/api/scripts?perfil=x" })
            {
                var (cod, _) = await Pedir82(HttpMethod.Get, rota, xpit: false);
                Checar(cod == 403, $"#82 GET {rota} sem X-PIT deveria ser 403, veio {cod}");
            }
            var (codPost, _) = await Pedir82(HttpMethod.Post, "/api/p/qualquer/stop", xpit: false, "{}");
            Checar(codPost == 403, $"#82 POST sem X-PIT deveria ser 403, veio {codPost}");
            var (codStatus, _) = await Pedir82(HttpMethod.Get, "/api/status", xpit: false);
            Checar(codStatus == 200, $"#82 GET /api/status continua livre, veio {codStatus}");

            // com X-PIT funciona e lista a mesma versão nas pastas irmãs
            Directory.CreateDirectory(Path.Combine(raiz, "pasta82", "v1"));
            Directory.CreateDirectory(Path.Combine(raiz, "pasta82", "v2"));
            File.WriteAllText(Path.Combine(raiz, "pasta82", "v1", "app.war"), "x");
            File.WriteAllText(Path.Combine(raiz, "pasta82", "v2", "app.war"), "y");
            var (codVer, corpoVer) = await Pedir82(HttpMethod.Get, "/api/versoes?arq=" + arq82, xpit: true);
            Checar(codVer == 200 && corpoVer.Contains("v2", StringComparison.Ordinal), $"#82 GET /api/versoes com X-PIT falhou: {codVer} {corpoVer}");

            // erro de validação (ErroRunner) = 400; JSON inválido também
            var (codVal, _) = await Pedir82(HttpMethod.Get, "/api/scripts?perfil=..%2Fruim", xpit: true);
            Checar(codVal == 400, $"#82 erro de validação deveria ser 400, veio {codVal}");
            var (codJson, _) = await Pedir82(HttpMethod.Put, "/api/ajustes", xpit: true, "{ não é json");
            Checar(codJson == 400, $"#82 JSON inválido deveria ser 400, veio {codJson}");

            // erro interno (exceção que não é ErroRunner: caminho com NUL estoura em Path.GetFullPath) = 500
            var (codInt, corpoInt) = await Pedir82(HttpMethod.Get, "/api/pastas?dir=a%00b", xpit: true);
            Checar(codInt == 500 && corpoInt.Contains("erro", StringComparison.Ordinal), $"#82 erro interno deveria ser 500, veio {codInt} {corpoInt}");

            // rota inexistente continua 404
            var (cod404, _) = await Pedir82(HttpMethod.Get, "/api/nao-existe", xpit: true);
            Checar(cod404 == 404, $"#82 rota inexistente deveria ser 404, veio {cod404}");
        }
        finally
        {
            await srv82.Parar();
        }
        Console.WriteLine("OK #82 X-PIT central (inclui /api/versoes) e erros 400/404/500");
    }

    // #85: catálogo único de ações (id, tipos aceitos, rótulo, resultado, mutável/destrutiva) e estado do perfil numa função só.
    {
        var ids85 = CatalogoAcoes.Ids.ToArray();
        Checar(ids85.SequenceEqual(AcaoPerfil.Todas) && ids85.Length == 10 && ids85.Distinct().Count() == 10
            && ids85[0] == "start" && ids85[^1] == "limpar", "#85 ids do catálogo na ordem de sempre: " + string.Join(",", ids85));
        // toda ação que um tipo lista existe no catálogo; Aceita vem do catálogo (universais + as listadas)
        foreach (var t85 in Tipos.Todos)
        {
            foreach (var a85 in t85.Acoes) Checar(CatalogoAcoes.Obter(a85) != null, $"#85 {t85.Id} lista ação fora do catálogo: {a85}");
            foreach (var def85 in CatalogoAcoes.Todas)
                Checar(t85.Aceita(def85.Id) == (def85.Universal || t85.Acoes.Contains(def85.Id)), $"#85 Aceita({t85.Id}, {def85.Id})");
            foreach (var u85 in new[] { "start", "stop", "reiniciar", "limpar" })
                Checar(t85.Aceita(u85), $"#85 {t85.Id} aceita a ação universal {u85}");
        }
        Checar(!TipoPerfil.Npm.Info().Aceita("debug") && TipoPerfil.Comando.Info().Aceita("terminal") && !TipoPerfil.Tomcat.Info().Aceita("terminal")
            && !TipoPerfil.Tomcat.Info().Aceita("nao-existe") && CatalogoAcoes.Obter("nao-existe") is null && CatalogoAcoes.Obter(null) is null,
            "#85 ação fora do catálogo não é aceita por tipo nenhum");
        // mutável / destrutiva
        Checar(CatalogoAcoes.Todas.Where(a => a.Destrutiva).Select(a => a.Id).Order().SequenceEqual(new[] { "limpar", "reiniciar", "stop" })
            && !CatalogoAcoes.Obter("abrir")!.Mutavel && CatalogoAcoes.Obter("start")!.Mutavel && CatalogoAcoes.AlgumaMutavel && CatalogoAcoes.AlgumaDestrutiva,
            "#85 mutável/destrutiva do catálogo");
        // textos de resultado (os mesmos da tela web; o "comando iniciado" que só a web tinha agora vale para a janela também)
        string Msg85(string acao, TipoPerfil tipo, int? copiados = null) => CatalogoAcoes.Obter(acao)!.Mensagem(tipo.Info(), copiados);
        Checar(Msg85("start", TipoPerfil.Comando) == "comando iniciado — acompanhe no log"
            && Msg85("start", TipoPerfil.Npm) == "npm subindo — fica no ar quando compilar (acompanhe no log)"
            && Msg85("start", TipoPerfil.Java) == "pedido: compila o que mudou e sobe — acompanhe no log"
            && Msg85("debug", TipoPerfil.Zip) == "subindo — extrai o pacote se preciso (acompanhe no log)"
            && Msg85("start", TipoPerfil.War) == "subindo — extrai o pacote se preciso (acompanhe no log)"
            && Msg85("start", TipoPerfil.Tomcat) == "iniciar: ok"
            && Msg85("build", TipoPerfil.Zip) == "extraindo o pacote de novo — acompanhe no log"
            && Msg85("build", TipoPerfil.Npm) == "build iniciado — acompanhe no log"
            && Msg85("reiniciar", TipoPerfil.Tomcat) == "reiniciando — para e sobe no mesmo modo (acompanhe no log)"
            && Msg85("sync", TipoPerfil.Tomcat, 3) == "3 arquivo(s) copiado(s)"
            && Msg85("terminal", TipoPerfil.Comando) == "abrir terminal: ok" && Msg85("abrir", TipoPerfil.Npm) == "abrir: ok" && Msg85("stop", TipoPerfil.Java) == "parar: ok",
            "#85 textos de resultado das ações");

        // regra do nome de perfil que a web recebe == Config.NomeValido
        var padrao85 = new System.Text.RegularExpressions.Regex(NomePerfil.Padrao, System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var reservado85 = new System.Text.RegularExpressions.Regex(NomePerfil.Reservado, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        foreach (var nome85 in new[] { "a", "meu-app", "app.v2", "Ação_1", "ünï", "x".PadRight(64, 'x'), "x".PadRight(65, 'x'), "", ".a", "a.", "a b", "a/b", "a\\b", "..", "con", "COM1", "nul.txt", "lpt9", "com10", "console", "a+b", "日本語" })
        {
            var web85 = nome85.Length is > 0 and <= NomePerfil.Max && padrao85.IsMatch(nome85) && !reservado85.IsMatch(nome85);
            Checar(web85 == Config.NomeValido(nome85), $"#85 regra de nome da web difere da do servidor para \"{nome85}\"");
        }

        // estado do perfil: uma função, três textos (cabeçalho, lateral, bandeja) e a cor
        var agora85 = 1_000_000L;
        StatusPerfil S85(TipoPerfil tipo, StatusExecucao? e = null, Ultimo? u = null, bool emUso = false, string? erro = null) =>
            new() { Nome = "p", Tipo = tipo.Info().Familia, Info = tipo.Info(), Porta = 8080, PortaDebug = 5005, EmUso = emUso, Execucao = e, Ultimo = u, Erro = erro };
        StatusExecucao E85(TipoExecucao t, long? pronto = null, bool falha = false) => new() { Tipo = t, Pid = 1, Desde = agora85 - 5000, Pronto = pronto, Falha = falha, LinhaFalha = falha ? "ERRO x" : null };
        void Estado85(string rotulo, StatusPerfil? st, string k, string txt, string pill, string bandeja, string cor, bool rodando = false, bool build = false, bool reinicio = false)
        {
            var est = Estados.EstadoDe(st, agora85);
            Checar(est.K == k && est.Rotulo == txt && est.Texto == pill && est.Bandeja == bandeja && est.Cor == cor && est.Rodando == rodando && est.Build == build && est.Reinicio == reinicio,
                $"#85 estado {rotulo}: {JsonAux.Serializar(est)}");
        }
        Estado85("sem status", null, "parado", "parado", "Parado", "parado", "off");
        Estado85("inválido", S85(TipoPerfil.Tomcat, erro: "tipo ruim"), "erro", "inválido", "Perfil inválido · tipo ruim", "inválido: tipo ruim", "err");
        Estado85("falha", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Tomcat, agora85 - 2000, true)), "erro", "falha", "Falha · ERRO x", "falha: ERRO x", "err", rodando: true);
        Estado85("externo subindo", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Externo)), "ocupado", "subindo", "Iniciando externamente…", "iniciando externamente", "warn", rodando: true);
        Estado85("externo no ar", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Externo, agora85 - 1000)), "externo", "no ar", "No ar · iniciado pelo terminal ou outra instância", "no ar (iniciado externamente)", "dbg", rodando: true);
        Estado85("reinício", S85(TipoPerfil.Java, E85(TipoExecucao.Reinicio)), "ocupado", "reiniciando", "Reiniciando…", "reiniciando", "warn", rodando: true, reinicio: true);
        Estado85("build", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Build)), "ocupado", "build", "Build em andamento · 5s", "build 5s", "warn", build: true);
        Estado85("subindo", S85(TipoPerfil.Npm, E85(TipoExecucao.Npm)), "ocupado", "subindo", "Subindo…", "subindo", "warn", rodando: true);
        Estado85("subindo em debug", S85(TipoPerfil.Java, E85(TipoExecucao.Debug)), "ocupado", "subindo", "Subindo em debug…", "subindo (debug)", "warn", rodando: true);
        Estado85("no ar", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Tomcat, agora85 - 2000)), "noar", "no ar", "No ar · subiu em 3s", "no ar", "ok", rodando: true);
        Estado85("debug", S85(TipoPerfil.Tomcat, E85(TipoExecucao.Debug, agora85 - 2000)), "debug", "debug", "Debug · porta 5005", "debug :5005", "dbg", rodando: true);
        Estado85("externo (java)", S85(TipoPerfil.Java, emUso: true), "externo", "externo", "Executando externamente", "executando externamente", "dbg", rodando: true);
        Estado85("externo (comando)", S85(TipoPerfil.Comando, emUso: true), "externo", "externo", "Executando externamente", "executando externamente", "dbg", rodando: true);
        Estado85("porta ocupada", S85(TipoPerfil.Tomcat, emUso: true), "portaocupada", "porta ocupada", "Porta 8080 ocupada por outro processo", "porta 8080 ocupada", "warn", rodando: true);
        Estado85("última execução falhou", S85(TipoPerfil.Tomcat, u: new Ultimo { Tipo = TipoExecucao.Tomcat, Falha = true, LinhaFalha = "ERRO y" }), "erro", "falha", "Falha · ERRO y", "falha: ERRO y", "err");
        Estado85("caiu", S85(TipoPerfil.Tomcat, u: new Ultimo { Tipo = TipoExecucao.Tomcat, Parado = false, Codigo = 3 }), "erro", "caiu", "Caiu · código 3", "caiu (código 3)", "err");
        Estado85("auto-parado", S85(TipoPerfil.Tomcat, u: new Ultimo { Tipo = TipoExecucao.Tomcat, Parado = true, Motivo = "auto-duracao" }), "parado", "parado", "Parado · auto-parado após duração", "parado", "off");
        Estado85("último build falhou", S85(TipoPerfil.Tomcat, u: new Ultimo { Tipo = TipoExecucao.Build, Ok = false }), "parado", "parado", "Parado · último build falhou", "parado", "off");
        Estado85("build cancelado", S85(TipoPerfil.Tomcat, u: new Ultimo { Tipo = TipoExecucao.Build, Ok = false, Cancelado = true }), "parado", "parado", "Parado", "parado", "off");
        // quando cada botão aparece / habilita
        var parado85 = Estados.EstadoDe(S85(TipoPerfil.Tomcat), agora85);
        var noar85 = Estados.EstadoDe(S85(TipoPerfil.Tomcat, E85(TipoExecucao.Tomcat, agora85 - 2000)), agora85);
        var reinicio85 = Estados.EstadoDe(S85(TipoPerfil.Tomcat, E85(TipoExecucao.Reinicio)), agora85);
        var build85 = Estados.EstadoDe(S85(TipoPerfil.Tomcat, E85(TipoExecucao.Build)), agora85);
        Checar(parado85.Livre && parado85.Atende(Quando.Livre) && !parado85.Atende(Quando.Ocupado) && !parado85.Atende(Quando.Reiniciavel) && !parado85.Atende(Quando.Rodando)
            && noar85.Atende(Quando.Ocupado) && noar85.Atende(Quando.Reiniciavel) && noar85.Atende(Quando.Rodando) && noar85.Atende(Quando.SemBuild)
            && !reinicio85.Atende(Quando.Reiniciavel) && reinicio85.Atende(Quando.Rodando)
            && build85.Atende(Quando.Ocupado) && !build85.Atende(Quando.SemBuild) && !build85.Atende(Quando.Rodando) && build85.Atende(Quando.Sempre),
            "#85 Quando: livre, ocupado, reiniciável, rodando, sem build");
        Checar(CatalogoAcoes.Todas.Where(a => a.Botao).Select(a => a.Id).SequenceEqual(new[] { "start", "debug", "stop", "reiniciar", "build", "sync", "abrir", "terminal" }),
            "#85 botões do cabeçalho: os de sempre (preparar e limpar não ganharam botão)");
        var estJson85 = JsonAux.Serializar(Estados.EstadoDe(S85(TipoPerfil.Tomcat, E85(TipoExecucao.Tomcat, agora85 - 2000)), agora85));
        Checar(estJson85.Contains("\"k\":\"noar\"", StringComparison.Ordinal) && estJson85.Contains("\"cor\":\"ok\"", StringComparison.Ordinal)
            && estJson85.Contains("\"livre\":false", StringComparison.Ordinal), "#85 JSON do estado: " + estJson85);

        // runner: ação fora do catálogo continua recusada (e vai para o log do perfil)
        var runner85 = new Runner();
        var recusou85 = false;
        try { await runner85.Acao("qualquer", "nao-existe"); } catch (ErroRunner ex) { recusou85 = ex.Message == "ação desconhecida: nao-existe"; }
        Checar(recusou85, "#85 Runner.Acao recusa ação fora do catálogo");

        // HTTP: /api/capacidades (sem X-PIT, como /api/tipos), estado dentro de /api/status, ação desconhecida recusada
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"), "{\n  \"perfis\": {\n    \"Cat85\": { \"tipo\": \"comando\", \"comando\": \"echo teste\" }\n  }\n}\n");
        var l85 = new TcpListener(IPAddress.Loopback, 0); l85.Start(); var porta85 = ((IPEndPoint)l85.LocalEndpoint).Port; l85.Stop();
        var srv85 = new Servidor(runner85, porta85);
        Checar(await srv85.Iniciar(), "#85 servidor HTTP isolado deveria iniciar");
        try
        {
            using var http85 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + porta85) };
            async Task<(int Codigo, string Corpo)> Pedir85(HttpMethod metodo, string rota, bool xpit = true)
            {
                using var rq = new HttpRequestMessage(metodo, rota);
                if (xpit) rq.Headers.Add("X-PIT", "1");
                if (metodo != HttpMethod.Get) rq.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var rs = await http85.SendAsync(rq);
                return ((int)rs.StatusCode, await rs.Content.ReadAsStringAsync());
            }
            var (codCap, corpoCap) = await Pedir85(HttpMethod.Get, "/api/capacidades", xpit: false);
            var cap85 = System.Text.Json.Nodes.JsonNode.Parse(corpoCap)!;
            var acoes85 = cap85["acoes"]!.AsArray();
            Checar(codCap == 200 && acoes85.Select(a => (string)a!["id"]!).SequenceEqual(ids85), "#85 GET /api/capacidades: " + corpoCap);
            var debug85 = acoes85.Single(a => (string)a!["id"]! == "debug")!;
            Checar(debug85["tipos"]!.AsArray().Select(t => (string)t!).Order().SequenceEqual(new[] { "java", "tomcat", "war", "zip" }) && (bool)debug85["botao"]! && (string)debug85["mostrar"]! == "livre",
                "#85 /api/capacidades: debug aceito por tomcat, war, java e zip, botão só com o perfil livre: " + debug85);
            var stop85 = acoes85.Single(a => (string)a!["id"]! == "stop")!;
            Checar((bool)stop85["destrutiva"]! && stop85["tipos"]!.AsArray().Count == Tipos.Todos.Count && (string)stop85["rotulo"]! == "Parar", "#85 /api/capacidades: stop destrutiva, todos os tipos");
            var start85 = acoes85.Single(a => (string)a!["id"]! == "start")!;
            Checar(start85["resultados"]!.AsArray().Any(r => (string)r!["texto"]! == "comando iniciado — acompanhe no log" && r["tipos"]!.AsArray().Select(t => (string)t!).SequenceEqual(new[] { "comando" })),
                "#85 /api/capacidades: texto de resultado do start por tipo");
            Checar((string)cap85["nome"]!["mensagem"]! == NomePerfil.Mensagem && (int)cap85["nome"]!["max"]! == 64, "#85 /api/capacidades: regra do nome de perfil");

            var (codSt, corpoSt) = await Pedir85(HttpMethod.Get, "/api/status", xpit: false);
            Checar(codSt == 200 && corpoSt.Contains("\"estado\":{\"k\":\"parado\",\"rotulo\":\"parado\",\"texto\":\"Parado\",\"bandeja\":\"parado\"", StringComparison.Ordinal), "#85 /api/status traz o estado de cada perfil: " + corpoSt);

            // ação fora do catálogo: a rota nem existe (404); sem X-PIT continua barrada como antes (403)
            var (codDes, _) = await Pedir85(HttpMethod.Post, "/api/p/Cat85/nao-existe");
            Checar(codDes == 404, $"#85 ação desconhecida deveria ser 404, veio {codDes}");
            var (codSemPit, _) = await Pedir85(HttpMethod.Post, "/api/p/Cat85/nao-existe", xpit: false);
            Checar(codSemPit == 403, $"#85 POST sem X-PIT continua 403, veio {codSemPit}");
            var (codAb, corpoAb) = await Pedir85(HttpMethod.Post, "/api/p/Cat85/abrir");
            Checar(codAb == 400 && corpoAb.Contains("sem URL", StringComparison.Ordinal), $"#85 abrir sem URL segue 400: {codAb} {corpoAb}");
        }
        finally
        {
            await srv85.Parar();
        }

        // MCP: enum, allowlist e anotações saem do catálogo; ferramenta sem efeito declarado nem compila
        var tools85 = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Pitstop.Cli.Mcp.Ferramentas))!.AsArray();
        var acaoTool85 = tools85.Single(t => (string)t!["name"]! == "pitstop_action")!;
        var enum85 = acaoTool85["inputSchema"]!["properties"]!["acao"]!["enum"]!.AsArray().Select(x => (string)x!).ToArray();
        Checar(enum85.SequenceEqual(ids85), "#85 MCP: enum de pitstop_action = catálogo");
        Checar((string)acaoTool85["description"]! == "Ações de perfil pela API local: start, debug, stop, reiniciar, build, sync, preparar, abrir, terminal ou limpar. Confirme ações destrutivas.",
            "#85 MCP: descrição de pitstop_action lista as ações do catálogo");
        Checar(!(bool)acaoTool85["annotations"]!["readOnlyHint"]! && (bool)acaoTool85["annotations"]!["destructiveHint"]!, "#85 MCP: pitstop_action é mutável e destrutiva");
        var somenteLeitura85 = new[] { "pitstop_status", "pitstop_profiles", "pitstop_profile", "pitstop_logs", "pitstop_projects", "pitstop_inspect", "pitstop_folders", "pitstop_tomcats",
            "pitstop_java_mains", "pitstop_npm_scripts", "pitstop_package_versions", "pitstop_settings" };
        var altera85 = new[] { "pitstop_save_profile", "pitstop_rename_profile", "pitstop_update_settings", "pitstop_show_window" };
        var destroi85 = new[] { "pitstop_delete_profile", "pitstop_shutdown" };
        Checar(tools85.Count == somenteLeitura85.Length + altera85.Length + destroi85.Length + 1, "#85 MCP: toda ferramenta tem o efeito conferido neste teste");
        foreach (var t85 in tools85)
        {
            var n85 = (string)t85!["name"]!;
            var ro = (bool)t85["annotations"]!["readOnlyHint"]!; var des = (bool)t85["annotations"]!["destructiveHint"]!;
            if (n85 == "pitstop_action") continue;
            Checar(somenteLeitura85.Contains(n85) ? ro && !des : altera85.Contains(n85) ? !ro && !des : destroi85.Contains(n85) && !ro && des, $"#85 MCP: anotações de {n85}");
        }
        Console.WriteLine("OK #85 catálogo único de ações e estados: tipos aceitos, textos, estado do perfil, /api/capacidades, /api/status, runner e MCP");
    }

    // #86: operações de perfil no Core (validar, salvar com versão, criar, duplicar, mesclar, perfil novo/detectado) e as rotas HTTP
    {
        var arquivo86 = Path.Combine(raiz, "config", "perfis.json");
        System.Text.Json.Nodes.JsonObject J86(string json) => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!;
        string Erro86(Action a) { try { a(); return ""; } catch (ErroRunner e) { return e.Message; } }

        // validar: os textos da janela (as mesmas regras servem a janela, a tela web e o MCP)
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"java","modulo":"x"}"""))) == "informe a classe main", "#86 Validar: java sem classe main");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"java","mainClass":"A"}"""))) == "informe o módulo Maven da aplicação", "#86 Validar: java sem módulo");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"npm","script":"dev"}"""))) == "informe a pasta do package.json", "#86 Validar: npm sem pasta");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"npm","pasta":"x"}"""))) == "informe o script do package.json", "#86 Validar: npm sem script");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"zip"}"""))) == "informe o pacote (.zip ou .jar)", "#86 Validar: zip sem pacote");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"comando"}"""))) == "informe o comando", "#86 Validar: comando vazio");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"comando","comando":"x","porta":70000}"""))) == "porta precisa estar entre 1 e 65535", "#86 Validar: porta do comando");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"comando","comando":"x","timeoutExecucaoSeg":-1}"""))) == "tempo limite precisa ser maior que zero", "#86 Validar: timeout do comando");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"autoPararAposSeg":-5}"""))) == "auto-parada precisa ser maior que zero", "#86 Validar: auto-parada");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"porta":8080,"portaDebug":8080}"""))) == "portas repetidas no perfil", "#86 Validar: portas repetidas");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"war","artefatos":[{"ativo":true}]}"""))) == "war sem arquivo (aba Pacotes)", "#86 Validar: war sem arquivo");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"artefatos":[{"contexto":"/a/b"},{"contexto":"A#B"}]}"""))) == "dois artefatos marcados com o mesmo contexto", "#86 Validar: contexto repetido");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"tipo":"war","artefatos":[{"war":"x/v1/app.war"},{"war":"y/APP.war"}]}"""))) == "dois artefatos marcados com o mesmo contexto", "#86 Validar: war sem contexto usa o nome do arquivo");
        Checar(Erro86(() => OperacoesPerfil.Validar(J86("""{"porta":8080,"portaDebug":5005,"autoPararAposSeg":8080,"artefatos":[{"contexto":"/a"},{"contexto":"/b"}]}"""))) == "", "#86 Validar: perfil bom passa (auto-parada não conta como porta)");

        // migração do formato antigo na leitura: Tomcat sem "projetos" ganha a lista dos repos dos artefatos; o arquivo só muda quando alguém salva
        var antigo86 = "{\n  \"perfis\": {\n    \"velho\": { \"artefatos\": [ { \"repo\": \"C:/p/a\" }, { \"repo\": \"C:/p/A\" }, { \"repo\": \"C:/p/b\" } ] },\n"
            + "    \"npm\": { \"tipo\": \"npm\", \"pasta\": \"x\", \"artefatos\": [ { \"repo\": \"z\" } ] },\n    \"novo\": { \"projetos\": [\"C:/q\"], \"artefatos\": [ { \"repo\": \"C:/p/a\" } ] }\n  }\n}\n";
        File.WriteAllText(arquivo86, antigo86);
        var lido86 = Config.Ler();
        Checar(string.Join("|", ((System.Text.Json.Nodes.JsonArray)lido86["perfis"]!["velho"]!["projetos"]!).Select(x => (string)x!)) == "C:/p/a|C:/p/b", "#86 Config.Ler migra o formato antigo: " + lido86["perfis"]!["velho"]);
        Checar(lido86["perfis"]!["npm"]!["projetos"] == null && ((System.Text.Json.Nodes.JsonArray)lido86["perfis"]!["novo"]!["projetos"]!).Count == 1, "#86 migração só no Tomcat sem projetos");
        Checar(File.ReadAllText(arquivo86) == antigo86, "#86 ler não regrava o arquivo");

        File.WriteAllText(arquivo86, "{\"perfis\":{\"nulo\":{\"projetos\":null,\"artefatos\":[{\"repo\":\"C:/p/a\"}]}}}");
        Checar(string.Join("|", ((System.Text.Json.Nodes.JsonArray)Config.Ler()["perfis"]!["nulo"]!["projetos"]!).Select(x => (string)x!)) == "C:/p/a", "#86 projetos null migra como ausente");

        // HTTP
        File.WriteAllText(arquivo86, "{\n  \"perfis\": {\n    \"base86\": { \"tipo\": \"comando\", \"comando\": \"echo um\", \"porta\": 9300 },\n"
            + "    \"tc86\": { \"porta\": 8080, \"portaDebug\": 5005, \"portaShutdown\": 8005, \"url\": \"http://localhost:8080/x/\", \"artefatos\": [] }\n  }\n}\n");
        var l86 = new TcpListener(IPAddress.Loopback, 0); l86.Start(); var porta86 = ((IPEndPoint)l86.LocalEndpoint).Port; l86.Stop();
        var runner86 = new Runner();
        var srv86 = new Servidor(runner86, porta86);
        Checar(await srv86.Iniciar(), "#86 servidor HTTP isolado deveria iniciar");
        try
        {
            using var http86 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + porta86) };
            async Task<(int Codigo, string Corpo, System.Net.Http.Headers.HttpResponseHeaders Cab)> Pedir86(HttpMethod metodo, string rota, string? corpo = null, bool xpit = true)
            {
                using var rq = new HttpRequestMessage(metodo, rota);
                if (xpit) rq.Headers.Add("X-PIT", "1");
                if (corpo != null) rq.Content = new StringContent(corpo, Encoding.UTF8, "application/json");
                using var rs = await http86.SendAsync(rq);
                return ((int)rs.StatusCode, await rs.Content.ReadAsStringAsync(), rs.Headers);
            }
            async Task<string> Versao86() => (await Pedir86(HttpMethod.Get, "/api/cfg")).Cab.GetValues("X-Versao").Single();
            string Esc86(string s) => System.Text.Json.JsonSerializer.Serialize(s);
            string Nomes86() => string.Join(",", Config.NomesPerfis(Config.Ler()));
            const string conflito86 = "perfis.json mudou fora desta tela (outra aba ou edição manual): recarregue a tela (F5) e refaça a alteração";

            // versão: o cabeçalho de GET /api/cfg e GET /api/versao são a mesma que o Core conhece
            var v0 = await Versao86();
            var (codVer, corpoVer, _) = await Pedir86(HttpMethod.Get, "/api/versao");
            Checar(v0 == Config.Versao() && codVer == 200 && corpoVer.Contains(Esc86(v0), StringComparison.Ordinal), "#86 X-Versao e /api/versao devolvem a versão do arquivo");

            // rotas novas barram sem X-PIT (POST/PUT por serem escrita; o GET que lê caminho local pela lista central)
            foreach (var (metodo, rota) in new[] { (HttpMethod.Post, "/api/validar"), (HttpMethod.Put, "/api/p/base86"), (HttpMethod.Post, "/api/perfis"),
                (HttpMethod.Post, "/api/p/base86/duplicar"), (HttpMethod.Post, "/api/p/base86/mesclar"), (HttpMethod.Get, "/api/perfil-de-projeto?dir=x") })
                Checar((await Pedir86(metodo, rota, "{}", xpit: false)).Codigo == 403, $"#86 {metodo} {rota} sem X-PIT deveria ser 403");

            foreach (var (metodo, rota) in new[] { (HttpMethod.Post, "/api/validar"), (HttpMethod.Put, "/api/p/base86"), (HttpMethod.Post, "/api/perfis"), (HttpMethod.Post, "/api/p/base86/duplicar"), (HttpMethod.Post, "/api/p/base86/mesclar") })
                Checar((await Pedir86(metodo, rota, "{ não é json")).Codigo == 400, $"#86 {metodo} {rota} com JSON inválido deveria ser 400");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/nao-existe/duplicar", "{\"para\":\"z86\",\"versao\":" + Esc86(await Versao86()) + ",\"perfil\":{\"porta\":1}}")).Codigo == 400 && !Nomes86().Contains("z86", StringComparison.Ordinal), "#86 duplicar de origem inexistente é recusado mesmo com perfil no corpo");

            // validar
            var (codV1, corpoV1, _) = await Pedir86(HttpMethod.Post, "/api/validar", """{"perfil":{"tipo":"npm","script":"dev"}}""");
            Checar(codV1 == 400 && corpoV1.Contains("informe a pasta do package.json", StringComparison.Ordinal), $"#86 POST /api/validar recusa: {codV1} {corpoV1}");
            Checar((await Pedir86(HttpMethod.Post, "/api/validar", """{"perfil":{"tipo":"npm","pasta":"x","script":"dev"}}""")).Codigo == 200, "#86 POST /api/validar aceita o perfil bom");
            Checar((await Pedir86(HttpMethod.Post, "/api/validar", "{}")).Codigo == 400, "#86 POST /api/validar sem perfil é 400");

            // salvar: grava só o perfil, devolve a versão nova; a próxima gravação com ela passa
            var antes86 = File.ReadAllText(arquivo86);
            var (codS, corpoS, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(v0)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"echo dois\",\"porta\":9300}}"));
            var v1 = (string)System.Text.Json.Nodes.JsonNode.Parse(corpoS)!["versao"]!;
            Checar(codS == 200 && v1 == Config.Versao() && v1 != v0 && (string)Config.Ler()["perfis"]!["base86"]!["comando"]! == "echo dois" && Config.Ler()["perfis"]!["tc86"] != null,
                $"#86 PUT /api/p/{{nome}} salva e devolve a versão nova: {codS} {corpoS}");
            Checar(File.Exists(arquivo86 + ".bak"), "#86 salvar mantém o .bak");
            var (codS2, _, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(v1)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"echo tres\",\"porta\":9300}}"));
            Checar(codS2 == 200, "#86 salvar com a versão devolvida passa na conferência");

            // conflito de versão: a versão antiga (outra aba) é recusada com o mesmo código e a mesma mensagem de sempre; o arquivo não muda
            var depoisS = File.ReadAllText(arquivo86);
            var (codC, corpoC, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(v0)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"echo velho\",\"porta\":9300}}"));
            Checar(codC == 400 && (string)System.Text.Json.Nodes.JsonNode.Parse(corpoC)!["erro"]! == conflito86 && File.ReadAllText(arquivo86) == depoisS, $"#86 salvar com versão antiga é recusado (400) sem mexer no arquivo: {codC} {corpoC}");
            var (codSV, corpoSV, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", """{"perfil":{"tipo":"comando","comando":"x"}}""");
            Checar(codSV == 400 && corpoSV.Contains("gravar exige a versão atual de perfis.json", StringComparison.Ordinal), $"#86 salvar sem versão é recusado: {codSV} {corpoSV}");
            // edição manual por fora também conflita
            var vManual = await Versao86();
            File.WriteAllText(arquivo86, File.ReadAllText(arquivo86).Replace("echo tres", "echo manual"));
            Checar((await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(vManual)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"echo web\",\"porta\":9300}}"))).Codigo == 400, "#86 edição manual do arquivo conflita com a versão lida antes");

            // salvar recusado pela validação deixa o arquivo como estava (rollback)
            var vOk = await Versao86();
            var intacto86 = File.ReadAllText(arquivo86);
            var (codSI, corpoSI, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(vOk)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"\",\"porta\":9300}}"));
            Checar(codSI == 400 && corpoSI.Contains("informe o comando", StringComparison.Ordinal) && File.ReadAllText(arquivo86) == intacto86 && Config.Versao() == vOk, $"#86 salvar inválido: 400 e arquivo intacto: {codSI} {corpoSI}");
            var (codSG, corpoSG, _) = await Pedir86(HttpMethod.Put, "/api/p/base86", ("{\"versao\":" + (Esc86(vOk)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"x\",\"pasta\":" + (Esc86(Path.Combine(raiz, "pasta-que-nao-existe"))) + "}}"));
            Checar(codSG == 400 && corpoSG.Contains("pasta não existe", StringComparison.Ordinal) && File.ReadAllText(arquivo86) == intacto86, $"#86 salvar recusado pela gravação também não muda o arquivo: {codSG} {corpoSG}");
            Checar((await Pedir86(HttpMethod.Put, "/api/p/nao-existe", ("{\"versao\":" + (Esc86(vOk)) + ",\"perfil\":{\"comando\":\"x\"}}"))).Codigo == 400, "#86 salvar perfil que não existe é 400");

            // criar
            var (codN1, corpoN1, _) = await Pedir86(HttpMethod.Post, "/api/perfis", ("{\"nome\":\"novo86\",\"versao\":" + (Esc86(vOk)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"echo novo\"}}"));
            Checar(codN1 == 200 && Nomes86() == "base86,tc86,novo86", $"#86 POST /api/perfis cria o perfil: {codN1} {corpoN1}");
            var (codN2, corpoN2, _) = await Pedir86(HttpMethod.Post, "/api/perfis", ("{\"nome\":\"novo86\",\"versao\":" + (Esc86(await Versao86())) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"x\"}}"));
            Checar(codN2 == 400 && corpoN2.Contains("Já existe um perfil novo86", StringComparison.Ordinal), $"#86 criar com nome existente: {codN2} {corpoN2}");
            var (codN3, corpoN3, _) = await Pedir86(HttpMethod.Post, "/api/perfis", ("{\"nome\":\"../x\",\"versao\":" + (Esc86(await Versao86())) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"x\"}}"));
            Checar(codN3 == 400 && corpoN3.Contains(NomePerfil.Mensagem, StringComparison.Ordinal) && Nomes86() == "base86,tc86,novo86", $"#86 criar com nome inválido: {codN3} {corpoN3}");
            var (codN4, corpoN4, _) = await Pedir86(HttpMethod.Post, "/api/perfis", ("{\"nome\":\"velho86\",\"versao\":" + (Esc86(vOk)) + ",\"perfil\":{\"tipo\":\"comando\",\"comando\":\"x\"}}"));
            Checar(codN4 == 400 && (string)System.Text.Json.Nodes.JsonNode.Parse(corpoN4)!["erro"]! == conflito86 && !Nomes86().Contains("velho86", StringComparison.Ordinal), $"#86 criar com versão antiga conflita: {codN4} {corpoN4}");
            var (codN5, corpoN5, _) = await Pedir86(HttpMethod.Post, "/api/perfis", ("{\"nome\":\"ruim86\",\"versao\":" + (Esc86(await Versao86())) + ",\"perfil\":{\"tipo\":\"tomcta\"}}"));
            Checar(codN5 == 400 && corpoN5.Contains("tomcta", StringComparison.Ordinal) && !Nomes86().Contains("ruim86", StringComparison.Ordinal), $"#86 criar com tipo desconhecido é recusado e não grava: {codN5} {corpoN5}");

            // duplicar: portas livres (uma regra só: de 10 em 10 a partir da seguinte), sem shutdown nem url; o que a tela editou é o que vale
            var (codD1, corpoD1, _) = await Pedir86(HttpMethod.Post, "/api/p/tc86/duplicar", ("{\"para\":\"tc86-copia\",\"versao\":" + (Esc86(await Versao86())) + "}"));
            var dup1 = Config.Ler()["perfis"]!["tc86-copia"]!;
            Checar(codD1 == 200 && (int)dup1["porta"]! == 8081 && (int)dup1["portaDebug"]! == 5006 && dup1["portaShutdown"] == null && dup1["url"] == null, $"#86 duplicar: portas 8081/5006, sem shutdown e url: {codD1} {corpoD1} {dup1}");
            var (codD2, _, _) = await Pedir86(HttpMethod.Post, "/api/p/tc86/duplicar", ("{\"para\":\"tc86-copia2\",\"versao\":" + (Esc86(await Versao86())) + ",\"perfil\":{\"porta\":8080,\"portaDebug\":5005,\"vmArgs\":\"-Xmx9m\",\"artefatos\":[]}}"));
            var dup2 = Config.Ler()["perfis"]!["tc86-copia2"]!;
            Checar(codD2 == 200 && (int)dup2["porta"]! == 8091 && (int)dup2["portaDebug"]! == 5016 && (string)dup2["vmArgs"]! == "-Xmx9m", $"#86 duplicar: 8081 ocupada pela primeira cópia, vai para 8091 (de 10 em 10); usa o perfil enviado: {dup2}");
            var (codD3, corpoD3, _) = await Pedir86(HttpMethod.Post, "/api/p/tc86/duplicar", ("{\"para\":\"tc86-copia\",\"versao\":" + (Esc86(await Versao86())) + "}"));
            Checar(codD3 == 400 && corpoD3.Contains("Já existe um perfil tc86-copia", StringComparison.Ordinal), $"#86 duplicar para nome existente: {codD3} {corpoD3}");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/tc86/duplicar", ("{\"para\":\"x86\",\"versao\":" + (Esc86(v0)) + "}"))).Codigo == 400 && !Nomes86().Contains("x86", StringComparison.Ordinal), "#86 duplicar com versão antiga conflita");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/nao-existe/duplicar", ("{\"para\":\"y86\",\"versao\":" + (Esc86(await Versao86())) + "}"))).Codigo == 400, "#86 duplicar perfil que não existe é 400");

            // perfil novo: portas livres do perfis.json atual
            var (codNv, corpoNv, _) = await Pedir86(HttpMethod.Get, "/api/novo?tipo=npm");
            Checar(codNv == 200 && corpoNv == """{"tipo":"npm","script":"start","porta":4200,"build":"npm run build"}""", $"#86 GET /api/novo?tipo=npm: {corpoNv}");
            var (_, corpoNt, _) = await Pedir86(HttpMethod.Get, "/api/novo");
            var novoTc86 = System.Text.Json.Nodes.JsonNode.Parse(corpoNt)!;
            Checar((int)novoTc86["porta"]! == 8090 && (int)novoTc86["portaDebug"]! == 5015 && novoTc86["tipo"] == null, $"#86 Tomcat novo pula as portas em uso (8080, 8081, 8091): {corpoNt}");
            Checar((await Pedir86(HttpMethod.Get, "/api/novo?tipo=tomcta")).Codigo == 400, "#86 GET /api/novo com tipo desconhecido é 400");

            // perfil de projeto detectado
            var pasta86 = Path.Combine(raiz, "proj86");
            Directory.CreateDirectory(pasta86);
            File.WriteAllText(Path.Combine(pasta86, "package.json"), """{"scripts":{"build":"x","dev":"vite"}}""");
            var (codP, corpoP, _) = await Pedir86(HttpMethod.Get, "/api/perfil-de-projeto?dir=" + Uri.EscapeDataString(pasta86));
            var det86 = System.Text.Json.Nodes.JsonNode.Parse(corpoP)!;
            Checar(codP == 200 && (string)det86["nome"]! == "proj86" && (string)det86["tipo"]! == "npm" && (string)det86["perfil"]!["tipo"]! == "npm"
                && (string)det86["perfil"]!["script"]! == "dev" && (string)det86["perfil"]!["pasta"]! == Path.GetFullPath(pasta86) && (int)det86["perfil"]!["porta"]! == 4200, $"#86 GET /api/perfil-de-projeto (npm): {codP} {corpoP}");
            var pomDir86 = Path.Combine(raiz, "java86");
            Directory.CreateDirectory(pomDir86);
            File.WriteAllText(Path.Combine(pomDir86, "pom.xml"), "<project><modelVersion>4.0.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1</version></project>");
            var javaPerfil86 = OperacoesPerfil.PerfilDeProjeto(InspecaoProjeto.Inspecionar(pomDir86));
            Checar((string)javaPerfil86["tipo"]! == "java" && (string)javaPerfil86["modulo"]! == Path.GetFullPath(pomDir86) && (int)javaPerfil86["portaDebug"]! == 5026, "#86 PerfilDeProjeto (java; debug 5006 e 5016 já usados pelas cópias): " + javaPerfil86);
            Checar((await Pedir86(HttpMethod.Get, "/api/perfil-de-projeto?dir=" + Uri.EscapeDataString(Path.Combine(raiz, "vazio86")))).Codigo == 400, "#86 pasta que não existe é 400");

            // mesclar (MCP): cria e altera só os campos enviados, sem versão nem arquivo inteiro
            var (codM1, _, _) = await Pedir86(HttpMethod.Post, "/api/p/mcp86/mesclar", """{"dados":{"tipo":"comando","comando":"echo ok","shell":"auto"}}""");
            var (codM2, _, _) = await Pedir86(HttpMethod.Post, "/api/p/mcp86/mesclar", """{"dados":{"autoIniciar":false}}""");
            var mcp86 = Config.Ler()["perfis"]!["mcp86"]!;
            Checar(codM1 == 200 && codM2 == 200 && (string)mcp86["comando"]! == "echo ok" && (bool)mcp86["autoIniciar"]! == false && (string)mcp86["shell"]! == "auto", "#86 mesclar cria e preserva os demais campos: " + mcp86);
            Checar((await Pedir86(HttpMethod.Post, "/api/p/mcp86/mesclar", """{"dados":{"tipo":"tomcta"}}""")).Codigo == 400 && (string)Config.Ler()["perfis"]!["mcp86"]!["tipo"]! == "comando", "#86 mesclar inválido é recusado e não grava");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/..%2Fx/mesclar", """{"dados":{}}""")).Codigo == 404, "#86 mesclar com nome fora do padrão não casa a rota");

            // renomear e remover continuam conferindo a versão (mesma recusa); com a versão atual funcionam
            var vAtual = await Versao86();
            var (codR1, corpoR1, _) = await Pedir86(HttpMethod.Post, "/api/p/mcp86/renomear", ("{\"para\":\"mcp86b\",\"versao\":" + (Esc86(v0)) + "}"));
            Checar(codR1 == 400 && (string)System.Text.Json.Nodes.JsonNode.Parse(corpoR1)!["erro"]! == conflito86 && Config.Ler()["perfis"]!["mcp86"] != null, $"#86 renomear com versão antiga conflita: {codR1} {corpoR1}");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/mcp86/renomear", ("{\"para\":\"mcp86b\",\"versao\":" + (Esc86(vAtual)) + "}"))).Codigo == 200 && Config.Ler()["perfis"]!["mcp86b"] != null, "#86 renomear com a versão atual funciona");
            var (codR2, corpoR2, _) = await Pedir86(HttpMethod.Post, "/api/p/mcp86b/remover", ("{\"versao\":" + (Esc86(v0)) + "}"));
            Checar(codR2 == 400 && (string)System.Text.Json.Nodes.JsonNode.Parse(corpoR2)!["erro"]! == conflito86 && Config.Ler()["perfis"]!["mcp86b"] != null, $"#86 remover com versão antiga conflita: {codR2} {corpoR2}");
            Checar((await Pedir86(HttpMethod.Post, "/api/p/mcp86b/remover", ("{\"versao\":" + (Esc86(await Versao86())) + "}"))).Codigo == 200 && Config.Ler()["perfis"]!["mcp86b"] == null, "#86 remover com a versão atual funciona");

            // PUT /api/cfg (arquivo inteiro) segue aceito para quem já o usa, com a conferência de versão
            var cfgInteiro = await Pedir86(HttpMethod.Get, "/api/cfg");
            Checar(cfgInteiro.Corpo.Contains("\"_versao\"", StringComparison.Ordinal), "#86 GET /api/cfg segue trazendo _versao no corpo");
            Checar((await Pedir86(HttpMethod.Put, "/api/cfg", cfgInteiro.Corpo)).Codigo == 200, "#86 PUT /api/cfg segue aceito");
        }
        finally
        {
            await srv86.Parar();
        }

        // operações direto no Core: rollback (nada muda em caso de erro) e a regra única de porta livre
        File.WriteAllText(arquivo86, "{\n  \"perfis\": {\n    \"a\": { \"porta\": 8080, \"portaDebug\": 5005 }\n  }\n}\n");
        var vCore = Config.Versao();
        var bytes86 = File.ReadAllBytes(arquivo86);
        Checar(Erro86(() => OperacoesPerfil.Salvar("a", J86("""{"porta":1,"portaDebug":1}"""), vCore)) == "portas repetidas no perfil" && File.ReadAllBytes(arquivo86).SequenceEqual(bytes86), "#86 Salvar inválido não toca o arquivo");
        Checar(Erro86(() => OperacoesPerfil.Salvar("a", J86("""{"porta":2}"""), "0-velha")) == "perfis.json mudou fora desta tela (outra aba ou edição manual): recarregue a tela (F5) e refaça a alteração", "#86 Salvar com versão antiga: mesma mensagem de sempre");
        var vNova = OperacoesPerfil.Salvar("a", J86("""{"porta":8085,"portaDebug":5005}"""), vCore);
        Checar(vNova == Config.Versao() && (int)Config.Ler()["perfis"]!["a"]!["porta"]! == 8085, "#86 Salvar devolve a versão do arquivo gravado");
        var cfgPortas = J86("""{"perfis":{"x":{"porta":8080,"portaDebug":5005},"y":{"porta":8091,"portaShutdown":8105}}}""");
        Checar(OperacoesPerfil.PortaLivre(cfgPortas, 8081) == 8081 && OperacoesPerfil.PortaLivre(cfgPortas, 8080) == 8090 && OperacoesPerfil.PortaLivre(cfgPortas, 8091) == 8101 && OperacoesPerfil.PortaLivre(cfgPortas, 5005) == 5015,
            "#86 PortaLivre: de 10 em 10, pulando porta, debug e o shutdown (HTTP − 75) dos outros perfis");
        Console.WriteLine("OK #86 operações de perfil no Core: validar, salvar com versão, criar, duplicar, mesclar, perfil novo e detectado, migração e rotas HTTP");
    }

    // #87: pit up/start/restart pelo caminho do Runner (a mesma validação da tela), um cenário por tipo de perfil.
    {
        var fx87 = Path.Combine(raiz, "fx87");
        void Gravar87(string caminho, string texto)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            File.WriteAllText(caminho, texto);
            // scripts de mentira (npm, catalina, java) precisam de permissão de execução no Linux
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(caminho, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        int PortaLivre87()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        // Tomcat de mentira: o catalina só mostra os argumentos e sai com 4
        var tomcat87 = Path.Combine(fx87, "tomcat-home");
        Gravar87(Path.Combine(tomcat87, "bin", So.Catalina),
            So.Windows ? "@echo off\r\necho CATALINA %*\r\nexit /b 4\r\n" : "#!/bin/sh\necho CATALINA \"$@\"\nexit 4\n");
        Gravar87(Path.Combine(tomcat87, "conf", "server.xml"), "<Server port=\"8005\"><Service><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");
        Gravar87(Path.Combine(tomcat87, "conf", "logging.properties"), "handlers=java.util.logging.ConsoleHandler\n");
        Gravar87(Path.Combine(tomcat87, "lib", "catalina.jar"), "fake");
        var java87 = Path.Combine(fx87, "jdk");
        Gravar87(Path.Combine(java87, "bin", So.Exe("java")), "nao e uma JVM");
        var repo87 = Path.Combine(fx87, "repo");
        Gravar87(Path.Combine(repo87, "pom.xml"), "<project><modelVersion>4.0.0</modelVersion><groupId>f</groupId><artifactId>f</artifactId><version>1</version></project>");
        Gravar87(Path.Combine(repo87, "target", "app", "WEB-INF", "web.xml"), "<web-app/>");
        var war87 = Path.Combine(fx87, "release.war");
        using (var z87 = System.IO.Compression.ZipFile.Open(war87, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var w87 = new StreamWriter(z87.CreateEntry("WEB-INF/web.xml").Open());
            w87.Write("<web-app/>");
        }
        // npm de mentira: node vazio e um npm que mostra os argumentos e sai com 2
        var npm87 = Path.Combine(fx87, "npm-app");
        Gravar87(Path.Combine(fx87, So.Exe("node")), "fake node");
        Gravar87(Path.Combine(fx87, So.Lancador("npm")),
            So.Windows ? "@echo off\r\necho NPM %*\r\nexit /b 2\r\n" : "#!/bin/sh\necho NPM \"$@\"\nexit 2\n");
        Gravar87(Path.Combine(npm87, "package.json"), "{\"scripts\":{\"dev\":\"echo r\"}}");
        Directory.CreateDirectory(Path.Combine(npm87, "node_modules"));
        // zip: pacote com um jar de mentira e um "java" que sai com 3 (Linux: script) ou o whoami copiado (Windows: sai com 1 por não entender -jar)
        var zip87 = Path.Combine(fx87, "pacote.zip");
        using (var zz87 = System.IO.Compression.ZipFile.Open(zip87, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var wz87 = new StreamWriter(zz87.CreateEntry("app/app.jar").Open());
            wz87.Write("fake jar");
        }
        var javaOk87 = Path.Combine(fx87, "jdk-ok");
        var exeJava87 = Path.Combine(javaOk87, "bin", So.Exe("java"));
        Directory.CreateDirectory(Path.GetDirectoryName(exeJava87)!);
        if (So.Windows) File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), exeJava87, true);
        else
        {
            File.WriteAllText(exeJava87, "#!/bin/sh\necho JAVA \"$@\"\nexit 3\n");
            File.SetUnixFileMode(exeJava87, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var pTomcat87 = PortaLivre87(); var pWar87 = PortaLivre87(); var pNpm87 = PortaLivre87();
        string Json87(string chave, string valor) => System.Text.Json.JsonSerializer.Serialize(chave) + ":" + System.Text.Json.JsonSerializer.Serialize(valor);
        var comandoCurto87 = So.Windows ? "echo ola-up\ncmd /d /c exit 7" : "echo ola-up\nsh -c 'exit 7'";
        File.WriteAllText(Path.Combine(raiz, "config", "perfis.json"),
            "{\"basesDir\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(fx87, "bases")) +
            ",\"javaHome\":" + System.Text.Json.JsonSerializer.Serialize(java87) +
            ",\"nodeHome\":" + System.Text.Json.JsonSerializer.Serialize(fx87) + ",\"perfis\":{" +
            "\"up-cmd\":{\"tipo\":\"comando\",\"pasta\":" + System.Text.Json.JsonSerializer.Serialize(fx87) + "," + Json87("comando", comandoCurto87) + "}," +
            "\"up-tomcat\":{\"tipo\":\"tomcat\",\"tomcatHome\":" + System.Text.Json.JsonSerializer.Serialize(tomcat87) + ",\"porta\":" + pTomcat87 +
                ",\"portaShutdown\":" + PortaLivre87() + ",\"portaDebug\":" + PortaLivre87() + ",\"artefatos\":[{\"repo\":" + System.Text.Json.JsonSerializer.Serialize(repo87) + ",\"contexto\":\"/app\",\"ativo\":true}]}," +
            "\"up-war\":{\"tipo\":\"war\",\"tomcatHome\":" + System.Text.Json.JsonSerializer.Serialize(tomcat87) + ",\"porta\":" + pWar87 +
                ",\"portaShutdown\":" + PortaLivre87() + ",\"portaDebug\":" + PortaLivre87() + ",\"artefatos\":[{\"war\":" + System.Text.Json.JsonSerializer.Serialize(war87) + ",\"contexto\":\"/release\"}]}," +
            "\"up-npm\":{\"tipo\":\"npm\",\"pasta\":" + System.Text.Json.JsonSerializer.Serialize(npm87) + ",\"script\":\"dev\",\"porta\":" + pNpm87 + "}," +
            "\"up-npm-ruim\":{\"tipo\":\"npm\",\"pasta\":" + System.Text.Json.JsonSerializer.Serialize(npm87) + ",\"script\":\"nao-existe\",\"porta\":" + pNpm87 + "}," +
            "\"up-java\":{\"tipo\":\"java\",\"modulo\":" + System.Text.Json.JsonSerializer.Serialize(repo87) + "}," +
            "\"up-zip-ok\":{\"tipo\":\"zip\",\"javaHome\":" + System.Text.Json.JsonSerializer.Serialize(javaOk87) + ",\"pacote\":" + System.Text.Json.JsonSerializer.Serialize(zip87) + ",\"jar\":\"app/app.jar\",\"trabalho\":\"app\"}," +
            "\"up-zip\":{\"tipo\":\"zip\",\"pacote\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(fx87, "nao-existe.zip")) + "}" +
            "}}");

        // comando: a saída vai para o console e o código de saída do processo é o do pit
        foreach (var verbo87 in new[] { "up", "start", "restart" })
        {
            var cmd87 = await ExecutarCli(verbo87, "up-cmd");
            Checar(cmd87.Codigo == 7 && cmd87.Stdout.Contains("ola-up", StringComparison.Ordinal),
                $"#87 pit {verbo87} (comando) deve mostrar a saída e sair com o código do comando, obtido: code={cmd87.Codigo} out='{cmd87.Stdout}' err='{cmd87.Stderr}'");
        }
        var cmdDebug87 = await ExecutarCli("up", "up-cmd", "--debug");
        Checar(cmdDebug87.Codigo == 1 && cmdDebug87.Stderr.Contains("[pit] ERRO perfil Comando não tem modo Depurar", StringComparison.Ordinal),
            $"#87 pit up --debug (comando) deve recusar, obtido: code={cmdDebug87.Codigo} err='{cmdDebug87.Stderr}'");
        var cmdBuild87 = await ExecutarCli("up", "up-cmd", "--build");
        Checar(cmdBuild87.Codigo == 1 && cmdBuild87.Stderr.Contains("[pit] ERRO perfil Comando não tem Build", StringComparison.Ordinal),
            $"#87 pit up --build (comando) deve recusar, obtido: code={cmdBuild87.Codigo} err='{cmdBuild87.Stderr}'");

        // tomcat: base preparada e catalina em primeiro plano (jpda com --debug), saída 4 do catalina
        var tc87 = await ExecutarCli("up", "up-tomcat");
        Checar(tc87.Codigo == 4 && tc87.Stdout.Contains("[pit] /app -> ", StringComparison.Ordinal) && tc87.Stdout.Contains("CATALINA run", StringComparison.Ordinal),
            $"#87 pit up (tomcat), obtido: code={tc87.Codigo} out='{tc87.Stdout}' err='{tc87.Stderr}'");
        var tcDebug87 = await ExecutarCli("up", "up-tomcat", "--debug");
        Checar(tcDebug87.Codigo == 4 && tcDebug87.Stdout.Contains("CATALINA jpda run", StringComparison.Ordinal),
            $"#87 pit up --debug (tomcat), obtido: code={tcDebug87.Codigo} out='{tcDebug87.Stdout}' err='{tcDebug87.Stderr}'");
        using (var ocupada87 = new TcpListener(IPAddress.Loopback, pTomcat87))
        {
            ocupada87.Start();
            var tcOcupada87 = await ExecutarCli("up", "up-tomcat");
            Checar(tcOcupada87.Codigo == 1 && tcOcupada87.Stderr.Contains("porta " + pTomcat87 + " em uso", StringComparison.Ordinal),
                $"#87 pit up (tomcat) com a porta ocupada deve recusar como a tela, obtido: code={tcOcupada87.Codigo} err='{tcOcupada87.Stderr}'");
        }

        // war: extrai o pacote (o que falta; --build extrai de novo) antes de subir
        var war1 = await ExecutarCli("up", "up-war");
        Checar(war1.Codigo == 4 && war1.Stdout.Contains("[pit] extraindo ", StringComparison.Ordinal) && war1.Stdout.Contains("[pit] /release -> ", StringComparison.Ordinal) && war1.Stdout.Contains("CATALINA run", StringComparison.Ordinal),
            $"#87 pit up (war) deve extrair e subir, obtido: code={war1.Codigo} out='{war1.Stdout}' err='{war1.Stderr}'");
        var war2 = await ExecutarCli("up", "up-war");
        Checar(war2.Codigo == 4 && war2.Stdout.Contains("war já extraído em", StringComparison.Ordinal) && !war2.Stdout.Contains("[pit] extraindo ", StringComparison.Ordinal),
            $"#87 pit up (war) já extraído não extrai de novo, obtido: code={war2.Codigo} out='{war2.Stdout}'");
        var war3 = await ExecutarCli("up", "up-war", "--build");
        Checar(war3.Codigo == 4 && war3.Stdout.Contains("[pit] extraindo ", StringComparison.Ordinal),
            $"#87 pit up --build (war) extrai de novo, obtido: code={war3.Codigo} out='{war3.Stdout}'");

        // npm: o npm do perfil roda com a saída no console; Depurar e script inexistente são recusados como na tela
        var npm1 = await ExecutarCli("up", "up-npm");
        Checar(npm1.Codigo == 2 && npm1.Stdout.Contains("NPM run dev", StringComparison.Ordinal),
            $"#87 pit up (npm), obtido: code={npm1.Codigo} out='{npm1.Stdout}' err='{npm1.Stderr}'");
        var npmDebug = await ExecutarCli("up", "up-npm", "--debug");
        Checar(npmDebug.Codigo == 1 && npmDebug.Stderr.Contains("[pit] ERRO perfil npm não tem Depurar", StringComparison.Ordinal),
            $"#87 pit up --debug (npm) deve recusar, obtido: code={npmDebug.Codigo} err='{npmDebug.Stderr}'");
        var npmRuim = await ExecutarCli("up", "up-npm-ruim");
        Checar(npmRuim.Codigo == 1 && npmRuim.Stderr.Contains("script \"nao-existe\" não existe no package.json", StringComparison.Ordinal),
            $"#87 pit up (npm, script inexistente) deve recusar, obtido: code={npmRuim.Codigo} err='{npmRuim.Stderr}'");

        // java e zip: a validação da tela (classe main, pacote) vale também no terminal
        var java1 = await ExecutarCli("up", "up-java");
        Checar(java1.Codigo == 1 && java1.Stderr.Contains("[pit] ERRO perfil up-java: informe a classe main", StringComparison.Ordinal),
            $"#87 pit up (java) deve recusar sem classe main, obtido: code={java1.Codigo} err='{java1.Stderr}'");
        var zip1 = await ExecutarCli("up", "up-zip", "--debug");
        Checar(zip1.Codigo == 1 && zip1.Stderr.Contains("[pit] ERRO perfil up-zip: pacote não encontrado", StringComparison.Ordinal),
            $"#87 pit up --debug (zip) deve recusar sem o pacote, obtido: code={zip1.Codigo} err='{zip1.Stderr}'");

        // zip: extrai o pacote, sobe o java no console e devolve o código de saída dele; --build extrai de novo
        var esperadoZip87 = So.Windows ? 1 : 3;
        var zipOk1 = await ExecutarCli("up", "up-zip-ok");
        Checar(zipOk1.Codigo == esperadoZip87 && zipOk1.Stdout.Contains("[pit] extraindo ", StringComparison.Ordinal) && zipOk1.Stdout.Contains("[pit] -jar ", StringComparison.Ordinal),
            $"#87 pit up (zip) deve extrair, subir o java e sair com o código dele, obtido: code={zipOk1.Codigo} out='{zipOk1.Stdout}' err='{zipOk1.Stderr}'");
        var zipOk2 = await ExecutarCli("up", "up-zip-ok", "--build");
        Checar(zipOk2.Codigo == esperadoZip87 && zipOk2.Stdout.Contains("[pit] extraindo ", StringComparison.Ordinal),
            $"#87 pit up --build (zip) extrai de novo, obtido: code={zipOk2.Codigo} out='{zipOk2.Stdout}'");

        // tabela única: opção desconhecida recusada em todo comando, com o mesmo texto; os apelidos continuam valendo
        var semOpcao87 = await ExecutarCli("up", "up-cmd", "--nao-existe");
        Checar(semOpcao87.Codigo == 1 && semOpcao87.Stderr.Contains("[pit] ERRO opção desconhecida para up: --nao-existe. Use 'pit --help' para ver as opções disponíveis.", StringComparison.Ordinal) && !semOpcao87.Stdout.Contains("ola-up", StringComparison.Ordinal),
            $"#87 pit up com opção desconhecida deve recusar sem subir, obtido: code={semOpcao87.Codigo} out='{semOpcao87.Stdout}' err='{semOpcao87.Stderr}'");
        foreach (var apelido87 in new[] { "--apagar-base", "--com-base", "-b" })
        {
            var rem87 = await ExecutarCli("remover", "nao-existe-87", apelido87);
            Checar(rem87.Codigo == 1 && !rem87.Stderr.Contains("opção desconhecida", StringComparison.Ordinal),
                $"#87 pit remover {apelido87} deve ser aceita como --apagar-base, obtido: code={rem87.Codigo} err='{rem87.Stderr}'");
        }
        foreach (var apelido87 in new[] { "-f", "-r" })
        {
            var b87 = await ExecutarCli("build", "up-cmd", apelido87);
            Checar(b87.Codigo == 1 && !b87.Stderr.Contains("opção desconhecida", StringComparison.Ordinal),
                $"#87 pit build {apelido87} deve ser aceita, obtido: code={b87.Codigo} err='{b87.Stderr}'");
        }
        Console.WriteLine("OK #87 pit up/start/restart pelo Runner: comando, tomcat, war, npm, java e zip; opção desconhecida e apelidos pela tabela de comandos");
    }

    // #62: condição opcional antesDeSubir por perfil (validação, persistência, sucesso, bloqueio, timeout e cancelamento).
    {
        static int PortaLivre62()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }

        var fx62 = Path.Combine(raiz, "fx62");
        Directory.CreateDirectory(fx62);
        var marcadorBloqueado62 = Path.Combine(fx62, "principal-bloqueado.txt");
        var marcadorTimeout62 = Path.Combine(fx62, "principal-timeout.txt");
        var marcadorCancela62 = Path.Combine(fx62, "principal-cancela.txt");
        var sinalCancela62 = Path.Combine(fx62, "antes-iniciou-cancela.txt");
        var sinalTimeout62 = Path.Combine(fx62, "antes-iniciou-timeout.txt");

        var cmdPrincipalVivo62 = So.Windows
            ? "echo principal-ok-62\nping -n 30 127.0.0.1 > nul"
            : "echo principal-ok-62\nsleep 30";
        string CmdMarca62(string arq) => So.Windows
            ? $"echo subiu > \"{arq}\"\nping -n 30 127.0.0.1 > nul"
            : $"echo subiu > \"{arq}\"\nsleep 30";
        var antesOk62 = So.Windows
            ? "echo condicao-ok-%PIT_PERFIL%"
            : "echo condicao-ok-$PIT_PERFIL";
        var antesFalha62 = So.Windows
            ? "echo ambiente incorreto para subida 1>&2 & exit /b 3"
            : "printf '\\033[31mambiente incorreto para subida\\033[0m\\n' >&2; exit 3";
        string AntesLento62(string arqSinal) => So.Windows
            ? $"echo iniciou > \"{arqSinal}\" & ping -n 30 127.0.0.1 > nul"
            : $"echo iniciou > \"{arqSinal}\"; sleep 30";

        var cfg62 = new System.Text.Json.Nodes.JsonObject
        {
            ["basesDir"] = Path.Combine(fx62, "bases"),
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["sem-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = fx62, ["comando"] = cmdPrincipalVivo62, ["shell"] = "auto",
                },
                ["ok-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = fx62, ["comando"] = cmdPrincipalVivo62, ["shell"] = "auto",
                    ["antesDeSubir"] = antesOk62,
                },
                ["falha-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = fx62, ["comando"] = CmdMarca62(marcadorBloqueado62), ["shell"] = "auto",
                    ["antesDeSubir"] = antesFalha62,
                },
                ["timeout-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = fx62, ["comando"] = CmdMarca62(marcadorTimeout62), ["shell"] = "auto",
                    ["antesDeSubir"] = AntesLento62(sinalTimeout62),
                },
                ["cancela-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = fx62, ["comando"] = CmdMarca62(marcadorCancela62), ["shell"] = "auto",
                    ["antesDeSubir"] = AntesLento62(sinalCancela62),
                },
                ["tc-falha-62"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre62(), ["portaShutdown"] = PortaLivre62(),
                    ["portaDebug"] = PortaLivre62(), ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                    ["antesDeSubir"] = antesFalha62,
                },
            },
        };
        File.WriteAllText(Config.Arquivo, cfg62.ToJsonString());

        // 1. Leitura nos 6 tipos, validação de linha única e preservação em Duplicar/Mesclar (MCP).
        var cfgTipos62 = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            """{"perfis":{"t":{"antesDeSubir":" echo t "},"w":{"tipo":"war","antesDeSubir":"echo w"},"j":{"tipo":"java","antesDeSubir":"echo j"},"z":{"tipo":"zip","antesDeSubir":"echo z"},"n":{"tipo":"npm","pasta":"x","antesDeSubir":"echo n"},"c":{"tipo":"comando","comando":"echo c","antesDeSubir":"echo pre"}}}""")!;
        Checar(Config.LerPerfil(cfgTipos62, "t").AntesDeSubir == "echo t" &&
            Config.LerPerfil(cfgTipos62, "w").AntesDeSubir == "echo w" &&
            Config.LerPerfil(cfgTipos62, "j").AntesDeSubir == "echo j" &&
            Config.LerPerfil(cfgTipos62, "z").AntesDeSubir == "echo z" &&
            Config.LerPerfil(cfgTipos62, "n").AntesDeSubir == "echo n" &&
            Config.LerPerfil(cfgTipos62, "c").AntesDeSubir == "echo pre",
            "#62 Config.LerPerfil deve carregar antesDeSubir nos 6 tipos de perfil");

        var recusouValidar62 = false;
        try { OperacoesPerfil.Validar((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"tipo":"comando","comando":"echo a","antesDeSubir":"echo 1\necho 2"}""")!); }
        catch (ErroRunner ex) { recusouValidar62 = ex.Message.Contains("linha única", StringComparison.OrdinalIgnoreCase); }
        Checar(recusouValidar62, "#62 OperacoesPerfil.Validar deve recusar antesDeSubir com quebra de linha");

        var cfgMulti62 = Config.Ler();
        ((System.Text.Json.Nodes.JsonObject)cfgMulti62["perfis"]!["ok-62"]!)["antesDeSubir"] = "echo 1\r\necho 2";
        var recusouGravar62 = false;
        try { Config.Gravar(cfgMulti62); }
        catch (ErroRunner ex) { recusouGravar62 = ex.Message.Contains("linha única", StringComparison.OrdinalIgnoreCase); }
        Checar(recusouGravar62, "#62 Config.Gravar deve recusar antesDeSubir com quebra de linha");

        var vDup62 = OperacoesPerfil.Duplicar("ok-62", "ok-62-copia", Config.Versao());
        Checar(Config.LerPerfil(Config.Ler(), "ok-62-copia").AntesDeSubir == antesOk62 && !string.IsNullOrEmpty(vDup62),
            "#62 OperacoesPerfil.Duplicar deve preservar antesDeSubir");
        OperacoesPerfil.Mesclar("ok-62-copia", new System.Text.Json.Nodes.JsonObject { ["antesDeSubir"] = "echo mesclado" });
        Checar(Config.LerPerfil(Config.Ler(), "ok-62-copia").AntesDeSubir == "echo mesclado",
            "#62 OperacoesPerfil.Mesclar (MCP) deve salvar antesDeSubir de linha única");
        var recusouMesclar62 = false;
        try { OperacoesPerfil.Mesclar("ok-62-copia", new System.Text.Json.Nodes.JsonObject { ["antesDeSubir"] = "echo a\necho b" }); }
        catch (ErroRunner ex) { recusouMesclar62 = ex.Message.Contains("linha única", StringComparison.OrdinalIgnoreCase); }
        Checar(recusouMesclar62 && Config.LerPerfil(Config.Ler(), "ok-62-copia").AntesDeSubir == "echo mesclado",
            "#62 OperacoesPerfil.Mesclar deve recusar antesDeSubir multilinha sem alterar o arquivo");

        var runner62 = new Runner(stopTimeoutSeg: 2);
        var logsSem62 = new List<string>();
        var logsOk62 = new List<string>();
        var logsFalha62 = new List<string>();
        using var subSem62 = runner62.Logs.Assinar("sem-62", lote => { lock (logsSem62) logsSem62.AddRange(lote); });
        using var subOk62 = runner62.Logs.Assinar("ok-62", lote => { lock (logsOk62) logsOk62.AddRange(lote); });
        using var subFalha62 = runner62.Logs.Assinar("falha-62", lote => { lock (logsFalha62) logsFalha62.AddRange(lote); });

        // 2. Perfil sem antesDeSubir sobe normalmente sem linhas [pit] antesDeSubir.
        await runner62.Iniciar("sem-62", false);
        try
        {
            Checar(await EsperarAsync(async () => (await runner62.Status()).Single(s => s.Nome == "sem-62").Execucao != null, 10000),
                "#62 perfil sem antesDeSubir deve subir normalmente");
            Checar(await EsperarAsync(() => { lock (logsSem62) return Task.FromResult(logsSem62.Any(l => l.Contains("[pit] comando", StringComparison.Ordinal))); }, 5000),
                "#62 perfil sem antesDeSubir deve despachar logs normais");
            List<string> copiaSem62;
            lock (logsSem62) copiaSem62 = logsSem62.ToList();
            Checar(!copiaSem62.Any(l => l.Contains("antesDeSubir", StringComparison.Ordinal)),
                "#62 perfil sem antesDeSubir não deve logar [pit] antesDeSubir");
        }
        finally { await runner62.Parar("sem-62"); }

        // 3. Condição com saída 0 (Runner + API HTTP) verifica PIT_PERFIL, registra log e libera a subida.
        var portaApi62 = PortaLivre62();
        var srv62 = new Servidor(runner62, portaApi62);
        Checar(await srv62.Iniciar(), "#62 servidor HTTP isolado deveria iniciar");
        try
        {
            using var http62 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + portaApi62) };
            using var reqOk = new HttpRequestMessage(HttpMethod.Post, "/api/p/ok-62/start");
            reqOk.Headers.Add("X-PIT", "1");
            using var respOk = await http62.SendAsync(reqOk);
            var bodyOk = await respOk.Content.ReadAsStringAsync();
            Checar(respOk.IsSuccessStatusCode, $"#62 POST /api/p/ok-62/start com antesDeSubir=0 falhou: {(int)respOk.StatusCode} {bodyOk}");
            try
            {
                Checar(await EsperarAsync(async () => (await runner62.Status()).Single(s => s.Nome == "ok-62").Execucao != null, 10000),
                    "#62 perfil com antesDeSubir=0 deve ficar em execução");
                var logOk62 = await EsperarAsync(() =>
                {
                    lock (logsOk62)
                        return Task.FromResult(
                            logsOk62.Any(l => l.Contains("[pit] antesDeSubir | condicao-ok-ok-62", StringComparison.Ordinal)) &&
                            logsOk62.Any(l => l.Contains("[pit] antesDeSubir ok em ", StringComparison.Ordinal)));
                }, 5000);
                List<string> copiaOk62;
                lock (logsOk62) copiaOk62 = logsOk62.ToList();
                Checar(logOk62, "#62 log deve registrar saída do antesDeSubir com PIT_PERFIL e ok: " + string.Join(" || ", copiaOk62));
            }
            finally { await runner62.Parar("ok-62"); }

            // 4. Condição com saída != 0: bloqueia na API (400 com mensagem), em Runner.Iniciar e sem subir processo principal.
            using var reqFalha = new HttpRequestMessage(HttpMethod.Post, "/api/p/falha-62/start");
            reqFalha.Headers.Add("X-PIT", "1");
            using var respFalha = await http62.SendAsync(reqFalha);
            var bodyFalha = await respFalha.Content.ReadAsStringAsync();
            Checar((int)respFalha.StatusCode == 400 &&
                bodyFalha.Contains("antesDeSubir impediu a subida (código 3)", StringComparison.Ordinal) &&
                bodyFalha.Contains("ambiente incorreto para subida", StringComparison.Ordinal) &&
                !bodyFalha.Contains("\u001b", StringComparison.Ordinal),
                $"#62 API deve retornar 400 com motivo e mensagem limpa sem ANSI: {(int)respFalha.StatusCode} {bodyFalha}");
            var pFalha62 = Config.LerPerfil(Config.Ler(), "falha-62");
            Checar(!File.Exists(marcadorBloqueado62) && PidArquivo.Ler(pFalha62) == null && runner62.EmExecucao().Length == 0,
                "#62 falha no antesDeSubir não deve subir processo principal, gravar pit.pid nem prender reserva");
            var logFalha62 = await EsperarAsync(() =>
            {
                lock (logsFalha62)
                    return Task.FromResult(logsFalha62.Any(l => l.Contains("[pit] antesDeSubir | ambiente incorreto para subida", StringComparison.Ordinal)));
            }, 5000);
            List<string> copiaFalha62;
            lock (logsFalha62) copiaFalha62 = logsFalha62.ToList();
            Checar(logFalha62, "#62 log do perfil deve registrar saída de erro do antesDeSubir: " + string.Join(" || ", copiaFalha62));
        }
        finally { await srv62.Parar(); }

        // 5. CLI: sucesso em --detach e bloqueio em foreground + --detach + Tomcat sem criar base em disco.
        var cliOk62 = await ExecutarCli("up", "ok-62", "--detach");
        var pOk62 = Config.LerPerfil(Config.Ler(), "ok-62");
        try
        {
            Checar(cliOk62.Codigo == 0 && cliOk62.Stdout.Contains("condicao-ok-ok-62", StringComparison.Ordinal) &&
                PidArquivo.Ler(pOk62) is { Pid: > 0 } && So.ProcessoVivo(PidArquivo.Ler(pOk62)!.Value.Pid),
                $"#62 pit up ok-62 --detach deve liberar a subida (code={cliOk62.Codigo}, out='{cliOk62.Stdout}', err='{cliOk62.Stderr}')");
        }
        finally
        {
            await ExecutarCli("down", "ok-62");
        }

        var cliFalhaFg62 = await ExecutarCli("up", "falha-62");
        Checar(cliFalhaFg62.Codigo != 0 &&
            cliFalhaFg62.Stderr.Contains("ambiente incorreto para subida", StringComparison.Ordinal) &&
            !File.Exists(marcadorBloqueado62) && PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "falha-62")) == null,
            $"#62 pit up foreground deve bloquear e mostrar mensagem no stderr (code={cliFalhaFg62.Codigo}, err='{cliFalhaFg62.Stderr}')");

        var cliFalhaDet62 = await ExecutarCli("up", "falha-62", "--detach");
        Checar(cliFalhaDet62.Codigo != 0 &&
            cliFalhaDet62.Stderr.Contains("ambiente incorreto para subida", StringComparison.Ordinal) &&
            !File.Exists(marcadorBloqueado62) && PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "falha-62")) == null,
            $"#62 pit up --detach deve bloquear e mostrar mensagem no stderr (code={cliFalhaDet62.Codigo}, err='{cliFalhaDet62.Stderr}')");

        var cliTcFalha62 = await ExecutarCli("up", "tc-falha-62");
        Checar(cliTcFalha62.Codigo != 0 &&
            cliTcFalha62.Stderr.Contains("ambiente incorreto para subida", StringComparison.Ordinal) &&
            !Directory.Exists(Path.Combine(fx62, "bases", "tc-falha-62")),
            $"#62 pit up tomcat com antesDeSubir falhando deve bloquear antes de preparar CATALINA_BASE (code={cliTcFalha62.Codigo}, err='{cliTcFalha62.Stderr}')");

        // 6. Timeout de antesDeSubir: bloqueia a subida com mensagem de timeout, mata árvore sem órfãos e libera reserva.
        var pidsTimeout62 = new List<(int Pid, bool Forcar)>();
        var runnerTimeout62 = new Runner(
            encerrar: (pid, forcar) => { lock (pidsTimeout62) pidsTimeout62.Add((pid, forcar)); So.Encerrar(pid, forcar); },
            stopTimeoutSeg: 2,
            timeoutAntesDeSubir: TimeSpan.FromSeconds(1));
        var erroTimeout62 = "";
        try { await runnerTimeout62.Iniciar("timeout-62", false); }
        catch (ErroRunner ex) { erroTimeout62 = ex.Message; }
        Checar(erroTimeout62.Contains("tempo limite", StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(marcadorTimeout62) &&
            PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "timeout-62")) == null &&
            runnerTimeout62.EmExecucao().Length == 0,
            $"#62 timeout em antesDeSubir deve bloquear subida e liberar reserva: '{erroTimeout62}'");
        List<(int Pid, bool Forcar)> encerradosTimeout62;
        lock (pidsTimeout62) encerradosTimeout62 = pidsTimeout62.ToList();
        Checar(encerradosTimeout62.Count > 0 && encerradosTimeout62.All(x => x.Forcar),
            "#62 timeout deve encerrar a árvore do comando com forcar=true");
        foreach (var (pidT, _) in encerradosTimeout62)
            Checar(await EsperarAsync(() => Task.FromResult(!So.ProcessoVivo(pidT)), 10000),
                $"#62 processo de antesDeSubir (pid {pidT}) não deve ficar órfão após timeout");

        // 7. Cancelamento durante antesDeSubir: Parar() encerra a árvore sem órfãos e libera reserva para nova subida.
        var pidsCancela62 = new List<(int Pid, bool Forcar)>();
        var runnerCancela62 = new Runner(
            encerrar: (pid, forcar) => { lock (pidsCancela62) pidsCancela62.Add((pid, forcar)); So.Encerrar(pid, forcar); },
            stopTimeoutSeg: 2);
        var tarefaCancela62 = runnerCancela62.Iniciar("cancela-62", false);
        Checar(await EsperarAsync(() => Task.FromResult(File.Exists(sinalCancela62)), 10000),
            "#62 comando lento de antesDeSubir deveria ter iniciado antes do Parar()");
        await runnerCancela62.Parar("cancela-62");
        ErroRunner? erroCancela62 = null;
        try { await tarefaCancela62; }
        catch (ErroRunner ex) { erroCancela62 = ex; }
        Checar(erroCancela62 is { Cancelado: true } &&
            !File.Exists(marcadorCancela62) &&
            PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "cancela-62")) == null &&
            runnerCancela62.EmExecucao().Length == 0,
            $"#62 Parar() durante antesDeSubir deve cancelar sem subir processo principal nem prender reserva: '{erroCancela62?.Message}'");
        List<(int Pid, bool Forcar)> encerradosCancela62;
        lock (pidsCancela62) encerradosCancela62 = pidsCancela62.ToList();
        Checar(encerradosCancela62.Count > 0 && encerradosCancela62.All(x => x.Forcar),
            "#62 cancelamento deve encerrar a árvore do comando com forcar=true");
        foreach (var (pidC, _) in encerradosCancela62)
            Checar(await EsperarAsync(() => Task.FromResult(!So.ProcessoVivo(pidC)), 10000),
                $"#62 processo de antesDeSubir (pid {pidC}) não deve ficar órfão após cancelamento");

        // Reserva liberada: nova subida no mesmo perfil após remover antesDeSubir funciona normalmente.
        OperacoesPerfil.Mesclar("cancela-62", new System.Text.Json.Nodes.JsonObject { ["antesDeSubir"] = "" });
        await runnerCancela62.Iniciar("cancela-62", false);
        try
        {
            Checar(await EsperarAsync(() => Task.FromResult(File.Exists(marcadorCancela62)), 10000),
                "#62 após cancelamento do antesDeSubir, nova subida no mesmo perfil deve funcionar normalmente");
        }
        finally { await runnerCancela62.Parar("cancela-62"); }

        Console.WriteLine("OK #62 antesDeSubir: leitura nos 6 tipos, linha única, Duplicar/Mesclar, sucesso/bloqueio (Runner, API, CLI foreground/--detach, Tomcat), timeout e cancelamento sem órfãos");
    }

    InstalacaoTestes.Executar(Checar);
    BooleanosJsonTestes.Executar(Checar);
    // #60: pit perfil copiar e pit perfil vmarg (Core + CLI, validações, portas, --repo, vmArgs e --help)
    {
        var fx60 = Path.Combine(raiz, "perfil-cli-60");
        var repoOrig60 = Path.Combine(fx60, "repo-orig");
        var repoWt60 = Path.Combine(fx60, "repo-worktree");
        var repoExtra60 = Path.Combine(fx60, "repo-extra");
        var docOrigDentro60 = Path.Combine(repoOrig60, "web", "target", "app");
        var javaOrigRaiz60 = Path.Combine(fx60, "java-orig");
        var javaOrigMod60 = Path.Combine(javaOrigRaiz60, "mod-app");
        var javaWtRaiz60 = Path.Combine(fx60, "java-wt");
        var javaWtMod60 = Path.Combine(javaWtRaiz60, "mod-app");
        var npmOrig60 = Path.Combine(fx60, "npm-orig");
        var npmWt60 = Path.Combine(fx60, "npm-wt");
        var cmdWt60 = Path.Combine(fx60, "cmd-wt");
        var pastaVazia60 = Path.Combine(fx60, "pasta-vazia");
        var warArq60 = Path.Combine(fx60, "demo.war");
        var zipArq60 = Path.Combine(fx60, "demo.zip");

        foreach (var d60 in new[] { docOrigDentro60, repoWt60, repoExtra60, javaOrigMod60, javaWtMod60, npmOrig60, npmWt60, cmdWt60, pastaVazia60 })
            Directory.CreateDirectory(d60);
        File.WriteAllText(Path.Combine(javaOrigRaiz60, "pom.xml"), "<project/>");
        File.WriteAllText(Path.Combine(javaOrigMod60, "pom.xml"), "<project/>");
        File.WriteAllText(Path.Combine(javaWtRaiz60, "pom.xml"), "<project/>");
        File.WriteAllText(Path.Combine(javaWtMod60, "pom.xml"), "<project/>");
        File.WriteAllText(Path.Combine(npmOrig60, "package.json"), "{\"name\":\"orig\",\"scripts\":{\"dev\":\"echo dev\"}}");
        File.WriteAllText(Path.Combine(npmWt60, "package.json"), "{\"name\":\"wt\",\"scripts\":{\"dev\":\"echo dev\"}}");
        File.WriteAllText(warArq60, "war");
        File.WriteAllText(zipArq60, "zip");

        File.WriteAllText(Config.Arquivo, new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tc-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = 8080,
                    ["portaShutdown"] = 8005,
                    ["portaDebug"] = 8000,
                    ["portaJmx"] = 9010,
                    ["url"] = "http://localhost:8080/app",
                    ["base"] = Path.Combine(fx60, "base-legada"),
                    ["projetosDir"] = repoOrig60,
                    ["projetos"] = new System.Text.Json.Nodes.JsonArray(repoOrig60),
                    ["vmArgs"] = "-Xmx1g -Denv=dev",
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["repo"] = repoOrig60,
                            ["modulo"] = "web",
                            ["contexto"] = "/app",
                            ["build"] = "mvn package",
                            ["docBase"] = docOrigDentro60,
                            ["sync"] = new System.Text.Json.Nodes.JsonArray
                            {
                                new System.Text.Json.Nodes.JsonObject { ["de"] = "web/src", ["para"] = "" },
                            },
                        },
                    },
                },
                ["tc-parado"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = 8180,
                    ["portaDebug"] = 8100,
                },
                ["tc-multi"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = 8280,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["repo"] = repoOrig60, ["modulo"] = "a", ["contexto"] = "/a" },
                        new System.Text.Json.Nodes.JsonObject { ["repo"] = repoExtra60, ["modulo"] = "b", ["contexto"] = "/b" },
                    },
                },
                ["java-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "java",
                    ["mainClass"] = "br.demo.Main",
                    ["modulo"] = javaOrigMod60,
                    ["portaDebug"] = 5005,
                },
                ["npm-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "npm",
                    ["pasta"] = npmOrig60,
                    ["script"] = "dev",
                    ["porta"] = 4200,
                },
                ["cmd-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = "echo oi",
                    ["pasta"] = npmOrig60,
                },
                ["war-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "war",
                    ["porta"] = 8380,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["war"] = warArq60, ["contexto"] = "/war" },
                    },
                },
                ["zip-orig"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "zip",
                    ["pacote"] = zipArq60,
                },
            },
        }.ToJsonString());

        var origAntes60 = ((System.Text.Json.Nodes.JsonObject)Config.Ler()["perfis"]!["tc-orig"]!).ToJsonString();

        // 1) pit --help inclui perfil copiar e perfil vmarg
        var help60 = await ExecutarCli("--help");
        Checar(help60.Codigo == 0 && help60.Stdout.Contains("perfil copiar", StringComparison.Ordinal) &&
            help60.Stdout.Contains("perfil vmarg", StringComparison.Ordinal),
            $"#60 pit --help deve listar perfil copiar e perfil vmarg: '{help60.Stdout}'");

        // 2) Cópia básica de Tomcat: preserva artefatos/vmArgs, aloca portas livres, remove base legada/portaShutdown/url e não muta origem
        var cpBasico60 = await ExecutarCli("perfil", "copiar", "tc-orig", "tc-copia");
        Checar(cpBasico60.Codigo == 0 && cpBasico60.Stdout.Contains("tc-copia", StringComparison.Ordinal),
            $"#60 cópia básica falhou: code={cpBasico60.Codigo} out='{cpBasico60.Stdout}' err='{cpBasico60.Stderr}'");
        var cfgAposBasico60 = Config.Ler();
        var origDepois60 = ((System.Text.Json.Nodes.JsonObject)cfgAposBasico60["perfis"]!["tc-orig"]!).ToJsonString();
        Checar(origDepois60 == origAntes60, "#60 cópia não pode alterar o perfil de origem");
        var copiaRaw60 = (System.Text.Json.Nodes.JsonObject)cfgAposBasico60["perfis"]!["tc-copia"]!;
        Checar(copiaRaw60["base"] == null && copiaRaw60["portaShutdown"] == null && copiaRaw60["url"] == null,
            $"#60 cópia deve remover base legada, portaShutdown e url: {copiaRaw60}");
        var pCopia60 = Config.LerPerfil(cfgAposBasico60, "tc-copia");
        Checar(pCopia60.Porta != 8080 && pCopia60.PortaDebug != 8000 && pCopia60.VmArgs == "-Xmx1g -Denv=dev" &&
            pCopia60.Artefatos.Count == 1 && pCopia60.Artefatos[0].Contexto == "/app" &&
            pCopia60.Artefatos[0].Sync.Count == 1 &&
            pCopia60.Base.EndsWith(Path.Combine("bases", "tc-copia"), StringComparison.OrdinalIgnoreCase),
            $"#60 tc-copia inconsistente: porta={pCopia60.Porta} debug={pCopia60.PortaDebug} base={pCopia60.Base}");

        // 3) Cópia Tomcat com --repo e --porta (e --porta=): atualiza repo/projetos, limpa docBase do repo antigo, deriva shutdown e evita colisão interna
        var cpWt60 = await ExecutarCli("perfil", "copiar", "tc-orig", "tc-wt", "--repo", repoWt60, "--porta=9100");
        Checar(cpWt60.Codigo == 0, $"#60 cópia com --repo e --porta falhou: code={cpWt60.Codigo} err='{cpWt60.Stderr}'");
        var cfgWt60 = Config.Ler();
        var wtRaw60 = (System.Text.Json.Nodes.JsonObject)cfgWt60["perfis"]!["tc-wt"]!;
        var wtArt60 = (System.Text.Json.Nodes.JsonObject)wtRaw60["artefatos"]![0]!;
        var pWt60 = Config.LerPerfil(cfgWt60, "tc-wt");
        Checar(pWt60.Porta == 9100 && pWt60.PortaShutdown == 9025 &&
            string.Equals(wtArt60["repo"]?.ToString(), repoWt60, StringComparison.OrdinalIgnoreCase) &&
            wtArt60["modulo"]?.ToString() == "web" && wtArt60["contexto"]?.ToString() == "/app" &&
            wtArt60["docBase"] == null &&
            string.Equals(wtRaw60["projetosDir"]?.ToString(), repoWt60, StringComparison.OrdinalIgnoreCase),
            $"#60 tc-wt inconsistente: {wtRaw60}");

        // --porta explícita aceita porta de outro perfil parado (8180) e resolve colisão com porta secundária (ex.: --porta 8076 -> shutdown 8001 colidiria com debug 8001)
        var cpParado60 = await ExecutarCli("perfil", "copiar", "tc-orig", "tc-reuso", "--porta", "8180");
        Checar(cpParado60.Codigo == 0 && Config.LerPerfil(Config.Ler(), "tc-reuso").Porta == 8180,
            $"#60 --porta deve aceitar porta de perfil parado: code={cpParado60.Codigo} err='{cpParado60.Stderr}'");
        var cpColisao60 = await ExecutarCli("perfil", "copiar", "tc-orig", "tc-colisao", "--porta", "8076");
        Checar(cpColisao60.Codigo == 0, $"#60 cópia com colisão de shutdown/debug falhou: {cpColisao60.Stderr}");
        var pCol60 = Config.LerPerfil(Config.Ler(), "tc-colisao");
        Checar(pCol60.Porta == 8076 && pCol60.PortaShutdown == 8001 && pCol60.PortaDebug != 8001 && pCol60.PortaDebug != 8076,
            $"#60 porta secundária deve ser recalculada se colidir: porta={pCol60.Porta} shut={pCol60.PortaShutdown} dbg={pCol60.PortaDebug}");

        // 4) --repo em Java (preserva submódulo relativo), Npm e Comando
        var cpJava60 = await ExecutarCli("perfil", "copiar", "java-orig", "java-wt", "--repo=" + javaWtRaiz60);
        Checar(cpJava60.Codigo == 0 &&
            string.Equals(Config.LerPerfil(Config.Ler(), "java-wt").Modulo, javaWtMod60, StringComparison.OrdinalIgnoreCase),
            $"#60 cópia Java com --repo deve preservar submódulo relativo: code={cpJava60.Codigo} err='{cpJava60.Stderr}'");
        var cpNpm60 = await ExecutarCli("perfil", "copiar", "npm-orig", "npm-wt", "--repo", npmWt60, "--porta", "4300");
        Checar(cpNpm60.Codigo == 0 && Config.LerPerfil(Config.Ler(), "npm-wt").Porta == 4300 &&
            string.Equals(Config.LerPerfil(Config.Ler(), "npm-wt").Pasta, npmWt60, StringComparison.OrdinalIgnoreCase),
            $"#60 cópia Npm com --repo e --porta falhou: code={cpNpm60.Codigo} err='{cpNpm60.Stderr}'");
        var cpCmd60 = await ExecutarCli("perfil", "copiar", "cmd-orig", "cmd-wt", "--repo", cmdWt60);
        Checar(cpCmd60.Codigo == 0 &&
            string.Equals(Config.LerPerfil(Config.Ler(), "cmd-wt").Pasta, cmdWt60, StringComparison.OrdinalIgnoreCase),
            $"#60 cópia Comando com --repo falhou: code={cpCmd60.Codigo} err='{cpCmd60.Stderr}'");

        // 5) Recusas em pit perfil copiar (perfis.json intacto em todas)
        var versaoAntesErrosCp60 = Config.Versao();
        foreach (var argsErro60 in new[]
        {
            new[] { "perfil" },
            new[] { "perfil", "desconhecido" },
            new[] { "perfil", "copiar", "so-um" },
            new[] { "perfil", "copiar", "nao-existe", "novo-x" },
            new[] { "perfil", "copiar", "tc-orig", "tc-copia" },
            new[] { "perfil", "copiar", "tc-orig", ".." },
            new[] { "perfil", "copiar", "tc-orig", "CON" },
            new[] { "perfil", "copiar", "tc-orig", "novo-r", "--repo", Path.Combine(fx60, "nao-existe") },
            new[] { "perfil", "copiar", "tc-multi", "novo-m", "--repo", repoWt60 },
            new[] { "perfil", "copiar", "war-orig", "novo-w", "--repo", repoWt60 },
            new[] { "perfil", "copiar", "zip-orig", "novo-z", "--repo", repoWt60 },
            new[] { "perfil", "copiar", "java-orig", "novo-j", "--repo", pastaVazia60 },
            new[] { "perfil", "copiar", "npm-orig", "novo-n", "--repo", pastaVazia60 },
            new[] { "perfil", "copiar", "java-orig", "novo-jp", "--porta", "9090" },
            new[] { "perfil", "copiar", "zip-orig", "novo-zp", "--porta", "9090" },
            new[] { "perfil", "copiar", "tc-orig", "novo-p0", "--porta", "0" },
            new[] { "perfil", "copiar", "tc-orig", "novo-p70", "--porta", "70000" },
            new[] { "perfil", "copiar", "tc-orig", "novo-p50", "--porta", "50" },
            new[] { "perfil", "copiar", "tc-orig", "novo-pabc", "--porta", "abc" },
            new[] { "perfil", "copiar", "tc-orig", "novo-inv", "--invalida" },
            new[] { "perfil", "copiar", "tc-orig", "novo-dup", "--porta", "9001", "--porta", "9002" },
        })
        {
            var err60 = await ExecutarCli(argsErro60);
            Checar(err60.Codigo != 0 && err60.Stderr.Contains("[pit] ERRO", StringComparison.Ordinal),
                $"#60 '{string.Join(' ', argsErro60)}' deveria falhar: code={err60.Codigo} out='{err60.Stdout}' err='{err60.Stderr}'");
        }
        Checar(Config.Versao() == versaoAntesErrosCp60, "#60 erros de perfil copiar não podem alterar perfis.json");

        // 6) pit perfil vmarg: adicionar, atualizar chave -D sem duplicar, espaço no valor, -Xmx, separador -- e remoção
        var vm1 = await ExecutarCli("perfil", "vmarg", "java-wt", "-Dfoo=bar");
        Checar(vm1.Codigo == 0 && Config.LerPerfil(Config.Ler(), "java-wt").VmArgs == "-Dfoo=bar",
            $"#60 vmarg inicial em perfil sem vmArgs: code={vm1.Codigo} err='{vm1.Stderr}'");

        var vm2 = await ExecutarCli("perfil", "vmarg", "tc-wt", "-Denv=homolog");
        Checar(vm2.Codigo == 0 && Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs == "-Xmx1g -Denv=homolog",
            $"#60 vmarg deve substituir -Denv sem duplicar: '{Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs}'");

        var vm3 = await ExecutarCli("perfil", "vmarg", "tc-wt", "-Xmx2g");
        Checar(vm3.Codigo == 0 && Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs == "-Xmx2g -Denv=homolog",
            $"#60 vmarg deve substituir -Xmx no lugar sem duplicar: '{Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs}'");

        var dirEspaco60 = So.Windows ? @"C:\a b\conf" : "/tmp/a b/conf";
        var vm4 = await ExecutarCli("perfil", "vmarg", "tc-wt", "-Ddir=" + dirEspaco60);
        Checar(vm4.Codigo == 0, $"#60 vmarg com espaço falhou: {vm4.Stderr}");
        var argsLidos60 = JavaApp.DividirArgs(Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs);
        Checar(argsLidos60.SequenceEqual(["-Xmx2g", "-Denv=homolog", "-Ddir=" + dirEspaco60]),
            $"#60 DividirArgs após vmarg com espaço: [{string.Join(" | ", argsLidos60)}]");

        var vm5 = await ExecutarCli("perfil", "vmarg", "tc-wt", "--", "--add-opens=java.base/java.lang=ALL-UNNAMED");
        Checar(vm5.Codigo == 0 && JavaApp.DividirArgs(Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs).Contains("--add-opens=java.base/java.lang=ALL-UNNAMED"),
            $"#60 vmarg com separador -- falhou: code={vm5.Codigo} err='{vm5.Stderr}'");

        var vmRem1 = await ExecutarCli("perfil", "vmarg", "tc-wt", "-Denv", "--remover");
        Checar(vmRem1.Codigo == 0 && !JavaApp.DividirArgs(Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs).Any(x => x.StartsWith("-Denv", StringComparison.Ordinal)),
            $"#60 vmarg --remover deve remover -Denv: '{Config.LerPerfil(Config.Ler(), "tc-wt").VmArgs}'");

        var vmRem2 = await ExecutarCli("perfil", "vmarg", "java-wt", "-Dfoo", "-r");
        Checar(vmRem2.Codigo == 0 && Config.LerPerfil(Config.Ler(), "java-wt").VmArgs == "" &&
            ((System.Text.Json.Nodes.JsonObject)Config.Ler()["perfis"]!["java-wt"]!)["vmArgs"] == null,
            $"#60 vmarg -r no último argumento deve limpar vmArgs: '{Config.LerPerfil(Config.Ler(), "java-wt").VmArgs}'");

        // 7) Recusas em pit perfil vmarg (perfis.json intacto)
        var versaoAntesErrosVm60 = Config.Versao();
        foreach (var argsErroVm60 in new[]
        {
            new[] { "perfil", "vmarg" },
            new[] { "perfil", "vmarg", "tc-wt" },
            new[] { "perfil", "vmarg", "nao-existe", "-Dfoo=1" },
            new[] { "perfil", "vmarg", "npm-wt", "-Dfoo=1" },
            new[] { "perfil", "vmarg", "cmd-wt", "-Dfoo=1" },
            new[] { "perfil", "vmarg", "tc-wt", "sem-traco" },
            new[] { "perfil", "vmarg", "tc-wt", "-D" },
            new[] { "perfil", "vmarg", "tc-wt", "-D=1" },
            new[] { "perfil", "vmarg", "tc-wt", "--invalida" },
            new[] { "perfil", "vmarg", "tc-wt", "-Da=1", "-Db=2" },
        })
        {
            var errVm60 = await ExecutarCli(argsErroVm60);
            Checar(errVm60.Codigo != 0 && errVm60.Stderr.Contains("[pit] ERRO", StringComparison.Ordinal),
                $"#60 '{string.Join(' ', argsErroVm60)}' deveria falhar: code={errVm60.Codigo} out='{errVm60.Stdout}' err='{errVm60.Stderr}'");
        }
        Checar(Config.Versao() == versaoAntesErrosVm60, "#60 erros de perfil vmarg não podem alterar perfis.json");

        Console.WriteLine("OK #60 pit perfil copiar (--repo/--porta/portas/base) e pit perfil vmarg (adicionar/atualizar/espaço/remover) + recusas");
    }


    // #56: pré-requisitos antes do pit up / Runner.Acao (IPv4+IPv6, portas antes do --build, docBase/WEB-INF,
    // JavaHome, confOrigem e server.xml sem tocar em p.Base, e não regressão de Comando e npm --build).
    {
        static int PortaLivre56()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static void Gravar56(string caminho, string conteudo, bool executavel = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            File.WriteAllText(caminho, conteudo);
            if (executavel) So.GarantirExecutavel(caminho);
        }

        var fx56 = Path.Combine(raiz, "fx-56");
        var tomcat56 = Path.Combine(fx56, "tomcat");
        var java56 = Path.Combine(fx56, "jdk");
        var javaSemBin56 = Path.Combine(fx56, "jdk-invalido");
        var maven56 = Path.Combine(fx56, "maven");
        var repo56 = Path.Combine(fx56, "repo");
        var docValido56 = Path.Combine(fx56, "doc-valido");
        var docSemWebInf56 = Path.Combine(fx56, "doc-sem-webinf");
        var docAusente56 = Path.Combine(fx56, "doc-nao-existe");
        var confSemServer56 = Path.Combine(fx56, "conf-sem-server");
        var confInvalido56 = Path.Combine(fx56, "conf-invalido");
        var confAusente56 = Path.Combine(fx56, "conf-nao-existe");
        var npmBloq56 = Path.Combine(fx56, "npm-bloq");
        var npmInst56 = Path.Combine(fx56, "npm-inst");
        var node56 = Path.Combine(fx56, "node");
        var cmdPasta56 = Path.Combine(fx56, "cmd-56");
        var marcadorMvn56 = Path.Combine(fx56, "mvn-rodou.txt");
        var marcadorCat56 = Path.Combine(fx56, "catalina-rodou.txt");
        var marcadorNpmBloq56 = Path.Combine(fx56, "npm-bloq-build.txt");
        var marcadorNpmInst56 = Path.Combine(fx56, "npm-inst-build.txt");

        Directory.CreateDirectory(javaSemBin56);
        Directory.CreateDirectory(docSemWebInf56);
        Directory.CreateDirectory(confSemServer56);
        Directory.CreateDirectory(cmdPasta56);
        Gravar56(Path.Combine(docValido56, "WEB-INF", "web.xml"), "<web-app/>");
        Gravar56(Path.Combine(tomcat56, "bin", So.Catalina),
            So.Windows
                ? $"@echo off\r\necho run > \"{marcadorCat56}\"\r\nexit /b 0\r\n"
                : $"#!/bin/sh\nprintf 'run' > \"{marcadorCat56}\"\nexit 0\n",
            executavel: true);
        Gravar56(Path.Combine(tomcat56, "conf", "server.xml"),
            "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");
        Gravar56(Path.Combine(tomcat56, "conf", "logging.properties"), "handlers=java.util.logging.ConsoleHandler\n");
        Gravar56(Path.Combine(java56, "bin", So.Exe("java")), "fake");
        Gravar56(Path.Combine(maven56, "bin", So.Lancador("mvn")),
            So.Windows
                ? $"@echo off\r\necho mvn > \"{marcadorMvn56}\"\r\nexit /b 0\r\n"
                : $"#!/bin/sh\nprintf 'mvn' > \"{marcadorMvn56}\"\nexit 0\n",
            executavel: true);
        Gravar56(Path.Combine(repo56, "pom.xml"),
            "<project><modelVersion>4.0.0</modelVersion><groupId>t</groupId><artifactId>a56</artifactId><version>1</version><packaging>war</packaging></project>");
        Gravar56(Path.Combine(confInvalido56, "server.xml"), "<Server port=\"8005\"><Service /></Server>");

        Gravar56(Path.Combine(node56, So.Exe("node")), "fake node");
        Gravar56(Path.Combine(node56, So.Lancador("npm")),
            So.Windows
                ? $"@echo off\r\nif \"%1\"==\"install\" (\r\n  mkdir node_modules 2>nul\r\n  echo inst > \"{marcadorNpmInst56}\"\r\n  exit /b 0\r\n)\r\nif \"%1\"==\"run\" if \"%2\"==\"build\" (\r\n  echo bloq > \"{marcadorNpmBloq56}\"\r\n  exit /b 0\r\n)\r\necho NPM56 %*\r\nexit /b 0\r\n"
                : $"#!/bin/sh\nif [ \"$1\" = \"install\" ]; then\n  mkdir -p node_modules\n  printf 'inst' > \"{marcadorNpmInst56}\"\n  exit 0\nfi\nif [ \"$1\" = \"run\" ] && [ \"$2\" = \"build\" ]; then\n  printf 'bloq' > \"{marcadorNpmBloq56}\"\n  exit 0\nfi\necho \"NPM56 $@\"\nexit 0\n",
            executavel: true);
        Gravar56(Path.Combine(npmBloq56, "package.json"), "{\"scripts\":{\"dev\":\"echo dev\",\"build\":\"echo build\"}}");
        Directory.CreateDirectory(Path.Combine(npmBloq56, "node_modules"));
        Gravar56(Path.Combine(npmInst56, "package.json"), "{\"scripts\":{\"dev\":\"echo dev\"}}");

        // 1) Porta ocupada IPv4 e IPv6 em Proc.PortaOcupada + CLI/Runner.
        var listenerV4 = new TcpListener(IPAddress.Loopback, 0);
        listenerV4.Start();
        var portaV4 = ((IPEndPoint)listenerV4.LocalEndpoint).Port;

        TcpListener? listenerV6 = null;
        var portaV6 = PortaLivre56();
        if (Socket.OSSupportsIPv6)
        {
            try
            {
                var l6 = new TcpListener(IPAddress.IPv6Loopback, 0);
                l6.Start();
                listenerV6 = l6;
                portaV6 = ((IPEndPoint)l6.LocalEndpoint).Port;
            }
            catch (SocketException) { listenerV6 = null; }
        }

        var listenerShutdown56 = new TcpListener(IPAddress.Loopback, 0);
        listenerShutdown56.Start();
        var portaShutdown56 = ((IPEndPoint)listenerShutdown56.LocalEndpoint).Port;

        var listenerDebug56 = new TcpListener(IPAddress.Loopback, 0);
        listenerDebug56.Start();
        var portaDebug56 = ((IPEndPoint)listenerDebug56.LocalEndpoint).Port;

        var listenerNpm56 = new TcpListener(IPAddress.Loopback, 0);
        listenerNpm56.Start();
        var portaNpmBloq56 = ((IPEndPoint)listenerNpm56.LocalEndpoint).Port;

        var listenerCmd56 = new TcpListener(IPAddress.Loopback, 0);
        listenerCmd56.Start();
        var portaCmd56 = ((IPEndPoint)listenerCmd56.LocalEndpoint).Port;

        var bases56 = Path.Combine(fx56, "bases");
        var cmdLongo56 = So.Windows ? "ping 127.0.0.1 -t >nul" : "sleep 60";
        var cfg56 = new System.Text.Json.Nodes.JsonObject
        {
            ["basesDir"] = bases56,
            ["tomcatHome"] = tomcat56,
            ["javaHome"] = java56,
            ["mavenHome"] = maven56,
            ["nodeHome"] = node56,
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["tc-v4-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = portaV4, ["portaShutdown"] = PortaLivre56(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["tc-v6-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = portaV6, ["portaShutdown"] = PortaLivre56(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["tc-build-shut-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = portaShutdown56, ["portaDebug"] = PortaLivre56(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["build"] = "mvn package", ["docBase"] = docValido56 },
                    },
                },
                ["tc-build-dbg-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(), ["portaDebug"] = portaDebug56,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["build"] = "mvn package", ["docBase"] = docValido56 },
                    },
                },
                ["tc-doc-ausente-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docAusente56 },
                    },
                },
                ["tc-doc-sem-webinf-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docSemWebInf56 },
                    },
                },
                ["tc-java-invalido-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["javaHome"] = javaSemBin56,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["tc-conf-ausente-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["confOrigem"] = confAusente56,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["tc-sem-server-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["confOrigem"] = confSemServer56,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["tc-server-invalido-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat", ["porta"] = PortaLivre56(), ["portaShutdown"] = PortaLivre56(),
                    ["confOrigem"] = confInvalido56,
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject { ["ativo"] = true, ["repo"] = repo56, ["contexto"] = "/app", ["docBase"] = docValido56 },
                    },
                },
                ["npm-build-bloq-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "npm", ["pasta"] = npmBloq56, ["script"] = "dev", ["build"] = "npm run build", ["porta"] = portaNpmBloq56,
                },
                ["npm-install-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "npm", ["pasta"] = npmInst56, ["script"] = "dev", ["build"] = "npm install", ["porta"] = PortaLivre56(),
                },
                ["cmd-porta-56"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando", ["pasta"] = cmdPasta56, ["comando"] = cmdLongo56, ["shell"] = "auto", ["porta"] = portaCmd56,
                },
            },
        };
        File.WriteAllText(Config.Arquivo, cfg56.ToJsonString());

        var runner56 = new Runner(stopTimeoutSeg: 2);
        var logs56 = new List<string>();
        runner56.Logs.Direto = linha => { lock (logs56) logs56.Add(linha); };
        var portaSrv56 = PortaLivre56();
        var srv56 = new Servidor(runner56, portaSrv56);
        try
        {
            Checar(await srv56.Iniciar(), "#56 servidor HTTP isolado deveria iniciar");
            using var http56 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + portaSrv56) };

            async Task<(System.Net.HttpStatusCode Status, string Corpo)> PostStart56(string perfil)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/p/" + perfil + "/start");
                req.Headers.Add("X-PIT", "1");
                using var resp = await http56.SendAsync(req);
                return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
            }

            // 1a) IPv4 ocupado
            Checar(await Proc.PortaOcupada(portaV4), "#56 Proc.PortaOcupada deve detectar listener IPv4");
            var cliV4 = await ExecutarCli("up", "tc-v4-56");
            Checar(cliV4.Codigo != 0 && cliV4.Stderr.Contains($"porta {portaV4} em uso", StringComparison.Ordinal) &&
                !Directory.Exists(Path.Combine(bases56, "tc-v4-56")),
                $"#56 pit up com porta IPv4 ocupada deve falhar sem criar base; code={cliV4.Codigo} err='{cliV4.Stderr}'");

            // 1b) IPv6 ocupado (quando o host suporta bind em ::1)
            if (listenerV6 != null)
            {
                Checar(await Proc.PortaOcupada(portaV6), "#56 Proc.PortaOcupada deve detectar listener IPv6 (::1)");
                var cliV6 = await ExecutarCli("up", "tc-v6-56");
                Checar(cliV6.Codigo != 0 && cliV6.Stderr.Contains($"porta {portaV6} em uso", StringComparison.Ordinal) &&
                    !Directory.Exists(Path.Combine(bases56, "tc-v6-56")),
                    $"#56 pit up com porta IPv6 ocupada deve falhar sem criar base; code={cliV6.Codigo} err='{cliV6.Stderr}'");
                var falhouV6 = false;
                try { await runner56.Acao("tc-v6-56", "start"); }
                catch (ErroRunner ex) { falhouV6 = ex.Message.Contains($"porta {portaV6} em uso", StringComparison.Ordinal); }
                Checar(falhouV6, "#56 Runner.Acao start deve detectar porta IPv6 ocupada");
            }

            // 2) Portas verificadas ANTES do --build (Tomcat shutdown/debug e npm HTTP) sem rodar mvn/npm build.
            var cliShut = await ExecutarCli("up", "tc-build-shut-56", "--build");
            Checar(cliShut.Codigo != 0 && cliShut.Stderr.Contains("porta de shutdown", StringComparison.Ordinal) &&
                !File.Exists(marcadorMvn56),
                $"#56 pit up --build com shutdown ocupada deve falhar antes do mvn; code={cliShut.Codigo} err='{cliShut.Stderr}'");

            var cliDbg = await ExecutarCli("up", "tc-build-dbg-56", "--debug", "--build");
            Checar(cliDbg.Codigo != 0 && cliDbg.Stderr.Contains("porta de debug", StringComparison.Ordinal) &&
                !File.Exists(marcadorMvn56),
                $"#56 pit up --debug --build com debug ocupada deve falhar antes do mvn; code={cliDbg.Codigo} err='{cliDbg.Stderr}'");

            var cliNpmBloq = await ExecutarCli("up", "npm-build-bloq-56", "--build");
            Checar(cliNpmBloq.Codigo != 0 && cliNpmBloq.Stderr.Contains($"porta {portaNpmBloq56} em uso", StringComparison.Ordinal) &&
                !File.Exists(marcadorNpmBloq56) && !Directory.Exists(Path.Combine(raiz, "cache", "npm-build-bloq-56")),
                $"#56 pit up --build (npm) com porta ocupada deve falhar antes do build e sem criar cache; code={cliNpmBloq.Codigo} err='{cliNpmBloq.Stderr}'");

            // 3) docBase fixo ausente e sem WEB-INF: ResolverDocBase retorna null; CLI e HTTP 400 falham sem criar p.Base.
            Checar(Tomcat.ResolverDocBase(new Artefato { Contexto = "/app", DocBase = docAusente56 }) == null,
                "#56 ResolverDocBase deve retornar null para docBase fixo inexistente");
            Checar(Tomcat.ResolverDocBase(new Artefato { Contexto = "/app", DocBase = docSemWebInf56 }) == null,
                "#56 ResolverDocBase deve retornar null para docBase fixo sem WEB-INF");
            Checar(Tomcat.ResolverDocBase(new Artefato { Contexto = "/app", DocBase = docValido56 }) == docValido56,
                "#56 ResolverDocBase deve aceitar docBase fixo existente com WEB-INF");

            var cliDocAusente = await ExecutarCli("up", "tc-doc-ausente-56");
            Checar(cliDocAusente.Codigo != 0 && cliDocAusente.Stderr.Contains("docBase configurado para /app não existe", StringComparison.Ordinal) &&
                !Directory.Exists(Path.Combine(bases56, "tc-doc-ausente-56")),
                $"#56 docBase inexistente na CLI deve falhar sem criar base; code={cliDocAusente.Codigo} err='{cliDocAusente.Stderr}'");
            var (stDocAus, corpoDocAus) = await PostStart56("tc-doc-ausente-56");
            Checar(stDocAus == System.Net.HttpStatusCode.BadRequest && corpoDocAus.Contains("docBase configurado para /app", StringComparison.Ordinal) &&
                !Directory.Exists(Path.Combine(bases56, "tc-doc-ausente-56")),
                $"#56 POST start com docBase inexistente deve retornar 400 sem criar base; status={(int)stDocAus} body='{corpoDocAus}'");

            var cliDocSemWebInf = await ExecutarCli("up", "tc-doc-sem-webinf-56");
            Checar(cliDocSemWebInf.Codigo != 0 && cliDocSemWebInf.Stderr.Contains("não tem WEB-INF", StringComparison.Ordinal) &&
                !Directory.Exists(Path.Combine(bases56, "tc-doc-sem-webinf-56")),
                $"#56 docBase sem WEB-INF na CLI deve falhar sem criar base; code={cliDocSemWebInf.Codigo} err='{cliDocSemWebInf.Stderr}'");
            var (stDocWeb, corpoDocWeb) = await PostStart56("tc-doc-sem-webinf-56");
            Checar(stDocWeb == System.Net.HttpStatusCode.BadRequest && corpoDocWeb.Contains("WEB-INF", StringComparison.Ordinal) &&
                !Directory.Exists(Path.Combine(bases56, "tc-doc-sem-webinf-56")),
                $"#56 POST start com docBase sem WEB-INF deve retornar 400 sem criar base; status={(int)stDocWeb} body='{corpoDocWeb}'");

            // 4) JavaHome inválido, confOrigem ausente, server.xml ausente/inválido: falha clara sem criar p.Base.
            foreach (var (perfil56, trecho56) in new[]
            {
                ("tc-java-invalido-56", So.Exe("java") + " não encontrado"),
                ("tc-conf-ausente-56", "pasta de conf não existe"),
                ("tc-sem-server-56", "server.xml não encontrado"),
                ("tc-server-invalido-56", "server.xml sem <Connector"),
            })
            {
                var cliErr = await ExecutarCli("up", perfil56);
                Checar(cliErr.Codigo != 0 && cliErr.Stderr.Contains(trecho56, StringComparison.Ordinal) &&
                    !Directory.Exists(Path.Combine(bases56, perfil56)),
                    $"#56 CLI {perfil56} deve falhar com '{trecho56}' sem criar base; code={cliErr.Codigo} err='{cliErr.Stderr}'");
                var (stErr, bodyErr) = await PostStart56(perfil56);
                Checar(stErr == System.Net.HttpStatusCode.BadRequest && bodyErr.Contains(trecho56, StringComparison.Ordinal) &&
                    !Directory.Exists(Path.Combine(bases56, perfil56)),
                    $"#56 HTTP {perfil56} deve retornar 400 com '{trecho56}' sem criar base; status={(int)stErr} body='{bodyErr}'");
            }
            Checar(!File.Exists(marcadorCat56), "#56 nenhuma falha de pré-requisito deveria lançar o Catalina");

            // 4b) Base existente intacta quando o 2º artefato falha no docBase.
            var basePreservada56 = Path.Combine(bases56, "tc-preservada-56");
            var perfilOk56 = new Perfil
            {
                Nome = "tc-preservada-56", Tipo = TipoPerfil.Tomcat, Home = tomcat56, JavaHome = java56,
                Base = basePreservada56, ConfOrigem = Path.Combine(tomcat56, "conf"),
                Porta = 18560, PortaShutdown = 18505,
                Artefatos = [new Artefato { Repo = repo56, Contexto = "/ok", DocBase = docValido56 }],
            };
            Tomcat.PrepararBase(perfilOk56);
            var serverAntes56 = Path.Combine(basePreservada56, "conf", "server.xml");
            var ctxAntes56 = Path.Combine(basePreservada56, "conf", "Catalina", "localhost", "ok.xml");
            File.WriteAllText(serverAntes56, "<!-- intacto-56 -->");
            var perfilSegundoRuim56 = new Perfil
            {
                Nome = "tc-preservada-56", Tipo = TipoPerfil.Tomcat, Home = tomcat56, JavaHome = java56,
                Base = basePreservada56, ConfOrigem = Path.Combine(tomcat56, "conf"),
                Porta = 18561, PortaShutdown = 18506,
                Artefatos =
                [
                    new Artefato { Repo = repo56, Contexto = "/ok", DocBase = docValido56 },
                    new Artefato { Repo = repo56, Contexto = "/quebrado", DocBase = docAusente56 },
                ],
            };
            var falhouSegundo56 = false;
            try { Tomcat.PrepararBase(perfilSegundoRuim56); }
            catch (ErroRunner ex) { falhouSegundo56 = ex.Message.Contains("docBase configurado para /quebrado", StringComparison.Ordinal); }
            Checar(falhouSegundo56 && File.ReadAllText(serverAntes56) == "<!-- intacto-56 -->" && File.Exists(ctxAntes56),
                "#56 falha no 2º artefato não pode alterar server.xml nem apagar contextos já gravados em p.Base");

            // 5a) Não regressão: perfil Comando com porta ocupada continua subindo com aviso PortaOcupadaAntes.
            await runner56.Acao("cmd-porta-56", "start");
            Checar(runner56.EmExecucao().Contains("cmd-porta-56"), "#56 Comando com porta ocupada deve subir normalmente");
            bool avisouPortaCmd56;
            lock (logs56) avisouPortaCmd56 = logs56.Any(l => l.Contains($"[pit] AVISO porta {portaCmd56} já estava em uso antes desta execução", StringComparison.Ordinal));
            Checar(avisouPortaCmd56, "#56 Comando com porta ocupada deve emitir aviso PortaOcupadaAntes");

            // 5b) Não regressão: npm sem node_modules com --build que cria node_modules continua funcionando.
            var cliNpmInst = await ExecutarCli("up", "npm-install-56", "--build");
            Checar(cliNpmInst.Codigo == 0 && File.Exists(marcadorNpmInst56) &&
                Directory.Exists(Path.Combine(npmInst56, "node_modules")) &&
                cliNpmInst.Stdout.Contains("NPM56 run dev", StringComparison.Ordinal),
                $"#56 npm --build criando node_modules deve funcionar; code={cliNpmInst.Codigo} out='{cliNpmInst.Stdout}' err='{cliNpmInst.Stderr}'");

            Console.WriteLine($"OK #56 pré-requisitos antes do pit up (IPv4{(listenerV6 != null ? "+IPv6" : "")}, portas antes do --build, docBase/WEB-INF, JavaHome/confOrigem/server.xml sem tocar em p.Base, Comando e npm --build)");
        }
        finally
        {
            await srv56.Parar();
            await runner56.PararTodos(["cmd-porta-56"]);
            listenerV4.Stop();
            listenerV6?.Stop();
            listenerShutdown56.Stop();
            listenerDebug56.Stop();
            listenerNpm56.Stop();
            listenerCmd56.Stop();
        }
    }

    // #41: aviso opcional não bloqueante de muitos perfis no ar (AVISO_PERFIS_NO_AR) em Ajustes, Core, HTTP e CLI.
    {
        static int PortaLivre41()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        static void MatarSeVivo41(int pid)
        {
            if (pid <= 0) return;
            try
            {
                using var pr = Process.GetProcessById(pid);
                if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
            }
            catch { }
        }

        var envAnterior41 = File.Exists(Env.Arquivo) ? File.ReadAllText(Env.Arquivo) : null;
        var pasta41 = Path.Combine(raiz, "aviso-41");
        Directory.CreateDirectory(pasta41);
        var cmdLongo41 = So.Windows ? "ping 127.0.0.1 -t >nul" : "sleep 60";
        var nomes41 = new[] { "av41-1", "av41-2", "av41-3", "av41-4", "av41-5" };
        var perfis41 = new System.Text.Json.Nodes.JsonObject();
        foreach (var n41 in nomes41)
        {
            perfis41[n41] = new System.Text.Json.Nodes.JsonObject
            {
                ["tipo"] = "comando",
                ["comando"] = cmdLongo41,
                ["shell"] = "auto",
                ["pasta"] = pasta41,
            };
        }
        File.WriteAllText(Config.Arquivo, new System.Text.Json.Nodes.JsonObject { ["perfis"] = perfis41 }.ToJsonString());

        var runner41 = new Runner(stopTimeoutSeg: 2);
        var logs41 = new List<(string Perfil, string Linha)>();
        var corromperPerfisNaSubida41 = false;
        runner41.Logs.Direto = linha =>
        {
            lock (logs41) logs41.Add(("*", linha));
            if (corromperPerfisNaSubida41 && linha.StartsWith("[pit] comando |", StringComparison.Ordinal))
            {
                corromperPerfisNaSubida41 = false;
                File.WriteAllText(Config.Arquivo, "{ json invalido");
            }
        };
        var portaSrv41 = PortaLivre41();
        var srv41 = new Servidor(runner41, portaSrv41);
        var pidsExternos41 = new List<int>();
        try
        {
            // 1) Validação do ajuste AVISO_PERFIS_NO_AR via Ajustes.Gravar (grava no .env da PIT_RAIZ).
            foreach (var invalido41 in new[] { "0", "-2", "abc" })
            {
                var recusou41 = false;
                try { Ajustes.Gravar(new Dictionary<string, string?> { ["AVISO_PERFIS_NO_AR"] = invalido41 }); }
                catch (ErroRunner) { recusou41 = true; }
                Checar(recusou41, $"#41 Ajustes.Gravar deve rejeitar AVISO_PERFIS_NO_AR='{invalido41}'");
            }
            Ajustes.Gravar(new Dictionary<string, string?> { ["STOP_TIMEOUT_SEG"] = "2", ["AVISO_PERFIS_NO_AR"] = "2" });
            Checar(Ajustes.AvisoPerfisNoAr == 2 && Ajustes.Ler()["AVISO_PERFIS_NO_AR"] == "2",
                "#41 Ajustes.Gravar('2') deve ativar AvisoPerfisNoAr=2");
            Ajustes.Gravar(new Dictionary<string, string?> { ["AVISO_PERFIS_NO_AR"] = "" });
            Checar(Ajustes.AvisoPerfisNoAr == null && Ajustes.Ler()["AVISO_PERFIS_NO_AR"] == "",
                "#41 Ajustes.Gravar('') deve desligar AvisoPerfisNoAr");

            // 2) Desligado por padrão: subir vários perfis (local + externo) não emite aviso.
            var rDes1 = await runner41.Acao("av41-1", "start");
            Checar(rDes1.Aviso == null, $"#41 sem limite configurado não deve avisar (av41-1): {rDes1.Aviso}");
            var cliDes2 = await ExecutarCli("up", "av41-2", "--detach");
            Checar(cliDes2.Codigo == 0 && !cliDes2.Stdout.Contains("[pit] AVISO", StringComparison.Ordinal),
                $"#41 sem limite configurado CLI não deve avisar (av41-2): code={cliDes2.Codigo} out='{cliDes2.Stdout}' err='{cliDes2.Stderr}'");
            if (PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "av41-2")) is { Pid: > 0 } pidDes2) pidsExternos41.Add(pidDes2.Pid);
            var rDes3 = await runner41.Acao("av41-3", "start");
            Checar(rDes3.Aviso == null, $"#41 sem limite configurado não deve avisar ao subir 3º perfil: {rDes3.Aviso}");
            await runner41.PararTodos(new[] { "av41-1", "av41-2", "av41-3" });
            await EsperarAsync(async () => (await runner41.Status()).All(s => !s.EmUso), 10000);

            // 3) Abaixo do limite (AVISO_PERFIS_NO_AR=2): com 1 perfil ativo, subir o 2º não emite aviso.
            Ajustes.Gravar(new Dictionary<string, string?> { ["STOP_TIMEOUT_SEG"] = "2", ["AVISO_PERFIS_NO_AR"] = "2" });
            var rLim1 = await runner41.Acao("av41-1", "start");
            Checar(rLim1.Aviso == null, $"#41 com 0 ativos (limite 2) não deve avisar: {rLim1.Aviso}");
            var cliLim2 = await ExecutarCli("up", "av41-2", "--detach");
            Checar(cliLim2.Codigo == 0 && !cliLim2.Stdout.Contains("[pit] AVISO", StringComparison.Ordinal),
                $"#41 com 1 ativo (limite 2) CLI não deve avisar ao subir o 2º: code={cliLim2.Codigo} out='{cliLim2.Stdout}' err='{cliLim2.Stderr}'");
            if (PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "av41-2")) is { Pid: > 0 } pidLim2) pidsExternos41.Add(pidLim2.Pid);

            // 4) No limite e acima do limite (não bloqueante): 2 ativos (av41-1 local + av41-2 externo).
            // 4a) Runner.Acao (Desktop/Bandeja): sobe 3º perfil e retorna aviso com contagem e limite.
            var rLim3 = await runner41.Acao("av41-3", "start");
            Checar(rLim3.Aviso != null &&
                rLim3.Aviso.Contains("2 perfis no ar", StringComparison.Ordinal) &&
                rLim3.Aviso.Contains("limite 2", StringComparison.Ordinal),
                $"#41 ao subir 3º perfil com 2 ativos deve retornar aviso não bloqueante; obtido: '{rLim3.Aviso}'");
            Checar(runner41.EmExecucao().Contains("av41-3"), "#41 aviso não pode bloquear a subida de av41-3");

            // 4b) API HTTP POST /api/p/av41-4/start (UI Web / MCP): retorna 200 OK com campo JSON "aviso".
            Checar(await srv41.Iniciar(), "#41 servidor HTTP isolado deveria iniciar");
            using var http41 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + portaSrv41) };
            using (var req4 = new HttpRequestMessage(HttpMethod.Post, "/api/p/av41-4/start"))
            {
                req4.Headers.Add("X-PIT", "1");
                using var resp4 = await http41.SendAsync(req4);
                var body4 = await resp4.Content.ReadAsStringAsync();
                var json4 = System.Text.Json.Nodes.JsonNode.Parse(body4) as System.Text.Json.Nodes.JsonObject;
                var avisoHttp = json4?["aviso"]?.ToString() ?? "";
                Checar(resp4.IsSuccessStatusCode &&
                    avisoHttp.Contains("3 perfis no ar", StringComparison.Ordinal) &&
                    avisoHttp.Contains("limite 2", StringComparison.Ordinal),
                    $"#41 POST /api/p/av41-4/start deve subir e retornar aviso no JSON; status={(int)resp4.StatusCode} body='{body4}'");
            }

            // 4c) CLI pit up --detach: retorna código 0, imprime [pit] AVISO e sobe o 5º perfil.
            var cliLim5 = await ExecutarCli("up", "av41-5", "--detach");
            Checar(cliLim5.Codigo == 0 &&
                cliLim5.Stdout.Contains("[pit] AVISO", StringComparison.Ordinal) &&
                cliLim5.Stdout.Contains("limite 2", StringComparison.Ordinal) &&
                cliLim5.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal),
                $"#41 pit up --detach acima do limite deve avisar sem bloquear; code={cliLim5.Codigo} out='{cliLim5.Stdout}' err='{cliLim5.Stderr}'");
            var reg5 = PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "av41-5"));
            Checar(reg5 is { Pid: > 0 } && So.ProcessoVivo(reg5.Value.Pid), "#41 av41-5 deve ficar vivo após aviso na CLI");
            if (reg5 is { Pid: > 0 }) pidsExternos41.Add(reg5.Value.Pid);

            // 5) Erro de subida não deve emitir aviso falso (perfil já no ar).
            int avisosAntesErro;
            lock (logs41) avisosAntesErro = logs41.Count(x => x.Linha.Contains("[pit] AVISO", StringComparison.Ordinal));
            var falhouLocal = false;
            try { await runner41.Acao("av41-1", "start"); }
            catch (ErroRunner) { falhouLocal = true; }
            int avisosDepoisErro;
            lock (logs41) avisosDepoisErro = logs41.Count(x => x.Linha.Contains("[pit] AVISO", StringComparison.Ordinal));
            Checar(falhouLocal && avisosDepoisErro == avisosAntesErro,
                "#41 erro ao tentar subir perfil já no ar não deve emitir aviso falso no Runner");

            var cliErro5 = await ExecutarCli("up", "av41-5", "--detach");
            Checar(cliErro5.Codigo != 0 && !cliErro5.Stdout.Contains("[pit] AVISO", StringComparison.Ordinal),
                $"#41 erro na CLI com perfil já no ar não deve emitir aviso falso; code={cliErro5.Codigo} out='{cliErro5.Stdout}' err='{cliErro5.Stderr}'");

            // 6) P1: falha ao avaliar o aviso depois da subida (ex.: perfis.json inválido) não pode derrubar a ação nem deixar erro.
            await runner41.Parar("av41-4");
            await EsperarAsync(() => Task.FromResult(!runner41.EmExecucao().Contains("av41-4")), 5000);
            var perfisValido41 = File.ReadAllText(Config.Arquivo);
            int logsAntesFalhaAviso;
            lock (logs41) logsAntesFalhaAviso = logs41.Count;
            try
            {
                corromperPerfisNaSubida41 = true;
                var rFalhaAviso = await runner41.Acao("av41-4", "start");
                Checar(!corromperPerfisNaSubida41, "#41 o teste deveria ter corrompido perfis.json durante a subida de av41-4");
                Checar(rFalhaAviso.Aviso == null,
                    $"#41 falha ao avaliar aviso deve devolver Aviso == null; obtido: '{rFalhaAviso.Aviso}'");
                Checar(runner41.EmExecucao().Contains("av41-4"),
                    "#41 perfil av41-4 deve permanecer rodando quando a avaliação do aviso falha");
                List<string> novosLogs41;
                lock (logs41) novosLogs41 = logs41.Skip(logsAntesFalhaAviso).Select(x => x.Linha).ToList();
                Checar(novosLogs41.Any(l => l.Contains("[pit] AVISO", StringComparison.Ordinal) && l.Contains("perfis.json", StringComparison.Ordinal)),
                    $"#41 falha na avaliação do aviso deve registrar [pit] AVISO no log; logs: {string.Join(" | ", novosLogs41)}");
                Checar(!novosLogs41.Any(l => l.Contains("[pit] ERRO", StringComparison.Ordinal)),
                    $"#41 falha na avaliação do aviso não deve gravar [pit] ERRO; logs: {string.Join(" | ", novosLogs41)}");
            }
            finally
            {
                corromperPerfisNaSubida41 = false;
                File.WriteAllText(Config.Arquivo, perfisValido41);
            }

            // 7) P2: reiniciar com limite atingido emite aviso (sem contar o próprio perfil) e conclui o reinício.
            var pidAntesReinicio41 = PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "av41-1"))?.Pid ?? 0;
            var rReinicio41 = await runner41.Acao("av41-1", "reiniciar");
            Checar(rReinicio41.Aviso != null &&
                rReinicio41.Aviso.Contains("limite 2", StringComparison.Ordinal) &&
                !rReinicio41.Aviso.Contains("av41-1", StringComparison.Ordinal),
                $"#41 reiniciar com outros perfis acima do limite deve avisar sem contar av41-1; obtido: '{rReinicio41.Aviso}'");
            await EsperarAsync(() =>
            {
                var pidAtual = PidArquivo.Ler(Config.LerPerfil(Config.Ler(), "av41-1"))?.Pid ?? 0;
                return Task.FromResult(pidAtual > 0 && pidAtual != pidAntesReinicio41 && runner41.EmExecucao().Contains("av41-1"));
            }, 15000);

            // 8) P2: AVISO_PERFIS_NO_AR inválido editado à mão no .env desliga o aviso sem falhar e loga uma única vez.
            File.WriteAllText(Env.Arquivo, "STOP_TIMEOUT_SEG=2\nAVISO_PERFIS_NO_AR=abc\n");
            Env.Recarregar();
            await runner41.Parar("av41-4");
            await runner41.Parar("av41-3");
            await EsperarAsync(() => Task.FromResult(!runner41.EmExecucao().Contains("av41-4") && !runner41.EmExecucao().Contains("av41-3")), 5000);
            int logsAntesEnvInvalido;
            lock (logs41) logsAntesEnvInvalido = logs41.Count;
            var rInv1 = await runner41.Acao("av41-4", "start");
            var rInv2 = await runner41.Acao("av41-3", "start");
            Checar(rInv1.Aviso == null && rInv2.Aviso == null,
                $"#41 AVISO_PERFIS_NO_AR inválido no .env deve devolver Aviso == null; obtidos: '{rInv1.Aviso}', '{rInv2.Aviso}'");
            int avisosEnvInvalido;
            lock (logs41) avisosEnvInvalido = logs41.Skip(logsAntesEnvInvalido)
                .Count(x => x.Linha.Contains("[pit] AVISO AVISO_PERFIS_NO_AR inválido no .env ('abc')", StringComparison.Ordinal));
            Checar(avisosEnvInvalido == 1,
                $"#41 AVISO_PERFIS_NO_AR inválido no .env deve logar exatamente 1 vez; obtido: {avisosEnvInvalido}");

            Console.WriteLine("OK #41 ajuste AVISO_PERFIS_NO_AR e aviso não bloqueante de muitos perfis no ar (Core, API HTTP, CLI, restart e falha protegida)");
        }
        finally
        {
            await srv41.Parar();
            await runner41.PararTodos(nomes41);
            foreach (var pid in pidsExternos41) MatarSeVivo41(pid);
            if (envAnterior41 != null) File.WriteAllText(Env.Arquivo, envAnterior41);
            else try { File.Delete(Env.Arquivo); } catch { }
            Env.Recarregar();
        }
    }

    // #57: último build/sync servido (leitor Git puro, cache/<perfil>/servido.json, status CLI/JSON/HTTP e ciclo de vida)
    {
        static int PortaLivre57()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }

        var fx57 = Path.Combine(raiz, "servido-57");
        Directory.CreateDirectory(fx57);

        const string shaNormal57 = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";
        const string shaDetached57 = "ABCDEF0123456789ABCDEF0123456789ABCDEF01";
        const string sha6457 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string shaPacked57 = "99887766554433221100ffeeddccbbaa11223344";
        const string shaWorktree57 = "fedcba9876543210fedcba9876543210fedcba98";
        const string shaSync57 = "1234567890abcdef1234567890abcdef12345678";
        const string shaWeb57 = "1111111222222233333334444444555555566666";
        const string shaApi57 = "aaaaaaaabbbbbbbbccccccccddddddddeeeeeeee";

        // 1) Leitor Git puro: normal, subpasta, detached (40/64 hex), packed-refs, worktree (relativo/absoluto + commondir), unborn, sem git e path traversal
        var repoNormal57 = Path.Combine(fx57, "repo-normal");
        var subModulo57 = Path.Combine(repoNormal57, "modulo", "sub");
        Directory.CreateDirectory(subModulo57);
        Directory.CreateDirectory(Path.Combine(repoNormal57, ".git", "refs", "heads"));
        File.WriteAllText(Path.Combine(repoNormal57, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(repoNormal57, ".git", "refs", "heads", "main"), shaNormal57 + "\n");

        var gitNormal57 = Servido.LerCommitGit(repoNormal57);
        Checar(gitNormal57 is { Curto: "a1b2c3d", Completo: shaNormal57 }, $"#57 LerCommitGit repo normal: {gitNormal57}");
        var gitSub57 = Servido.LerCommitGit(subModulo57);
        Checar(gitSub57 is { Curto: "a1b2c3d", Completo: shaNormal57 }, $"#57 LerCommitGit subpasta: {gitSub57}");

        // detached HEAD (maiúsculas -> minúsculas) e SHA-256 (64 hex)
        var repoDetached57 = Path.Combine(fx57, "repo-detached");
        Directory.CreateDirectory(Path.Combine(repoDetached57, ".git"));
        File.WriteAllText(Path.Combine(repoDetached57, ".git", "HEAD"), shaDetached57 + "\n");
        var gitDetached57 = Servido.LerCommitGit(repoDetached57);
        Checar(gitDetached57 is { Curto: "abcdef0", Completo: "abcdef0123456789abcdef0123456789abcdef01" },
            $"#57 LerCommitGit detached HEAD: {gitDetached57}");
        File.WriteAllText(Path.Combine(repoDetached57, ".git", "HEAD"), sha6457 + "\n");
        var git6457 = Servido.LerCommitGit(repoDetached57);
        Checar(git6457 is { Curto: "0123456", Completo: sha6457 }, $"#57 LerCommitGit SHA-256: {git6457}");

        // packed-refs (sem arquivo solto em refs/heads)
        var repoPacked57 = Path.Combine(fx57, "repo-packed");
        Directory.CreateDirectory(Path.Combine(repoPacked57, ".git"));
        File.WriteAllText(Path.Combine(repoPacked57, ".git", "HEAD"), "ref: refs/heads/release\n");
        File.WriteAllText(Path.Combine(repoPacked57, ".git", "packed-refs"),
            "# pack-refs with: peeled fully-peeled sorted\n" +
            shaNormal57 + " refs/heads/other\n" +
            "^" + shaDetached57.ToLowerInvariant() + "\n" +
            shaPacked57 + " refs/heads/release\n");
        var gitPacked57 = Servido.LerCommitGit(repoPacked57);
        Checar(gitPacked57 is { Curto: "9988776", Completo: shaPacked57 }, $"#57 LerCommitGit packed-refs: {gitPacked57}");

        // worktree: .git arquivo com gitdir relativo e commondir apontando para o .git principal
        var wtMainGit57 = Path.Combine(fx57, "wt-principal", ".git");
        var wtMeta57 = Path.Combine(wtMainGit57, "worktrees", "feature");
        var wtDir57 = Path.Combine(fx57, "wt-feature");
        Directory.CreateDirectory(Path.Combine(wtMainGit57, "refs", "heads"));
        Directory.CreateDirectory(wtMeta57);
        Directory.CreateDirectory(wtDir57);
        File.WriteAllText(Path.Combine(wtDir57, ".git"), "gitdir: ../wt-principal/.git/worktrees/feature\n");
        File.WriteAllText(Path.Combine(wtMeta57, "commondir"), "../..\n");
        File.WriteAllText(Path.Combine(wtMeta57, "HEAD"), "ref: refs/heads/feature\n");
        File.WriteAllText(Path.Combine(wtMainGit57, "refs", "heads", "feature"), shaWorktree57 + "\n");
        var gitWtRel57 = Servido.LerCommitGit(wtDir57);
        Checar(gitWtRel57 is { Curto: "fedcba9", Completo: shaWorktree57 }, $"#57 LerCommitGit worktree relativo: {gitWtRel57}");

        // worktree com gitdir absoluto e fallback para packed-refs no commondir
        File.WriteAllText(Path.Combine(wtDir57, ".git"), "gitdir: " + wtMeta57 + "\n");
        File.Delete(Path.Combine(wtMainGit57, "refs", "heads", "feature"));
        File.WriteAllText(Path.Combine(wtMainGit57, "packed-refs"), shaPacked57 + " refs/heads/feature\n");
        var gitWtAbs57 = Servido.LerCommitGit(wtDir57);
        Checar(gitWtAbs57 is { Curto: "9988776", Completo: shaPacked57 }, $"#57 LerCommitGit worktree absoluto + packed-refs: {gitWtAbs57}");

        // unborn HEAD, pasta sem Git e ref com path traversal
        var repoUnborn57 = Path.Combine(fx57, "repo-unborn");
        Directory.CreateDirectory(Path.Combine(repoUnborn57, ".git"));
        File.WriteAllText(Path.Combine(repoUnborn57, ".git", "HEAD"), "ref: refs/heads/main\n");
        Checar(Servido.LerCommitGit(repoUnborn57) == null, "#57 unborn HEAD deve retornar null");

        var pastaSemGit57 = Path.Combine(fx57, "sem-git");
        Directory.CreateDirectory(pastaSemGit57);
        Checar(Servido.LerCommitGit(pastaSemGit57) == null, "#57 pasta sem .git deve retornar null");

        var repoTraversal57 = Path.Combine(fx57, "repo-traversal");
        Directory.CreateDirectory(Path.Combine(repoTraversal57, ".git"));
        File.WriteAllText(Path.Combine(repoTraversal57, "fora.txt"), shaNormal57 + "\n");
        foreach (var refRuim57 in new[] { "ref: ../fora.txt", "ref: ../../fora.txt", "ref: /etc/passwd", "ref: refs\\heads\\main" })
        {
            File.WriteAllText(Path.Combine(repoTraversal57, ".git", "HEAD"), refRuim57 + "\n");
            Checar(Servido.LerCommitGit(repoTraversal57) == null, $"#57 ref inválida '{refRuim57}' deve retornar null");
        }

        // Formatação ServidoTexto: outro dia e 4+ repos com +1
        var refAgora57 = new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
        var ontem57 = new DateTimeOffset(2026, 12, 6, 9, 45, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var txtMulti57 = ResumoStatus.ServidoTexto(new UltimoServido
        {
            Operacao = "build",
            Em = ontem57,
            Repos =
            [
                new ServidoRepo("a", "1111111"),
                new ServidoRepo("b", "2222222"),
                new ServidoRepo("c", null),
                new ServidoRepo("d", "4444444"),
            ],
        }, refAgora57);
        Checar(txtMulti57.Contains("build ", StringComparison.Ordinal) &&
            txtMulti57.Contains("(a@1111111, b@2222222, c +1)", StringComparison.Ordinal) &&
            txtMulti57.Contains("/", StringComparison.Ordinal),
            $"#57 ServidoTexto multi-repo/outro dia: '{txtMulti57}'");

        // 2) Cenários integrados: build OK, build falho preservando anterior, sync OK/falho, sem Git, multi-repo, CLI, HTTP, renomear, remover e JSON corrompido
        File.WriteAllText(Path.Combine(repoNormal57, "package.json"), "{\"name\":\"app57\",\"scripts\":{\"dev\":\"echo dev\"}}");
        File.WriteAllText(Path.Combine(pastaSemGit57, "package.json"), "{\"name\":\"semgit57\",\"scripts\":{\"dev\":\"echo dev\"}}");

        var repoTc57 = Path.Combine(fx57, "repo-tc");
        Directory.CreateDirectory(Path.Combine(repoTc57, ".git", "refs", "heads"));
        Directory.CreateDirectory(Path.Combine(repoTc57, "src"));
        File.WriteAllText(Path.Combine(repoTc57, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(repoTc57, ".git", "refs", "heads", "main"), shaSync57 + "\n");
        File.WriteAllText(Path.Combine(repoTc57, "src", "index.html"), "<h1>v1</h1>");
        var docTc57 = Path.Combine(fx57, "doc-tc");
        Directory.CreateDirectory(Path.Combine(docTc57, "WEB-INF"));

        var repoWeb57 = Path.Combine(fx57, "repo-web");
        var repoApi57 = Path.Combine(fx57, "repo-api");
        Directory.CreateDirectory(Path.Combine(repoWeb57, ".git", "refs", "heads"));
        Directory.CreateDirectory(Path.Combine(repoWeb57, "src"));
        File.WriteAllText(Path.Combine(repoWeb57, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(repoWeb57, ".git", "refs", "heads", "main"), shaWeb57 + "\n");
        File.WriteAllText(Path.Combine(repoWeb57, "src", "w.txt"), "web");
        Directory.CreateDirectory(Path.Combine(repoApi57, ".git", "refs", "heads"));
        Directory.CreateDirectory(Path.Combine(repoApi57, "src"));
        File.WriteAllText(Path.Combine(repoApi57, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(repoApi57, ".git", "refs", "heads", "main"), shaApi57 + "\n");
        File.WriteAllText(Path.Combine(repoApi57, "src", "a.txt"), "api");
        var docWeb57 = Path.Combine(fx57, "doc-web");
        var docApi57 = Path.Combine(fx57, "doc-api");
        Directory.CreateDirectory(Path.Combine(docWeb57, "WEB-INF"));
        Directory.CreateDirectory(Path.Combine(docApi57, "WEB-INF"));

        var cmdFalha57 = So.Windows ? "cmd /d /c exit 1" : "exit 1";
        File.WriteAllText(Config.Arquivo, new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["npm57"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "npm",
                    ["pasta"] = repoNormal57,
                    ["script"] = "dev",
                    ["porta"] = PortaLivre57(),
                    ["build"] = "echo build-ok-57",
                },
                ["semgit57"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "npm",
                    ["pasta"] = pastaSemGit57,
                    ["script"] = "dev",
                    ["porta"] = PortaLivre57(),
                    ["build"] = "echo build-sem-git-57",
                },
                ["tc57"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = PortaLivre57(),
                    ["portaShutdown"] = PortaLivre57(),
                    ["portaDebug"] = PortaLivre57(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["repo"] = repoTc57,
                            ["modulo"] = ".",
                            ["contexto"] = "/tc57",
                            ["docBase"] = docTc57,
                            ["sync"] = new System.Text.Json.Nodes.JsonArray
                            {
                                new System.Text.Json.Nodes.JsonObject { ["de"] = "src", ["para"] = "" },
                            },
                        },
                    },
                },
                ["multi57"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = PortaLivre57(),
                    ["portaShutdown"] = PortaLivre57(),
                    ["portaDebug"] = PortaLivre57(),
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray
                    {
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["repo"] = repoWeb57,
                            ["modulo"] = ".",
                            ["contexto"] = "/web57",
                            ["docBase"] = docWeb57,
                            ["sync"] = new System.Text.Json.Nodes.JsonArray
                            {
                                new System.Text.Json.Nodes.JsonObject { ["de"] = "src", ["para"] = "" },
                            },
                        },
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["repo"] = repoApi57,
                            ["modulo"] = ".",
                            ["contexto"] = "/api57",
                            ["docBase"] = docApi57,
                            ["sync"] = new System.Text.Json.Nodes.JsonArray
                            {
                                new System.Text.Json.Nodes.JsonObject { ["de"] = "src", ["para"] = "" },
                            },
                        },
                    },
                },
            },
        }.ToJsonString());

        var runner57 = new Runner(stopTimeoutSeg: 2);
        var portaSrv57 = PortaLivre57();
        var srv57 = new Servidor(runner57, portaSrv57);
        try
        {
            // 2a) Perfil sem registro: Servido == null, linha sem ruído, JSON omite "servido"
            var stInicial57 = (await runner57.Status()).First(s => s.Nome == "npm57");
            Checar(stInicial57.Servido == null, "#57 perfil sem build/sync deve ter Servido == null");
            var linhaInicial57 = ResumoStatus.Linha(stInicial57);
            Checar(!linhaInicial57.Contains("build ", StringComparison.Ordinal) && !linhaInicial57.Contains("sync ", StringComparison.Ordinal),
                $"#57 linha sem registro não deve ter ruído: '{linhaInicial57}'");
            var jsonInicial57 = JsonAux.Serializar(ResumoStatus.Json(stInicial57));
            Checar(!jsonInicial57.Contains("\"servido\"", StringComparison.Ordinal),
                $"#57 JSON sem registro deve omitir servido: '{jsonInicial57}'");

            // 2b) Build bem-sucedido via CLI: grava servido.json sem alterar versão de perfis.json; aparece em pit status, pit status --json e GET /api/status
            var versaoAntes57 = Config.Versao();
            var cliBuild57 = await ExecutarCli("build", "npm57");
            Checar(cliBuild57.Codigo == 0, $"#57 pit build npm57 deveria passar: code={cliBuild57.Codigo} out='{cliBuild57.Stdout}' err='{cliBuild57.Stderr}'");
            Checar(Config.Versao() == versaoAntes57, "#57 registrar servido.json não pode alterar perfis.json");

            var pNpm57 = Config.LerPerfil(Config.Ler(), "npm57");
            var arqServido57 = Servido.Arquivo(pNpm57);
            Checar(File.Exists(arqServido57), "#57 cache/npm57/servido.json deve existir após build");
            var lidoBuild57 = Servido.Ler(pNpm57);
            Checar(lidoBuild57 is { Operacao: "build", Em: > 0, Commit: "a1b2c3d", CommitCompleto: shaNormal57, Repos: null },
                $"#57 servido.json após build: {JsonAux.Serializar(lidoBuild57)}");

            var cliStTxt57 = await ExecutarCli("status");
            Checar(cliStTxt57.Codigo == 0 && cliStTxt57.Stdout.Contains("npm57", StringComparison.Ordinal) &&
                cliStTxt57.Stdout.Contains("build ", StringComparison.Ordinal) && cliStTxt57.Stdout.Contains("@a1b2c3d", StringComparison.Ordinal),
                $"#57 pit status deve mostrar build e @a1b2c3d: '{cliStTxt57.Stdout}'");

            var cliStJson57 = await ExecutarCli("status", "--json");
            Checar(cliStJson57.Codigo == 0, $"#57 pit status --json falhou: {cliStJson57.Stderr}");
            var arrSt57 = System.Text.Json.Nodes.JsonNode.Parse(cliStJson57.Stdout) as System.Text.Json.Nodes.JsonArray;
            var objNpmJson57 = arrSt57?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(x => x["nome"]?.ToString() == "npm57");
            var objSemGitJson57 = arrSt57?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(x => x["nome"]?.ToString() == "semgit57");
            Checar(objNpmJson57?["servido"]?["operacao"]?.ToString() == "build" &&
                objNpmJson57?["servido"]?["commit"]?.ToString() == "a1b2c3d" &&
                objNpmJson57?["servido"]?["commitCompleto"]?.ToString() == shaNormal57,
                $"#57 pit status --json deve expor servido de npm57: '{cliStJson57.Stdout}'");
            Checar(objSemGitJson57 != null && objSemGitJson57["servido"] == null,
                "#57 pit status --json deve omitir servido de perfil sem registro");

            Checar(await srv57.Iniciar(), "#57 servidor HTTP isolado deveria iniciar");
            using var http57 = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + portaSrv57) };
            var respSt57 = await http57.GetStringAsync("/api/status");
            var arrHttp57 = System.Text.Json.Nodes.JsonNode.Parse(respSt57) as System.Text.Json.Nodes.JsonArray;
            var objHttpNpm57 = arrHttp57?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(x => x["nome"]?.ToString() == "npm57");
            Checar(objHttpNpm57?["servido"]?["operacao"]?.ToString() == "build" &&
                objHttpNpm57?["servido"]?["commit"]?.ToString() == "a1b2c3d",
                $"#57 GET /api/status deve expor servido: '{respSt57}'");

            // 2c) Build que falha não sobrescreve o último build bem-sucedido
            var emAntesFalha57 = lidoBuild57!.Em;
            File.WriteAllText(Path.Combine(repoNormal57, ".git", "refs", "heads", "main"), shaWorktree57 + "\n");
            Config.AlterarAtual(c => ((System.Text.Json.Nodes.JsonObject)c["perfis"]!["npm57"]!)["build"] = cmdFalha57);
            var buildFalhou57 = false;
            try { await runner57.Build("npm57"); }
            catch (ErroRunner) { buildFalhou57 = true; }
            Checar(buildFalhou57, "#57 build com exit 1 deveria falhar");
            var aposFalha57 = Servido.Ler(Config.LerPerfil(Config.Ler(), "npm57"));
            Checar(aposFalha57 is { Operacao: "build", Commit: "a1b2c3d", CommitCompleto: shaNormal57 } && aposFalha57.Em == emAntesFalha57,
                $"#57 falha de build deve preservar servido.json anterior: {JsonAux.Serializar(aposFalha57)}");

            // 2d) Sync bem-sucedido, sync automático vazio (não sobrescreve) e sync com falha (não sobrescreve)
            var cop57 = runner57.Sync("tc57");
            Checar(cop57 == 1, $"#57 sync inicial de tc57 deveria copiar 1 arquivo, obtido {cop57}");
            var lidoSync57 = Servido.Ler(Config.LerPerfil(Config.Ler(), "tc57"));
            Checar(lidoSync57 is { Operacao: "sync", Commit: "1234567", CommitCompleto: shaSync57 },
                $"#57 servido.json após sync: {JsonAux.Serializar(lidoSync57)}");

            // Sync automático com 0 mudanças não sobrescreve
            var emSync57 = lidoSync57!.Em;
            File.WriteAllText(Path.Combine(repoTc57, ".git", "refs", "heads", "main"), shaWorktree57 + "\n");
            var copAuto57 = runner57.Sync("tc57", automatico: true);
            Checar(copAuto57 == 0, $"#57 sync automático sem mudança deveria copiar 0, obtido {copAuto57}");
            var aposAuto57 = Servido.Ler(Config.LerPerfil(Config.Ler(), "tc57"));
            Checar(aposAuto57?.Em == emSync57 && aposAuto57?.Commit == "1234567",
                "#57 sync automático vazio não deve sobrescrever servido.json");

            // Sync com falha (origem ausente) preserva registro anterior
            Directory.Delete(Path.Combine(repoTc57, "src"), recursive: true);
            runner57.Sync("tc57");
            var aposSyncFalha57 = Servido.Ler(Config.LerPerfil(Config.Ler(), "tc57"));
            Checar(aposSyncFalha57?.Em == emSync57 && aposSyncFalha57?.Commit == "1234567",
                $"#57 sync com falha deve preservar servido.json anterior: {JsonAux.Serializar(aposSyncFalha57)}");

            // 2e) Perfil sem Git grava operacao + em e omite commit
            await runner57.Build("semgit57");
            var lidoSemGit57 = Servido.Ler(Config.LerPerfil(Config.Ler(), "semgit57"));
            Checar(lidoSemGit57 is { Operacao: "build", Em: > 0, Commit: null, CommitCompleto: null, Repos: null },
                $"#57 perfil sem Git deve gravar só operacao+em: {JsonAux.Serializar(lidoSemGit57)}");
            var txtSemGit57 = ResumoStatus.ServidoTexto(lidoSemGit57);
            Checar(txtSemGit57.StartsWith("build ", StringComparison.Ordinal) && !txtSemGit57.Contains('@'),
                $"#57 ServidoTexto sem Git não deve ter '@': '{txtSemGit57}'");

            // 2f) Perfil multi-repo com 2 commits distintos: só nomes curtos, sem caminhos pessoais
            runner57.Sync("multi57");
            var pMulti57 = Config.LerPerfil(Config.Ler(), "multi57");
            var rawMulti57 = File.ReadAllText(Servido.Arquivo(pMulti57));
            Checar(!rawMulti57.Contains(fx57, StringComparison.OrdinalIgnoreCase),
                $"#57 servido.json multi-repo não pode conter caminhos absolutos: '{rawMulti57}'");
            var lidoMulti57 = Servido.Ler(pMulti57);
            Checar(lidoMulti57 is { Operacao: "sync", Commit: null, Repos.Count: 2 } &&
                lidoMulti57.Repos[0] == new ServidoRepo("repo-web", "1111111", shaWeb57) &&
                lidoMulti57.Repos[1] == new ServidoRepo("repo-api", "aaaaaaa", shaApi57),
                $"#57 multi-repo servido.json: {rawMulti57}");
            var txtMultiReal57 = ResumoStatus.ServidoTexto(lidoMulti57);
            Checar(txtMultiReal57.Contains("(repo-web@1111111, repo-api@aaaaaaa)", StringComparison.Ordinal),
                $"#57 ServidoTexto multi-repo: '{txtMultiReal57}'");

            // 2g) Renomear preserva servido.json; Remover limpa servido.json sem apagar cache/; JSON corrompido não quebra Status()
            runner57.Renomear("npm57", "npm57-ren", Config.Versao());
            var pRen57 = Config.LerPerfil(Config.Ler(), "npm57-ren");
            Checar(Servido.Ler(pRen57) is { Operacao: "build", Commit: "a1b2c3d" },
                "#57 Renomear deve preservar servido.json");
            var outroArqCache57 = Path.Combine(pRen57.Cache, "manter.txt");
            File.WriteAllText(outroArqCache57, "ok");
            runner57.Remover("npm57-ren", Config.Versao(), apagarBase: false);
            Checar(!File.Exists(Servido.Arquivo(pRen57)) && Directory.Exists(pRen57.Cache) && File.Exists(outroArqCache57),
                "#57 Remover deve limpar apenas servido.json sem apagar cache/<perfil>");

            // servido.json corrompido não quebra Status()
            File.WriteAllText(Servido.Arquivo(Config.LerPerfil(Config.Ler(), "semgit57")), "{corrompido");
            var stCorrompido57 = (await runner57.Status()).First(s => s.Nome == "semgit57");
            Checar(stCorrompido57.Servido == null && stCorrompido57.Erro == null,
                "#57 servido.json corrompido não deve derrubar Runner.Status()");

            Console.WriteLine("OK #57 último build/sync servido (leitor Git puro, worktree, packed-refs, servido.json, CLI, HTTP, multi-repo e ciclo de vida)");
        }
        finally
        {
            await srv57.Parar();
        }
    }

    // #61: campo opcional aposPronto por perfil (sucesso 1x/subida, nova subida, falha sem derrubar, parada antes/durante, timeout, validação e CLI --detach)
    {
        var fx61 = Path.Combine(raiz, "apos-pronto-61");
        Directory.CreateDirectory(fx61);
        var marcadorOk61 = Path.Combine(fx61, "marcador-ok.txt");
        var marcadorNao61 = Path.Combine(fx61, "marcador-nao.txt");

        var cmdLongo61 = So.Windows ? "ping 127.0.0.1 -t >nul" : "sleep 60";
        var cmdDuploPronto61 = "echo PRONTO_61\necho PRONTO_61\n" + cmdLongo61;
        var hookOk61 = So.Windows
            ? $"cmd /d /c \"echo ok-%PIT_PERFIL%>>\"{marcadorOk61}\" && echo saida-%PIT_PERFIL%\""
            : $"printf 'ok-%s\\n' \"$PIT_PERFIL\" >> '{marcadorOk61}' && echo \"saida-$PIT_PERFIL\"";
        var hookFalha61 = So.Windows ? "cmd /d /c exit 7" : "exit 7";
        var hookNao61 = So.Windows
            ? $"cmd /d /c \"echo nao>>\"{marcadorNao61}\"\""
            : $"echo nao >> '{marcadorNao61}'";
        var hookLento61 = So.Windows ? "ping 127.0.0.1 -n 30 >nul" : "sleep 30";

        File.WriteAllText(Config.Arquivo, new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["ap61-sem"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdLongo61,
                    ["shell"] = "auto",
                    ["pasta"] = fx61,
                },
                ["ap61-ok"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdDuploPronto61,
                    ["shell"] = "auto",
                    ["pasta"] = fx61,
                    ["prontoLog"] = "PRONTO_61",
                    ["aposPronto"] = hookOk61,
                },
                ["ap61-falha"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdLongo61,
                    ["shell"] = "auto",
                    ["pasta"] = fx61,
                    ["aposPronto"] = hookFalha61,
                },
                ["ap61-antes"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdLongo61,
                    ["shell"] = "auto",
                    ["pasta"] = fx61,
                    ["prontoLog"] = "NUNCA_CASA_61",
                    ["aposPronto"] = hookNao61,
                },
                ["ap61-cancel"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = cmdLongo61,
                    ["shell"] = "auto",
                    ["pasta"] = fx61,
                    ["aposPronto"] = hookLento61,
                },
            },
        }.ToJsonString());

        var pidsEncerrados61 = new List<int>();
        var runner61 = new Runner(
            encerrar: (pid, forcar) => { lock (pidsEncerrados61) pidsEncerrados61.Add(pid); So.Encerrar(pid, forcar); },
            stopTimeoutSeg: 2);
        var logs61 = new Dictionary<string, List<string>>();
        void GravarLote61(string perfil, List<string> lote)
        {
            lock (logs61)
            {
                if (!logs61.TryGetValue(perfil, out var lista)) { lista = []; logs61[perfil] = lista; }
                lista.AddRange(lote);
            }
        }
        bool TemLog61(string perfil, string trecho)
        {
            lock (logs61) return logs61.TryGetValue(perfil, out var l) && l.Any(x => x.Contains(trecho, StringComparison.Ordinal));
        }
        foreach (var n61 in new[] { "ap61-sem", "ap61-ok", "ap61-falha", "ap61-antes", "ap61-cancel" })
        {
            var nomeCap61 = n61;
            runner61.Logs.Assinar(nomeCap61, lote => GravarLote61(nomeCap61, lote));
        }

        var pidsTimeout61 = new List<int>();
        var runnerTimeout61 = new Runner(
            encerrar: (pid, forcar) => { lock (pidsTimeout61) pidsTimeout61.Add(pid); So.Encerrar(pid, forcar); },
            stopTimeoutSeg: 2,
            timeoutAposPronto: TimeSpan.FromSeconds(1));
        var logsTimeout61 = new List<string>();
        runnerTimeout61.Logs.Assinar("ap61-cancel", lote => { lock (logsTimeout61) logsTimeout61.AddRange(lote); });

        try
        {
            // 1) Perfil sem aposPronto: comportamento inalterado
            await runner61.Iniciar("ap61-sem", debug: false);
            await EsperarAsync(async () => (await runner61.Status()).First(s => s.Nome == "ap61-sem").Execucao?.Pronto != null, 10000);
            await Task.Delay(300);
            Checar(!TemLog61("ap61-sem", "[pit] aposPronto"), "#61 perfil sem aposPronto não deve disparar gancho");
            await runner61.Parar("ap61-sem");
            await EsperarAsync(() => Task.FromResult(!runner61.EmExecucao().Contains("ap61-sem")), 10000);

            // 2) Execução com sucesso 1x por subida (mesmo com duas linhas casando prontoLog) + saída e PIT_PERFIL no log
            await runner61.Iniciar("ap61-ok", debug: false);
            await EsperarAsync(() => Task.FromResult(TemLog61("ap61-ok", "[pit] aposPronto concluído")), 15000);
            await Task.Delay(300);
            Checar(TemLog61("ap61-ok", "[pit] aposPronto | saida-ap61-ok"), "#61 saída do aposPronto e PIT_PERFIL devem aparecer no log");
            Checar(File.Exists(marcadorOk61) && File.ReadAllLines(marcadorOk61).Length == 1,
                "#61 aposPronto deve executar exatamente 1 vez na mesma subida");

            // 3) Nova subida (parar e iniciar de novo) executa novamente 1x
            await runner61.Parar("ap61-ok");
            await EsperarAsync(() => Task.FromResult(!runner61.EmExecucao().Contains("ap61-ok")), 10000);
            await runner61.Iniciar("ap61-ok", debug: false);
            await EsperarAsync(() => Task.FromResult(File.Exists(marcadorOk61) && File.ReadAllLines(marcadorOk61).Length == 2), 15000);
            Checar(File.ReadAllLines(marcadorOk61).Length == 2, "#61 nova subida deve executar aposPronto novamente");
            await runner61.Parar("ap61-ok");
            await EsperarAsync(() => Task.FromResult(!runner61.EmExecucao().Contains("ap61-ok")), 10000);

            // 4) Falha no comando aposPronto registra erro no log sem derrubar o serviço
            await runner61.Iniciar("ap61-falha", debug: false);
            await EsperarAsync(() => Task.FromResult(TemLog61("ap61-falha", "[pit] ERRO aposPronto falhou (código 7)")), 15000);
            var stFalha61 = (await runner61.Status()).First(s => s.Nome == "ap61-falha");
            Checar(stFalha61.EmUso && stFalha61.Execucao?.Pronto != null && !stFalha61.Execucao.Falha && stFalha61.Execucao.LinhaFalha == null,
                "#61 falha no aposPronto não pode derrubar o perfil nem marcar LinhaFalha");
            await runner61.Parar("ap61-falha");
            await EsperarAsync(() => Task.FromResult(!runner61.EmExecucao().Contains("ap61-falha")), 10000);

            // 5) Parada antes de ficar pronto não dispara aposPronto
            await runner61.Iniciar("ap61-antes", debug: false);
            await EsperarAsync(() => Task.FromResult(runner61.EmExecucao().Contains("ap61-antes")), 10000);
            await Task.Delay(300);
            await runner61.Parar("ap61-antes");
            await EsperarAsync(() => Task.FromResult(!runner61.EmExecucao().Contains("ap61-antes")), 10000);
            Checar(!File.Exists(marcadorNao61) && !TemLog61("ap61-antes", "[pit] aposPronto:"),
                "#61 parar antes de ficar pronto não deve disparar aposPronto");

            // 6) Cancelamento durante aposPronto longo encerra o gancho sem órfão
            lock (pidsEncerrados61) pidsEncerrados61.Clear();
            await runner61.Iniciar("ap61-cancel", debug: false);
            await EsperarAsync(() => Task.FromResult(TemLog61("ap61-cancel", "[pit] aposPronto:")), 15000);
            await Task.Delay(300);
            await runner61.Parar("ap61-cancel");
            await EsperarAsync(() => Task.FromResult(TemLog61("ap61-cancel", "[pit] aposPronto cancelado") && !runner61.EmExecucao().Contains("ap61-cancel")), 15000);
            int[] encerrados61;
            lock (pidsEncerrados61) encerrados61 = pidsEncerrados61.Distinct().ToArray();
            Checar(encerrados61.Length >= 2, $"#61 parada durante aposPronto deve encerrar tanto o gancho quanto o perfil (pids: {string.Join(',', encerrados61)})");
            await EsperarAsync(() => Task.FromResult(encerrados61.All(pid => !So.ProcessoVivo(pid))), 15000);
            Checar(encerrados61.All(pid => !So.ProcessoVivo(pid)), "#61 nenhum processo do perfil ou de aposPronto pode continuar vivo após parada");

            // 7) Timeout do aposPronto (1s) encerra o gancho e mantém perfil no ar
            await runnerTimeout61.Iniciar("ap61-cancel", debug: false);
            await EsperarAsync(() =>
            {
                lock (logsTimeout61) return Task.FromResult(logsTimeout61.Any(l => l.Contains("[pit] ERRO aposPronto excedeu o tempo limite (1s)", StringComparison.Ordinal)));
            }, 15000);
            int[] encerradosTimeout61;
            lock (pidsTimeout61) encerradosTimeout61 = pidsTimeout61.Distinct().ToArray();
            Checar(encerradosTimeout61.Length >= 1, "#61 timeout de aposPronto deve chamar encerrarProcesso no gancho");
            await EsperarAsync(() => Task.FromResult(encerradosTimeout61.All(pid => !So.ProcessoVivo(pid))), 15000);
            Checar(encerradosTimeout61.All(pid => !So.ProcessoVivo(pid)), "#61 processo de aposPronto deve morrer após timeout");
            var stVivo61 = (await runnerTimeout61.Status()).First(s => s.Nome == "ap61-cancel");
            Checar(stVivo61.EmUso && stVivo61.Execucao?.Pronto != null, "#61 timeout de aposPronto não pode derrubar o perfil principal");
            await runnerTimeout61.Parar("ap61-cancel");
            await EsperarAsync(() => Task.FromResult(!runnerTimeout61.EmExecucao().Contains("ap61-cancel")), 10000);

            // 8) Validação de linha única, preservação em Duplicar e Mesclar (MCP)
            var recusouMultilinha61 = false;
            try
            {
                OperacoesPerfil.Validar(new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = "echo oi",
                    ["aposPronto"] = "echo a\necho b",
                });
            }
            catch (ErroRunner) { recusouMultilinha61 = true; }
            Checar(recusouMultilinha61, "#61 OperacoesPerfil.Validar deve recusar aposPronto com quebra de linha");

            var recusouMesclar61 = false;
            try
            {
                OperacoesPerfil.Mesclar("ap61-sem", new System.Text.Json.Nodes.JsonObject { ["aposPronto"] = "echo a\recho b" });
            }
            catch (ErroRunner) { recusouMesclar61 = true; }
            Checar(recusouMesclar61, "#61 Config.Gravar/Mesclar deve recusar aposPronto multilinha");

            OperacoesPerfil.Mesclar("ap61-sem", new System.Text.Json.Nodes.JsonObject { ["aposPronto"] = "echo mesclado" });
            Checar(Config.LerPerfil(Config.Ler(), "ap61-sem").AposPronto == "echo mesclado", "#61 Mesclar deve persistir aposPronto");
            OperacoesPerfil.Duplicar("ap61-sem", "ap61-copia", Config.Versao());
            Checar(Config.LerPerfil(Config.Ler(), "ap61-copia").AposPronto == "echo mesclado", "#61 Duplicar deve preservar aposPronto");

            // 9) CLI pit up --detach com aposPronto emite aviso explícito sem bloquear a subida
            var cliDet61 = await ExecutarCli("up", "ap61-ok", "--detach");
            Checar(cliDet61.Codigo == 0 && cliDet61.Stdout.Contains("[pit] AVISO aposPronto não é executado em --detach", StringComparison.Ordinal),
                $"#61 pit up --detach deve avisar sobre aposPronto sem falhar: code={cliDet61.Codigo} out='{cliDet61.Stdout}' err='{cliDet61.Stderr}'");
            var cliDown61 = await ExecutarCli("down", "ap61-ok");
            Checar(cliDown61.Codigo == 0, $"#61 pit down ap61-ok após --detach falhou: code={cliDown61.Codigo} err='{cliDown61.Stderr}'");

            Console.WriteLine("OK #61 aposPronto por perfil (sucesso 1x/subida, nova subida, falha sem derrubar, cancelamento, timeout, validação e CLI --detach)");
        }
        finally
        {
            await runner61.PararTodos(new[] { "ap61-sem", "ap61-ok", "ap61-falha", "ap61-antes", "ap61-cancel" });
            await runnerTimeout61.PararTodos(new[] { "ap61-cancel" });
        }
    }

    // #111: MonitorConfig (detecção por versão, recarga incremental sem perturbar foco/log, proteção de sujo/diálogo, erro deduplicado + recuperação e F5 manual).
    {
        var cfg111 = new System.Text.Json.Nodes.JsonObject
        {
            ["perfis"] = new System.Text.Json.Nodes.JsonObject
            {
                ["app-a"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = 18111,
                    ["portaShutdown"] = 18036,
                    ["portaDebug"] = 15111,
                    ["vmArgs"] = "-Xmx512m",
                    ["artefatos"] = new System.Text.Json.Nodes.JsonArray(),
                },
                ["app-b"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["tipo"] = "comando",
                    ["comando"] = "echo b",
                    ["shell"] = "auto",
                },
            },
        };
        File.WriteAllText(Config.Arquivo, cfg111.ToJsonString(JsonAux.Indentado) + "\n");

        var monitor = new MonitorConfig();
        var lida0 = Config.Ler();
        var v0 = Config.VersaoDe(lida0)!;
        monitor.RegistrarEstado(lida0, v0);

        // 1) Sem mudança no disco: Periodico, AbrirBandeja e AntesDeFechar retornam Nenhuma.
        foreach (var m in new[] { MotivoRecarga.Periodico, MotivoRecarga.AbrirBandeja, MotivoRecarga.AntesDeFechar })
        {
            var r = monitor.Verificar(m, "app-a", sujo: false, ocupadoOuDialogo: false, logConectado: true);
            Checar(r.Acao == AcaoRecarga.Nenhuma && !r.Notificar, $"#111 sem mudança no disco ({m}) deveria ser Nenhuma");
        }

        // 2) Outro perfil adicionado/editado por fora (OperacoesPerfil.Copiar): só lateral/cabeçalho (sem mexer no editor nem no log).
        OperacoesPerfil.Copiar("app-a", "app-c", Config.Versao(), repo: null, porta: 18121);
        var rOutro = monitor.Verificar(MotivoRecarga.Periodico, "app-a", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rOutro.Acao == AcaoRecarga.Recarregar &&
            rOutro.PerfilSelecionado == "app-a" &&
            !rOutro.SemPerfis &&
            !rOutro.AtualizarEditor &&
            !rOutro.ReconectarLog &&
            !rOutro.Notificar &&
            rOutro.Config?["perfis"]?["app-c"] != null,
            "#111 adicionar outro perfil por fora deve recarregar sem atualizar editor nem reconectar log");

        // 3) Perfil atual editado por fora (OperacoesPerfil.DefinirVmArg): atualiza editor sem reconectar log nem notificar.
        OperacoesPerfil.DefinirVmArg("app-a", "-Dmodo=teste", Config.Versao(), remover: false);
        var rAtual = monitor.Verificar(MotivoRecarga.AbrirBandeja, "app-a", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rAtual.Acao == AcaoRecarga.Recarregar &&
            rAtual.PerfilSelecionado == "app-a" &&
            rAtual.AtualizarEditor &&
            !rAtual.ReconectarLog &&
            !rAtual.Notificar &&
            (rAtual.Config?["perfis"]?["app-a"]?["vmArgs"]?.GetValue<string>() ?? "").Contains("-Dmodo=teste", StringComparison.Ordinal),
            "#111 editar perfil atual por fora deve atualizar editor mantendo log conectado");

        // Alteração global (javaHome) também marca AtualizarEditor == true sem reconectar log.
        Config.AlterarAtual(c => c["javaHome"] = "/opt/jdk-fake");
        var rGlobal = monitor.Verificar(MotivoRecarga.Periodico, "app-a", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rGlobal.Acao == AcaoRecarga.Recarregar && rGlobal.AtualizarEditor && !rGlobal.ReconectarLog && !rGlobal.Notificar,
            "#111 mudança em chave global deve atualizar editor mantendo log conectado");

        // 4) Perfil atual removido por fora -> seleciona próximo com AtualizarEditor + ReconectarLog; todos removidos -> SemPerfis.
        Config.Remover("app-a", Config.Versao());
        var rRemAtual = monitor.Verificar(MotivoRecarga.Periodico, "app-a", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rRemAtual.Acao == AcaoRecarga.Recarregar &&
            !rRemAtual.SemPerfis &&
            rRemAtual.PerfilSelecionado == "app-b" &&
            rRemAtual.AtualizarEditor &&
            rRemAtual.ReconectarLog,
            $"#111 remoção do perfil atual deve trocar para próximo com editor+log (selecionado='{rRemAtual.PerfilSelecionado}')");

        Config.Remover("app-b", Config.Versao());
        Config.Remover("app-c", Config.Versao());
        var rVazio = monitor.Verificar(MotivoRecarga.Periodico, "app-b", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rVazio.Acao == AcaoRecarga.Recarregar && rVazio.SemPerfis && rVazio.PerfilSelecionado == "",
            "#111 remoção de todos os perfis deve retornar SemPerfis=true e PerfilSelecionado vazio");

        // Perfil recriado após vazio -> volta a selecionar com editor + log.
        OperacoesPerfil.Mesclar("app-novo", new System.Text.Json.Nodes.JsonObject { ["tipo"] = "comando", ["comando"] = "echo novo", ["shell"] = "auto" });
        var rVoltou = monitor.Verificar(MotivoRecarga.AbrirBandeja, "", sujo: false, ocupadoOuDialogo: false, logConectado: false);
        Checar(rVoltou.Acao == AcaoRecarga.Recarregar && !rVoltou.SemPerfis && rVoltou.PerfilSelecionado == "app-novo" &&
            rVoltou.AtualizarEditor && rVoltou.ReconectarLog,
            "#111 criação de perfil após estado vazio deve selecionar o novo com editor+log");

        // 5) Edição pendente (sujo == true) + mudança externa: adia sem mudar VersaoConhecida, avisa 1x por versão; limpar sujo recarrega.
        var versaoAntesSujo = monitor.VersaoConhecida;
        OperacoesPerfil.Mesclar("app-novo", new System.Text.Json.Nodes.JsonObject { ["comando"] = "echo externo-1" });
        var rSujo1 = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: true, ocupadoOuDialogo: false, logConectado: true);
        Checar(rSujo1.Acao == AcaoRecarga.AdiadaPorEdicaoLocal &&
            rSujo1.Notificar &&
            rSujo1.ClasseAviso == "busy" &&
            monitor.VersaoConhecida == versaoAntesSujo,
            "#111 primeira verificação com sujo+mudança externa deve adiar, preservar versao e avisar 1x");
        var rSujo2 = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: true, ocupadoOuDialogo: false, logConectado: true);
        Checar(rSujo2.Acao == AcaoRecarga.AdiadaPorEdicaoLocal && !rSujo2.Notificar && monitor.VersaoConhecida == versaoAntesSujo,
            "#111 repetição com a mesma versão externa e sujo deve deduplicar aviso");
        var rSujoFechar = monitor.Verificar(MotivoRecarga.AntesDeFechar, "app-novo", sujo: true, ocupadoOuDialogo: false, logConectado: true);
        Checar(rSujoFechar.Acao == AcaoRecarga.AdiadaPorEdicaoLocal && !rSujoFechar.Notificar,
            "#111 AntesDeFechar com sujo não deve notificar");
        var rLimpo = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rLimpo.Acao == AcaoRecarga.Recarregar && rLimpo.AtualizarEditor &&
            rLimpo.Config?["perfis"]?["app-novo"]?["comando"]?.GetValue<string>() == "echo externo-1",
            "#111 ao limpar sujo, próximo ciclo deve recarregar a mudança externa");

        // 6) Bloqueio por ação/diálogo (ocupadoOuDialogo == true): recarga automática retorna Nenhuma mesmo com disco alterado.
        OperacoesPerfil.Mesclar("app-novo", new System.Text.Json.Nodes.JsonObject { ["comando"] = "echo bloqueado-dialogo" });
        foreach (var m in new[] { MotivoRecarga.Periodico, MotivoRecarga.AbrirBandeja, MotivoRecarga.AntesDeFechar })
        {
            var rBloq = monitor.Verificar(m, "app-novo", sujo: false, ocupadoOuDialogo: true, logConectado: true);
            Checar(rBloq.Acao == AcaoRecarga.Nenhuma && !rBloq.Notificar, $"#111 ocupadoOuDialogo=true ({m}) deve pausar recarga automática");
        }
        var rDesbloq = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rDesbloq.Acao == AcaoRecarga.Recarregar, "#111 após liberar diálogo/ação, recarga automática deve aplicar mudança");

        // 7) perfis.json inválido/corrompido e recuperação: erro deduplicado, silencioso em AntesDeFechar, aviso único ao recuperar.
        var jsonValido111 = File.ReadAllText(Config.Arquivo);
        File.WriteAllText(Config.Arquivo, "{ json quebrado");
        var rErr1 = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rErr1.Acao == AcaoRecarga.ErroLeitura && rErr1.Notificar && rErr1.ClasseAviso == "err",
            "#111 perfis.json quebrado deve retornar ErroLeitura com Notificar=true na primeira vez");
        var rErr2 = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rErr2.Acao == AcaoRecarga.ErroLeitura && !rErr2.Notificar,
            "#111 perfis.json quebrado igual não deve repetir toast de erro");
        var rErrFechar = monitor.Verificar(MotivoRecarga.AntesDeFechar, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rErrFechar.Acao == AcaoRecarga.ErroLeitura && !rErrFechar.Notificar,
            "#111 AntesDeFechar com perfis.json quebrado deve ser silencioso sem lançar");
        var rErrManual = monitor.Verificar(MotivoRecarga.Manual, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rErrManual.Acao == AcaoRecarga.ErroLeitura && rErrManual.Notificar && rErrManual.ClasseAviso == "err",
            "#111 F5 manual em perfis.json quebrado deve retornar ErroLeitura (sem mensagem de sucesso)");

        File.WriteAllText(Config.Arquivo, jsonValido111);
        var rRecup = monitor.Verificar(MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rRecup.Acao == AcaoRecarga.Recarregar && rRecup.RecuperouDeErro && rRecup.Notificar &&
            rRecup.ClasseAviso == "on" && rRecup.Mensagem == "perfis.json recarregado",
            "#111 restaurar JSON válido deve recuperar com RecuperouDeErro=true e aviso on");

        // 8) F5 manual (MotivoRecarga.Manual): recarrega mesmo sem mudança e com sujo=true, com editor+log+notificação.
        var rManual = monitor.Verificar(MotivoRecarga.Manual, "app-novo", sujo: true, ocupadoOuDialogo: false, logConectado: true);
        Checar(rManual.Acao == AcaoRecarga.Recarregar &&
            rManual.AtualizarEditor &&
            rManual.ReconectarLog &&
            rManual.Notificar &&
            rManual.ClasseAviso == "on" &&
            rManual.Mensagem == "recarregado do disco",
            "#111 F5 manual deve forçar recarga completa com mensagem 'recarregado do disco'");

        // 9) Proteção contra corrida pós-await: leitura em Task.Run obsoleta após RegistrarEstado local é descartada.
        OperacoesPerfil.Mesclar("app-novo", new System.Text.Json.Nodes.JsonObject { ["comando"] = "echo leitura-externa" });
        var leituraAntiga = monitor.LerSeNecessario(MotivoRecarga.Periodico);
        OperacoesPerfil.Mesclar("app-novo", new System.Text.Json.Nodes.JsonObject { ["comando"] = "echo salvo-local" });
        var cfgLocal = Config.Ler();
        monitor.RegistrarEstado(cfgLocal, Config.VersaoDe(cfgLocal)!);
        var rObsoleta = monitor.AplicarLeitura(leituraAntiga, MotivoRecarga.Periodico, "app-novo", sujo: false, ocupadoOuDialogo: false, logConectado: true);
        Checar(rObsoleta.Acao == AcaoRecarga.Nenhuma &&
            Config.Ler()["perfis"]!["app-novo"]!["comando"]!.GetValue<string>() == "echo salvo-local",
            "#111 leitura assíncrona obsoleta após gravação local concorrente deve ser descartada");

        Console.WriteLine("OK #111 MonitorConfig: versão, recarga incremental (outro/atual/removido/vazio), proteção sujo/diálogo, erro deduplicado/recuperação, F5 manual e corrida pós-await");
    }

    Pitstop.Integration.DetachTestes.ExecutarAsync(Checar, raiz, dll).GetAwaiter().GetResult();

    Console.WriteLine("INTEGRATION OK");
}
finally
{
    Environment.SetEnvironmentVariable("PIT_RAIZ", raizAnterior);
    try { if (Directory.Exists(raiz)) Directory.Delete(raiz, true); }
    catch (IOException) { }
}
