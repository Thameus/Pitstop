using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

public sealed record Publicado(string Contexto, string DocBase, string Modo = "convencional");

/// <summary>
/// Mesmo mecanismo da Run Configuration Tomcat do IntelliJ: um CATALINA_BASE por perfil, um XML de contexto
/// por artefato apontando o docBase para a pasta explodida em target/, e catalina run (.bat no Windows, .sh no Linux).
/// </summary>
public static class Tomcat
{
    static readonly HttpClient ClientePronto = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
    }) { Timeout = TimeSpan.FromSeconds(2) };

    /// <summary>Lê o arquivo de log mais recente da base do perfil (catalina*.log ou pit-detach*.log), sem acessar caminhos configuráveis pelo usuário.</summary>
    public static IEnumerable<string> LerUltimoLog(Perfil p, int maxLinhas = 1500)
    {
        var dir = Path.Combine(p.Base, "logs");
        if (!Directory.Exists(dir)) return [];
        var arq = Directory.GetFiles(dir, "catalina*.log")
            .Concat(Directory.GetFiles(dir, "pit-detach*.log"))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ThenByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .FirstOrDefault();
        return Diag.LerFim(arq, maxLinhas);
    }

    /// <summary>Pasta explodida mais recente em &lt;repo&gt;\&lt;modulo&gt;\target (ou docBase fixo) que tenha WEB-INF.</summary>
    public static string? ResolverDocBase(Artefato a)
    {
        if (!string.IsNullOrEmpty(a.DocBase))
            return Directory.Exists(a.DocBase) && Directory.Exists(Path.Combine(a.DocBase, "WEB-INF")) ? a.DocBase : null;
        // perfil "war": a extração do war, se já feita (quem extrai é a subida ou o Build)
        if (a.War != null) return Pacote.Extraido(a.Extracao) ? a.Extracao : null;
        var alvo = Path.Combine(a.Repo, a.Modulo, "target");
        if (!Directory.Exists(alvo)) return null;
        string? melhor = null;
        var data = DateTime.MinValue;
        foreach (var dir in Directory.EnumerateDirectories(alvo))
        {
            var webinf = Path.Combine(dir, "WEB-INF");
            if (!Directory.Exists(webinf)) continue;
            var t = Directory.GetLastWriteTimeUtc(webinf);
            if (melhor == null || t > data) { melhor = dir; data = t; }
        }
        return melhor;
    }

    /// <summary>Healthcheck sempre na mesma porta HTTP do Tomcat e apenas em loopback.</summary>
    public static Uri? ValidarProntoUrl(Perfil p)
    {
        if (string.IsNullOrWhiteSpace(p.ProntoUrl)) return null;
        if (!Uri.TryCreate(p.ProntoUrl, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttp ||
            (url.Host != "localhost" && url.Host != "127.0.0.1") ||
            url.Port != p.Porta || url.UserInfo != "")
            throw new ErroRunner("URL de prontidão deve ser HTTP no localhost e na porta " + p.Porta);
        return url;
    }

    /// <summary>
    /// Aguarda a URL de prontidão de um Tomcat iniciado pelo terminal. Não há timeout geral: a espera termina
    /// somente quando a aplicação responde, o processo sai ou o chamador cancela (por exemplo, Ctrl+C).
    /// </summary>
    public static async Task<long?> AguardarPronto(Process processo, Uri url, CancellationToken cancelamento)
    {
        using var cancelar = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        void ProcessoSaiu(object? _, EventArgs __) => cancelar.Cancel();
        processo.EnableRaisingEvents = true;
        processo.Exited += ProcessoSaiu;
        var inicio = Agora.Ms;
        try
        {
            while (!cancelar.IsCancellationRequested && !processo.HasExited)
            {
                try
                {
                    using var resposta = await ClientePronto.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancelar.Token).ConfigureAwait(false);
                    if ((int)resposta.StatusCode is >= 200 and < 400)
                        return Agora.Ms - inicio;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { /* ainda não responde: tenta de novo em 500 ms */ }

                try { await Task.Delay(500, cancelar.Token).ConfigureAwait(false); }
                catch (TaskCanceledException) { /* cancelado durante a espera: o laço acima termina */ }
            }
            return null;
        }
        finally { processo.Exited -= ProcessoSaiu; }
    }

    static string NomeArquivoContexto(string ctx)
    {
        var c = ctx.Trim('/');
        return (c == "" ? "ROOT" : c.Replace('/', '#')) + ".xml";
    }

    /// <summary>Copia a árvore sem sobrescrever o que já existe (o app pode gravar nos próprios .properties). Devolve quantos copiou.</summary>
    internal static int CopiarSemSobrescrever(string de, string para, string[]? ignorar = null)
    {
        Directory.CreateDirectory(para);
        var n = 0;
        foreach (var d in new DirectoryInfo(de).EnumerateFileSystemInfos())
        {
            if (ignorar != null && ignorar.Contains(d.Name)) continue;
            var alvo = Path.Combine(para, d.Name);
            if (d is DirectoryInfo) n += CopiarSemSobrescrever(d.FullName, alvo);
            else if (!File.Exists(alvo)) { File.Copy(d.FullName, alvo); n++; }
        }
        return n;
    }

    sealed record ContextoPreparado(string Arquivo, string Xml, Publicado Publicado);
    sealed record BaseValidada(string Origem, string ServerXml, List<ContextoPreparado> Contextos);

    /// <summary>
    /// Valida os pré-requisitos do perfil Tomcat antes de criar ou alterar qualquer arquivo em <see cref="Perfil.Base"/>
    /// ou lançar processos/builds: Tomcat, JDK, contextos duplicados, pasta de conf, server.xml e (quando
    /// <paramref name="exigirDocBase"/>) docBase/WEB-INF de todos os artefatos ativos.
    /// </summary>
    public static void ValidarPreRequisitos(Perfil p, bool exigirDocBase = true) =>
        ValidarEPrepararEmMemoria(p, exigirDocBase);

    static BaseValidada ValidarEPrepararEmMemoria(Perfil p, bool exigirDocBase)
    {
        if (p.Home == null) throw new ErroRunner("perfil " + p.Nome + ": informe a pasta do Tomcat (aba Servidor)");
        if (!Ferramentas.Valida(Ferramenta.Tomcat, p.Home))
            throw new ErroRunner("Tomcat não encontrado em " + p.Home + " (falta " + Ferramentas.Esperado(Ferramenta.Tomcat) + ")");
        if (string.IsNullOrEmpty(p.JavaHome)) throw new ErroRunner("perfil " + p.Nome + ": informe o JDK (aba Servidor)");
        if (!Ferramentas.Valida(Ferramenta.Java, p.JavaHome))
            throw new ErroRunner("perfil " + p.Nome + ": " + So.Exe("java") + " não encontrado em " + Path.Combine(p.JavaHome, "bin"));
        var repetido = p.Artefatos.Select(a => NomeArquivoContexto(a.Contexto))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (repetido != null)
            throw new ErroRunner("dois artefatos ativos usam o mesmo contexto Tomcat: " + repetido.Key);

        var origem = p.ConfOrigem;
        if (string.IsNullOrWhiteSpace(origem) || !Directory.Exists(origem))
            throw new ErroRunner("perfil " + p.Nome + ": pasta de conf não existe: " + (origem ?? "(não informada)"));

        var arqOrigem = Path.Combine(origem, "server.xml");
        if (!File.Exists(arqOrigem))
            throw new ErroRunner("perfil " + p.Nome + ": server.xml não encontrado em " + origem);

        string xml;
        try { xml = File.ReadAllText(arqOrigem); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ErroRunner("perfil " + p.Nome + ": não foi possível ler server.xml em " + arqOrigem + ": " + ex.Message);
        }

        // server.xml sempre regenerado a partir da origem: portas do perfil; AJP só se o perfil pedir.
        // Regex (não XDocument) de propósito: preserva comentários e formatação do arquivo original.
        // Regex que não casa = erro: gravar assim mesmo subiria o Tomcat nas portas da origem, não nas do perfil.
        var reServer = new Regex("(<Server\\s+port=\")-?\\d+(\")");
        var reHttp = new Regex("(<Connector\\s+port=\")\\d+(\"\\s+protocol=\"HTTP/1\\.1\"[^>]*/>)");
        if (!reServer.IsMatch(xml))
            throw new ErroRunner("server.xml sem <Server port=\"...\"> (port como primeiro atributo): " + arqOrigem);
        xml = reServer.Replace(xml, m => m.Groups[1].Value + p.PortaShutdown + m.Groups[2].Value, 1);
        xml = Regex.Replace(xml, "<Connector[^>]*protocol=\"AJP/1\\.3\"[^>]*/>", "");
        if (!reHttp.IsMatch(xml))
            throw new ErroRunner("server.xml sem <Connector port=\"...\" protocol=\"HTTP/1.1\" ... /> (port e protocol nessa ordem, fechado com />): " + arqOrigem);
        xml = reHttp.Replace(xml, m =>
        {
            var ajp = p.PortaAjp is int a
                ? "\n    <Connector port=\"" + a + "\" protocol=\"AJP/1.3\" address=\"127.0.0.1\" redirectPort=\"8443\" />"
                : "";
            return m.Groups[1].Value + p.Porta + m.Groups[2].Value + ajp;
        }, 1);

        var contextos = new List<ContextoPreparado>();
        if (exigirDocBase)
        {
            foreach (var a in p.Artefatos)
            {
                string docBase;
                if (!string.IsNullOrEmpty(a.DocBase))
                {
                    if (!Directory.Exists(a.DocBase))
                        throw new ErroRunner("docBase configurado para " + a.Contexto + " não existe: " + a.DocBase);
                    if (!Directory.Exists(Path.Combine(a.DocBase, "WEB-INF")))
                        throw new ErroRunner("docBase configurado para " + a.Contexto + " não tem WEB-INF: " + a.DocBase + " (rode o build)");
                    docBase = a.DocBase;
                }
                else
                {
                    docBase = ResolverDocBase(a) ?? throw new ErroRunner(a.War != null
                        ? "war de " + a.Contexto + " ainda não extraído: " + a.War + " (Iniciar ou Build extraem)"
                        : "pasta explodida não encontrada para " + a.Contexto + " (rode o build)");
                }
                var xmlCtx = TomcatDireto.XmlContexto(a.Contexto, docBase, p.ReloadAutomatico);
                var modo = "convencional";
                var publicado = docBase;
                if (p.PublicacaoDireta && !p.EhWar)
                {
                    if (TomcatDireto.Tentar(p, a, docBase, out var direto, out var web, out var motivo))
                    {
                        xmlCtx = direto;
                        publicado = web;
                        modo = "direto (Resources)";
                    }
                    else modo = "convencional (fallback: " + motivo + ")";
                }
                contextos.Add(new ContextoPreparado(NomeArquivoContexto(a.Contexto), xmlCtx, new Publicado(a.Contexto, publicado, modo)));
            }
        }
        return new BaseValidada(origem, xml, contextos);
    }

    /// <summary>Cria/atualiza o CATALINA_BASE do perfil e grava os contextos. Devolve o que foi publicado.</summary>
    public static List<Publicado> PrepararBase(Perfil p)
    {
        // Valida todos os pré-requisitos e monta server.xml + contextos em memória antes de tocar em p.Base.
        var validada = ValidarEPrepararEmMemoria(p, exigirDocBase: true);
        foreach (var d in new[] { "conf", "logs", "temp", "work", "webapps" })
            Directory.CreateDirectory(Path.Combine(p.Base, d));
        CopiarSemSobrescrever(validada.Origem, Path.Combine(p.Base, "conf"), ["Catalina", "server.xml"]);
        File.WriteAllText(Path.Combine(p.Base, "conf", "server.xml"), validada.ServerXml);

        var ctxDir = Path.Combine(p.Base, "conf", "Catalina", "localhost");
        Directory.CreateDirectory(ctxDir);
        foreach (var f in Directory.EnumerateFiles(ctxDir, "*.xml")) File.Delete(f);
        foreach (var ctx in validada.Contextos)
            File.WriteAllText(Path.Combine(ctxDir, ctx.Arquivo), ctx.Xml);
        return validada.Contextos.Select(c => c.Publicado).ToList();
    }

    static ProcessStartInfo CriarPsiCatalina(Perfil p, string args, bool debug, bool redirecionar)
    {
        var script = Path.Combine(p.Home!, "bin", So.Catalina);
        So.GarantirExecutavel(script);
        // console do Tomcat sai em UTF-8 (logging.properties)
        var psi = So.Linha("\"" + script + "\" " + args, p.Base, redirecionar, Encoding.UTF8);
        var env = psi.Environment;
        env["CATALINA_HOME"] = p.Home;
        env["CATALINA_BASE"] = p.Base;
        env["JAVA_HOME"] = p.JavaHome;
        env["CATALINA_OPTS"] = string.Join(" ", new[] { p.VmArgs }.Concat(OpcoesJmx(p))).Trim();
        env["TITLE"] = "pit-" + p.Nome;
        env.Remove("JRE_HOME");
        if (debug)
        {
            env["JPDA_ADDRESS"] = "localhost:" + p.PortaDebug;
            env["JPDA_TRANSPORT"] = "dt_socket";
            env["JPDA_SUSPEND"] = "n";
        }
        return psi;
    }

    /// <summary>catalina &lt;args&gt; pelo shell, com CATALINA_HOME/BASE, JAVA_HOME e CATALINA_OPTS do perfil.</summary>
    public static Process Catalina(Perfil p, string args, bool debug, bool redirecionar) =>
        Proc.Disparar(CriarPsiCatalina(p, args, debug, redirecionar));

    /// <summary>Versão desacoplada de <see cref="Catalina"/> usada por <c>pit up --detach</c>.</summary>
    public static ProcessoDesacoplado CatalinaDesacoplado(Perfil p, string args, bool debug, string? arquivoLog = null) =>
        Proc.DispararDesacoplado(CriarPsiCatalina(p, args, debug, redirecionar: false), arquivoLog);

    /// <summary>JMX como o IntelliJ liga para conversar com o Tomcat; só localhost e sem senha.</summary>
    static IEnumerable<string> OpcoesJmx(Perfil p)
    {
        if (p.PortaJmx is not int j) return [];
        return
        [
            "-Dcom.sun.management.jmxremote",
            "-Dcom.sun.management.jmxremote.port=" + j,
            "-Dcom.sun.management.jmxremote.rmi.port=" + j,
            "-Dcom.sun.management.jmxremote.host=127.0.0.1",
            "-Dcom.sun.management.jmxremote.authenticate=false",
            "-Dcom.sun.management.jmxremote.ssl=false",
            "-Djava.rmi.server.hostname=127.0.0.1",
        ];
    }

    /// <summary>Tomcats irmãos do TOMCAT_HOME (as outras pastas com bin/catalina na mesma pasta-mãe).</summary>
    public static List<string> Instalados()
    {
        var home = JsonAux.Txt(Config.Ler(), "tomcatHome");
        if (home == null) return [];
        var raiz = Path.GetDirectoryName(Path.GetFullPath(home));
        if (raiz == null || !Directory.Exists(raiz)) return [];
        return Directory.EnumerateDirectories(raiz)
            .Where(d => Ferramentas.Valida(Ferramenta.Tomcat, d))
            .ToList();
    }
}
