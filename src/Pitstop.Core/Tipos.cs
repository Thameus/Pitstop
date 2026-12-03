namespace Pitstop;

/// <summary>Tipos de perfil do perfis.json (<c>"tipo": "tomcat"</c> etc.). "war" é um Tomcat com wars prontos; "zip" é um Java com pacote pronto.</summary>
public enum TipoPerfil { Tomcat, War, Java, Zip, Npm, Comando }

/// <summary>Ações que um tipo aceita (as da API <c>/api/p/&lt;perfil&gt;/&lt;ação&gt;</c> e dos botões das telas).</summary>
public static class AcaoPerfil
{
    public const string Start = "start", Debug = "debug", Stop = "stop", Reiniciar = "reiniciar", Build = "build",
        Sync = "sync", Preparar = "preparar", Abrir = "abrir", Terminal = "terminal", Limpar = "limpar";

    /// <summary>Todas as ações da API, na ordem do catálogo (<see cref="CatalogoAcoes"/>: quem aceita, rótulo, textos, anotações).</summary>
    public static IReadOnlyList<string> Todas => CatalogoAcoes.Ids;
}

/// <summary>
/// Tudo o que é específico de um tipo de perfil, num lugar só: nomes, ícone, padrões (portas, script), abas,
/// ações aceitas. Core, App, CLI, MCP e a tela web (<c>GET /api/tipos</c>) leem daqui.
/// </summary>
public sealed record InfoTipo
{
    public required TipoPerfil Tipo { get; init; }
    /// <summary>Valor de <c>"tipo"</c> no perfis.json.</summary>
    public required string Id { get; init; }
    /// <summary>Família que a API de status informa em <c>tipo</c>: tomcat (inclui war), java (inclui zip), npm ou comando.</summary>
    public required string Familia { get; init; }
    /// <summary>Nome no menu "novo perfil".</summary>
    public required string Nome { get; init; }
    /// <summary>Nome curto do cabeçalho do perfil.</summary>
    public required string NomeCurto { get; init; }
    public required string Descricao { get; init; }
    public required string TituloNovo { get; init; }
    /// <summary>Chave do ícone (Icones.cs da janela nativa).</summary>
    public required string Icone { get; init; }
    /// <summary>Abas do perfil, na ordem; "log" sempre primeiro.</summary>
    public required string[] Abas { get; init; }
    /// <summary>Aba aberta logo depois de criar o perfil.</summary>
    public required string AbaInicial { get; init; }
    /// <summary>Ações aceitas além de start/stop/reiniciar/limpar, que valem para todos.</summary>
    public required string[] Acoes { get; init; }
    /// <summary>
    /// Como o runner trata o tipo (subir, parar, build, sync, status). Interno: não vai para o catálogo da tela.
    /// Um tipo novo aponta aqui para a sua <see cref="EstrategiaPerfil"/>; war e zip reaproveitam a do Tomcat e a do Java.
    /// </summary>
    internal EstrategiaPerfil Estrategia { get; init; } = null!;

    /// <summary>HTTP padrão; nulo = o tipo não tem porta padrão.</summary>
    public int? Porta { get; init; }
    public int? PortaDebug { get; init; }
    /// <summary>Porta de shutdown padrão = HTTP − este valor (Tomcat).</summary>
    public int? ShutdownDelta { get; init; }
    public string? Script { get; init; }
    /// <summary>Comando de build de um perfil novo.</summary>
    public string? BuildNovo { get; init; }
    /// <summary>"abrir" só aparece quando o perfil tem url (Comando).</summary>
    public bool AbrirSoComUrl { get; init; }
    /// <summary>Chaves fixas de um perfil novo, além de tipo/porta/script/build (JSON de um objeto).</summary>
    public string NovoExtras { get; init; } = "{}";

    /// <summary>O tipo aceita a ação (<see cref="CatalogoAcoes"/>: as universais e as listadas em <see cref="Acoes"/>).</summary>
    public bool Aceita(string acao) => CatalogoAcoes.Obter(acao)?.Aceita(this) ?? false;
    public bool EhTomcat => Tipo is TipoPerfil.Tomcat or TipoPerfil.War;
    public bool EhJava => Tipo is TipoPerfil.Java or TipoPerfil.Zip;
    /// <summary>War e zip: o pacote já vem pronto (o Build só extrai de novo).</summary>
    public bool PacotePronto => Tipo is TipoPerfil.War or TipoPerfil.Zip;
    public bool TemDebug => Aceita(AcaoPerfil.Debug);
    public bool TemBuild => Aceita(AcaoPerfil.Build);
    public bool TemSync => Aceita(AcaoPerfil.Sync);
    public bool TemTerminal => Aceita(AcaoPerfil.Terminal);
    public bool TemAbrir => Aceita(AcaoPerfil.Abrir);

    /// <summary>HTTP efetivo: o do perfil ou o padrão do tipo (0 = sem porta).</summary>
    public int PortaOu(int? doPerfil) => doPerfil ?? Porta ?? 0;
    public int PortaDebugOu(int? doPerfil) => doPerfil ?? PortaDebug ?? 0;
    public int ShutdownOu(int? doPerfil, int porta) => doPerfil ?? porta - (ShutdownDelta ?? 0);
}

/// <summary>Registro único dos tipos de perfil. Mudar um padrão (porta npm, debug do Java...) é editar uma linha aqui.</summary>
public static class Tipos
{
    public static readonly IReadOnlyList<InfoTipo> Todos =
    [
        new()
        {
            Tipo = TipoPerfil.Tomcat, Estrategia = EstrategiaTomcat.Instancia, Id = "tomcat", Familia = "tomcat", Nome = "Tomcat", NomeCurto = "Tomcat", Icone = "tomcat",
            Descricao = "WARs explodidos dos projetos Maven, com Build e Sync", TituloNovo = "Novo perfil Tomcat",
            Abas = ["log", "artefatos", "servidor"], AbaInicial = "artefatos",
            Acoes = [AcaoPerfil.Debug, AcaoPerfil.Build, AcaoPerfil.Sync, AcaoPerfil.Preparar, AcaoPerfil.Abrir],
            Porta = 8080, PortaDebug = 5005, ShutdownDelta = 75,
            NovoExtras = """{"prepararAoIniciar":true,"syncAutomatico":true,"projetos":[],"artefatos":[]}""",
        },
        new()
        {
            Tipo = TipoPerfil.Java, Estrategia = EstrategiaJava.Instancia, Id = "java", Familia = "java", Nome = "Aplicação Java", NomeCurto = "app Java", Icone = "java",
            Descricao = "classe main de um módulo Maven (desktop, serviço)", TituloNovo = "Nova aplicação Java",
            Abas = ["log", "app"], AbaInicial = "app",
            Acoes = [AcaoPerfil.Debug, AcaoPerfil.Build, AcaoPerfil.Preparar],
            PortaDebug = 5006, NovoExtras = """{"compilarAntes":true}""",
        },
        new()
        {
            Tipo = TipoPerfil.War, Estrategia = EstrategiaTomcat.Instancia, Id = "war", Familia = "tomcat", Nome = "Tomcat (war)", NomeCurto = "Tomcat · WAR pronto", Icone = "war",
            Descricao = "WAR pronto de uma release, sem compilar", TituloNovo = "Novo Tomcat com war pronto",
            Abas = ["log", "wars", "servidor"], AbaInicial = "wars",
            Acoes = [AcaoPerfil.Debug, AcaoPerfil.Build, AcaoPerfil.Preparar, AcaoPerfil.Abrir],
            Porta = 8080, PortaDebug = 5005, ShutdownDelta = 75, NovoExtras = """{"artefatos":[]}""",
        },
        new()
        {
            Tipo = TipoPerfil.Zip, Estrategia = EstrategiaJava.Instancia, Id = "zip", Familia = "java", Nome = "Pacote Java", NomeCurto = "pacote Java", Icone = "zip",
            Descricao = ".zip ou .jar pronto, java -jar", TituloNovo = "Novo pacote Java",
            Abas = ["log", "zip"], AbaInicial = "zip",
            Acoes = [AcaoPerfil.Debug, AcaoPerfil.Build, AcaoPerfil.Preparar],
            PortaDebug = 5006,
        },
        new()
        {
            Tipo = TipoPerfil.Npm, Estrategia = EstrategiaNpm.Instancia, Id = "npm", Familia = "npm", Nome = "npm", NomeCurto = "npm", Icone = "npm",
            Descricao = "script do package.json (dev server)", TituloNovo = "Novo perfil npm",
            Abas = ["log", "npm"], AbaInicial = "npm",
            Acoes = [AcaoPerfil.Build, AcaoPerfil.Preparar, AcaoPerfil.Abrir],
            Porta = 4200, Script = "start", BuildNovo = "npm run build",
        },
        new()
        {
            Tipo = TipoPerfil.Comando, Estrategia = EstrategiaComando.Instancia, Id = "comando", Familia = "comando", Nome = "Comando", NomeCurto = "Comando", Icone = "terminal",
            Descricao = "comando ou processo local genérico", TituloNovo = "Novo perfil Comando",
            Abas = ["log", "comando"], AbaInicial = "comando",
            Acoes = [AcaoPerfil.Abrir, AcaoPerfil.Terminal], AbrirSoComUrl = true, NovoExtras = """{"shell":"auto"}""",
        },
    ];

    static readonly Dictionary<string, InfoTipo> PorId = Todos.ToDictionary(t => t.Id, StringComparer.Ordinal);

    public static string Validos => string.Join(", ", Todos.Select(t => t.Id));

    static readonly Dictionary<TipoPerfil, InfoTipo> PorTipo = Todos.ToDictionary(t => t.Tipo);

    public static InfoTipo De(TipoPerfil tipo) => PorTipo[tipo];

    public static string Id(this TipoPerfil tipo) => PorTipo[tipo].Id;

    public static InfoTipo Info(this TipoPerfil tipo) => PorTipo[tipo];

    /// <summary>Tipo pelo id do perfis.json; ausente/vazio = Tomcat (perfis antigos não têm "tipo"); desconhecido = erro claro.</summary>
    public static TipoPerfil Ler(string? id, string? perfil = null)
    {
        if (string.IsNullOrEmpty(id)) return TipoPerfil.Tomcat;
        if (PorId.TryGetValue(id, out var info)) return info.Tipo;
        throw new ErroRunner((perfil != null ? "perfil " + perfil + ": " : "") + "tipo de perfil desconhecido: \"" + id + "\" (válidos: " + Validos + ")");
    }

    /// <summary>Tipo do perfil no perfis.json (<c>"tipo"</c>).</summary>
    public static TipoPerfil De(System.Text.Json.Nodes.JsonObject? perfil, string? nome = null) => Ler(JsonAux.Txt(perfil, "tipo"), nome);

    /// <summary>
    /// Perfil novo do tipo: "tipo" (o Tomcat novo não grava, como sempre), script, portas livres (a partir do padrão do
    /// tipo, via <paramref name="portaLivre"/>(chave, inicio)), build e as chaves fixas do tipo.
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject NovoPerfil(TipoPerfil tipo, Func<string, int, int> portaLivre)
    {
        var i = tipo.Info();
        var p = new System.Text.Json.Nodes.JsonObject();
        if (tipo != TipoPerfil.Tomcat) p["tipo"] = i.Id;
        if (i.Script != null) p["script"] = i.Script;
        if (i.Porta is int porta) p["porta"] = portaLivre("porta", porta);
        if (i.PortaDebug is int debug) p["portaDebug"] = portaLivre("portaDebug", debug);
        if (i.BuildNovo != null) p["build"] = i.BuildNovo;
        foreach (var (k, v) in (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(i.NovoExtras)!)
            p[k] = v?.DeepClone();
        return p;
    }

    /// <summary>Catálogo para a tela web (<c>GET /api/tipos</c>).</summary>
    public static object Catalogo() => new
    {
        tipos = Todos.Select(t => new
        {
            id = t.Id, nome = t.Nome, nomeCurto = t.NomeCurto, descricao = t.Descricao, tituloNovo = t.TituloNovo,
            abas = t.Abas, abaInicial = t.AbaInicial, acoes = t.Acoes, abrirSoComUrl = t.AbrirSoComUrl,
            pacotePronto = t.PacotePronto, porta = t.Porta, portaDebug = t.PortaDebug, shutdownDelta = t.ShutdownDelta,
            script = t.Script, buildNovo = t.BuildNovo, novo = System.Text.Json.Nodes.JsonNode.Parse(t.NovoExtras),
        }),
        padrao = TipoPerfil.Tomcat.Id(),
    };
}

/// <summary>Ferramentas externas que o Pitstop procura numa pasta (JDK, Tomcat, Maven, Node): um só critério de "pasta válida".</summary>
public enum Ferramenta { Java, Tomcat, Maven, Node }

public static class Ferramentas
{
    /// <summary>Caminhos relativos (sem barra final) que provam que a pasta é da ferramenta.</summary>
    static string[] Candidatos(Ferramenta f) => f switch
    {
        Ferramenta.Java => [Path.Combine("bin", So.Exe("java"))],
        Ferramenta.Tomcat => [Path.Combine("bin", So.Catalina)],
        Ferramenta.Maven => [Path.Combine("bin", So.Lancador("mvn"))],
        // a raiz da distribuição (Windows) ou a pasta bin (Linux/macOS)
        _ => [So.Exe("node"), Path.Combine("bin", So.Exe("node"))],
    };

    /// <summary>Arquivo esperado, como a tela mostra ("bin/java.exe", "node.exe").</summary>
    public static string Esperado(Ferramenta f) => f switch
    {
        Ferramenta.Java => "bin/" + So.Exe("java"),
        Ferramenta.Tomcat => "bin/" + So.Catalina,
        Ferramenta.Maven => "bin/" + So.Lancador("mvn"),
        _ => So.Exe("node"),
    };

    public static bool Valida(Ferramenta f, string? pasta) =>
        !string.IsNullOrWhiteSpace(pasta) && Candidatos(f).Any(c => File.Exists(Path.Combine(pasta, c)));

    /// <summary>Caminho do executável principal dentro da pasta, ou nulo se a pasta não for da ferramenta.</summary>
    public static string? Caminho(Ferramenta f, string? pasta) =>
        string.IsNullOrWhiteSpace(pasta) ? null : Candidatos(f).Select(c => Path.Combine(pasta, c)).FirstOrDefault(File.Exists);

    /// <summary>Erro padrão de pasta inválida ("não achei bin/java.exe em X"), ou nulo se estiver tudo certo.</summary>
    public static string? Erro(Ferramenta f, string? pasta) => Valida(f, pasta) ? null : "não achei " + Esperado(f) + " em " + pasta;
}
