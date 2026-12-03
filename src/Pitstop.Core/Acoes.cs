namespace Pitstop;

/// <summary>
/// Quando um botão aparece ou fica habilitado, conforme o estado do perfil (<see cref="EstadoVisual"/>). A tela web lê os
/// nomes em <c>GET /api/capacidades</c> (camelCase: sempre, livre, ocupado, reiniciavel, rodando, semBuild).
/// </summary>
public enum Quando
{
    Sempre,
    /// <summary>Nada rodando nem em build.</summary>
    Livre,
    /// <summary>Rodando ou em build (o contrário de <see cref="Livre"/>).</summary>
    Ocupado,
    /// <summary>Rodando e não está reiniciando.</summary>
    Reiniciavel,
    Rodando,
    SemBuild,
}

/// <summary>Texto do resultado de uma ação para os tipos que <paramref name="Tipos"/> aceita; vale a primeira regra que casar.</summary>
public sealed record RegraResultado(Func<InfoTipo, bool> Tipos, string Texto);

/// <summary>
/// Uma ação de perfil (as de <c>POST /api/p/&lt;perfil&gt;/&lt;ação&gt;</c>): quem aceita, rótulo, texto do resultado e
/// se mexe em algo ou é destrutiva. Ação nova = uma entrada em <see cref="CatalogoAcoes.Todas"/>.
/// </summary>
public sealed record InfoAcao
{
    public required string Id { get; init; }
    /// <summary>Nome do botão ("Iniciar", "Abrir no navegador").</summary>
    public required string Rotulo { get; init; }
    /// <summary>Como a ação aparece no aviso ("iniciar…", "iniciar: ok").</summary>
    public required string Verbo { get; init; }
    /// <summary>Todo tipo de perfil aceita; senão só os tipos que listam a ação em <see cref="InfoTipo.Acoes"/>.</summary>
    public bool Universal { get; init; }
    /// <summary>Muda algo (processo, arquivos, log). O MCP só marca <c>readOnlyHint</c> numa ferramenta sem ação mutável.</summary>
    public bool Mutavel { get; init; } = true;
    /// <summary>Interrompe um processo ou apaga dados; o MCP pede confirmação.</summary>
    public bool Destrutiva { get; init; }
    /// <summary>Tem botão no cabeçalho do perfil (tela web e janela nativa).</summary>
    public bool Botao { get; init; }
    /// <summary>Botões do mesmo grupo ficam juntos (menu da bandeja: separador entre grupos).</summary>
    public int Grupo { get; init; }
    public Quando Mostrar { get; init; } = Quando.Sempre;
    public Quando Habilitar { get; init; } = Quando.Sempre;
    /// <summary>A tela grava o perfil antes de pedir a ação.</summary>
    public bool SalvaAntes { get; init; } = true;
    /// <summary>Depois da ação a tela mostra a aba Log.</summary>
    public bool AbreLog { get; init; }
    /// <summary>Vale mesmo com o runner encerrando (os outros pedidos são recusados).</summary>
    public bool DuranteSaida { get; init; }
    /// <summary>Aviso de sucesso quando nenhuma regra casa; <c>{copiados}</c> vira o número de arquivos copiados. Padrão: "verbo: ok".</summary>
    public string? Resultado { get; init; }
    public IReadOnlyList<RegraResultado> Resultados { get; init; } = [];

    public bool Aceita(InfoTipo tipo) => Universal || tipo.Acoes.Contains(Id);

    /// <summary>Aviso de sucesso da ação neste tipo (a tela web e a janela nativa mostram o mesmo texto).</summary>
    public string Mensagem(InfoTipo tipo, int? copiados = null)
    {
        var texto = Resultados.FirstOrDefault(r => r.Tipos(tipo))?.Texto ?? Resultado ?? Verbo + ": ok";
        return texto.Replace("{copiados}", (copiados ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Catálogo único das ações de perfil, no mesmo papel de <see cref="Tipos"/>. A rota HTTP, o runner, o MCP (enum, allowlist e
/// anotações), a tela web (<c>GET /api/capacidades</c>), a janela nativa e a bandeja leem daqui.
/// </summary>
public static class CatalogoAcoes
{
    const string AcompanheNoLog = " — acompanhe no log";

    public static readonly IReadOnlyList<InfoAcao> Todas =
    [
        new()
        {
            Id = AcaoPerfil.Start, Rotulo = "Iniciar", Verbo = "iniciar", Universal = true, Botao = true, Mostrar = Quando.Livre, AbreLog = true,
            Resultados =
            [
                new(t => t.PacotePronto, "subindo — extrai o pacote se preciso (acompanhe no log)"),
                new(t => t.Tipo == TipoPerfil.Java, "pedido: compila o que mudou e sobe" + AcompanheNoLog),
                new(t => t.Tipo == TipoPerfil.Npm, "npm subindo — fica no ar quando compilar (acompanhe no log)"),
                new(t => t.Tipo == TipoPerfil.Comando, "comando iniciado" + AcompanheNoLog),
            ],
        },
        new()
        {
            Id = AcaoPerfil.Debug, Rotulo = "Depurar", Verbo = "depurar", Botao = true, Mostrar = Quando.Livre, AbreLog = true,
            Resultados =
            [
                new(t => t.PacotePronto, "subindo — extrai o pacote se preciso (acompanhe no log)"),
                new(t => t.Tipo == TipoPerfil.Java, "pedido: compila o que mudou e sobe" + AcompanheNoLog),
            ],
        },
        new()
        {
            Id = AcaoPerfil.Stop, Rotulo = "Parar", Verbo = "parar", Universal = true, Destrutiva = true, Botao = true, Mostrar = Quando.Ocupado,
            SalvaAntes = false, DuranteSaida = true,
        },
        new()
        {
            Id = AcaoPerfil.Reiniciar, Rotulo = "Reiniciar", Verbo = "reiniciar", Universal = true, Destrutiva = true, Botao = true,
            Mostrar = Quando.Reiniciavel, AbreLog = true, Resultado = "reiniciando — para e sobe no mesmo modo (acompanhe no log)",
        },
        new()
        {
            Id = AcaoPerfil.Build, Rotulo = "Build", Verbo = "build", Botao = true, Grupo = 1, Habilitar = Quando.Livre, AbreLog = true,
            Resultado = "build iniciado" + AcompanheNoLog,
            Resultados = [new(t => t.PacotePronto, "extraindo o pacote de novo" + AcompanheNoLog)],
        },
        new()
        {
            Id = AcaoPerfil.Sync, Rotulo = "Sync", Verbo = "sync", Botao = true, Grupo = 1, Habilitar = Quando.SemBuild,
            Resultado = "{copiados} arquivo(s) copiado(s)",
        },
        // Botao = false: nunca teve botão no cabeçalho; vale na API e no MCP. Para ganhar botão, mude Botao (e, na web, ponha o botão no HTML)
        new() { Id = AcaoPerfil.Preparar, Rotulo = "Preparar", Verbo = "preparar" },
        new()
        {
            Id = AcaoPerfil.Abrir, Rotulo = "Abrir no navegador", Verbo = "abrir", Mutavel = false, Botao = true, Grupo = 1,
            Habilitar = Quando.Rodando, SalvaAntes = false,
        },
        new() { Id = AcaoPerfil.Terminal, Rotulo = "Abrir terminal", Verbo = "abrir terminal", Botao = true, Grupo = 1 },
        // o botão Limpar fica no painel do log, não no cabeçalho
        new() { Id = AcaoPerfil.Limpar, Rotulo = "Limpar", Verbo = "limpar", Universal = true, Destrutiva = true, SalvaAntes = false, DuranteSaida = true },
    ];

    static readonly Dictionary<string, InfoAcao> PorId = Todas.ToDictionary(a => a.Id, StringComparer.Ordinal);

    /// <summary>Ids na ordem do catálogo (a mesma do enum do MCP).</summary>
    public static IReadOnlyList<string> Ids { get; } = Todas.Select(a => a.Id).ToArray();

    public static InfoAcao? Obter(string? id) => id != null && PorId.TryGetValue(id, out var a) ? a : null;

    /// <summary>Alguma ação mexe em algo / é destrutiva: o que a ferramenta <c>pitstop_action</c> do MCP anuncia.</summary>
    public static bool AlgumaMutavel => Todas.Any(a => a.Mutavel);
    public static bool AlgumaDestrutiva => Todas.Any(a => a.Destrutiva);

    /// <summary>Texto "a, b, c ou d" das ações (descrição da ferramenta do MCP).</summary>
    public static string Lista() => string.Join(", ", Ids.Take(Ids.Count - 1)) + " ou " + Ids[^1];

    static string Camel(Quando q) => char.ToLowerInvariant(q.ToString()[0]) + q.ToString()[1..];

    /// <summary>Catálogo para a tela web (<c>GET /api/capacidades</c>): as ações com os tipos que aceitam, mais a regra de nome de perfil.</summary>
    public static object Capacidades() => new
    {
        acoes = Todas.Select(a => new
        {
            id = a.Id, rotulo = a.Rotulo, verbo = a.Verbo, tipos = Tipos.Todos.Where(a.Aceita).Select(t => t.Id).ToArray(),
            mutavel = a.Mutavel, destrutiva = a.Destrutiva, botao = a.Botao, grupo = a.Grupo,
            mostrar = Camel(a.Mostrar), habilitar = Camel(a.Habilitar), salvaAntes = a.SalvaAntes, abreLog = a.AbreLog,
            resultado = a.Resultado ?? a.Verbo + ": ok",
            resultados = a.Resultados.Select(r => new { tipos = Tipos.Todos.Where(r.Tipos).Select(t => t.Id).ToArray(), texto = r.Texto }).ToArray(),
        }),
        nome = new { max = NomePerfil.Max, padrao = NomePerfil.Padrao, reservado = NomePerfil.Reservado, mensagem = NomePerfil.Mensagem },
    };
}

/// <summary>
/// Regra do nome de perfil que a tela web aplica enquanto o usuário digita (<c>GET /api/capacidades</c>). A decisão final é
/// sempre <see cref="Config.NomeValido"/>; os padrões abaixo são os mesmos dela, em sintaxe que o .NET e o JS (flag u) entendem.
/// </summary>
public static class NomePerfil
{
    public const int Max = 64;
    /// <summary>Letras, marcas, dígitos e conectores (o \w do .NET) mais ponto e hífen, sem ponto no início nem no fim.</summary>
    public const string Padrao = @"^(?!\.)[\p{L}\p{Mn}\p{Nd}\p{Pc}.-]+(?<!\.)$";
    /// <summary>Nomes de dispositivo do Windows (sem diferenciar maiúsculas).</summary>
    public const string Reservado = @"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\..*)?$";
    public const string Mensagem = "Use até 64 letras/números e - . _; não comece/termine com ponto";
}
