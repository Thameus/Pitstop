using System.Text.Json.Nodes;

namespace Pitstop;

public sealed record ResultadoCopiaPerfil(string Versao, int? Porta, string Base, string? Repo);

public sealed record ResultadoVmArg(string Versao, string VmArgs, bool Alterado);

/// <summary>
/// Operações sobre os perfis do perfis.json: a janela, a tela web, o MCP e a CLI chamam estas e nenhuma monta o JSON
/// nem lê a versão do arquivo por conta própria. Salvar, criar, duplicar, copiar e alterar vmArgs conferem a versão que
/// a superfície leu (<see cref="Config.Alterar"/>): arquivo mudado por fora = recusa; qualquer erro deixa o arquivo como
/// estava (a gravação é atômica e só acontece depois de tudo validado). Renomear e remover continuam em <see cref="Runner"/>
/// (mexem também em pastas e logs).
/// </summary>
public static class OperacoesPerfil
{
    static readonly string[] ChavesPorta = ["porta", "portaDebug", "portaShutdown", "portaJmx", "portaAjp"];

    // ---------------------------------------------------------------- validar

    /// <summary>
    /// Regras de um perfil que a superfície confere antes de salvar (campos obrigatórios por tipo, portas, contexto
    /// duplicado). O que depende do disco ou do resto do arquivo (pasta do comando, tipo, nome) a gravação confere.
    /// </summary>
    public static void Validar(JsonObject p)
    {
        if (JsonAux.Num(p, "autoPararAposSeg") is int autoParar && autoParar <= 0)
            throw new ErroRunner("auto-parada precisa ser maior que zero");
        if (JsonAux.Txt(p, "antesDeSubir") is { } antesDeSubir &&
            (antesDeSubir.Contains('\r') || antesDeSubir.Contains('\n')))
            throw new ErroRunner("antesDeSubir deve ser um comando de linha única (para vários passos, chame um script)");
        if (JsonAux.Txt(p, "aposPronto") is { } aposPronto && (aposPronto.Contains('\r') || aposPronto.Contains('\n')))
            throw new ErroRunner("aposPronto deve ser um comando de linha única (para vários passos, chame um script)");
        var tipo = Tipos.De(p);
        switch (tipo)
        {
            case TipoPerfil.Java:
                if (JsonAux.Txt(p, "mainClass") == null) throw new ErroRunner("informe a classe main");
                if (JsonAux.Txt(p, "modulo") == null) throw new ErroRunner("informe o módulo Maven da aplicação");
                return;
            case TipoPerfil.Npm:
                if (JsonAux.Txt(p, "pasta") == null) throw new ErroRunner("informe a pasta do package.json");
                if (JsonAux.Txt(p, "script") == null) throw new ErroRunner("informe o script do package.json");
                return;
            case TipoPerfil.Zip:
                if (JsonAux.Txt(p, "pacote") == null) throw new ErroRunner("informe o pacote (.zip ou .jar)");
                return;
            case TipoPerfil.Comando:
                if (JsonAux.Txt(p, "comando") == null) throw new ErroRunner("informe o comando");
                if (JsonAux.Num(p, "porta") is int cp && cp is < 1 or > 65535) throw new ErroRunner("porta precisa estar entre 1 e 65535");
                if (JsonAux.Num(p, "timeoutExecucaoSeg") is int ct && ct <= 0) throw new ErroRunner("tempo limite precisa ser maior que zero");
                return;
        }
        var portas = ChavesPorta.Select(k => JsonAux.Num(p, k)).OfType<int>().ToList();
        if (portas.Distinct().Count() != portas.Count) throw new ErroRunner("portas repetidas no perfil");
        var arts = (p["artefatos"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        if (tipo == TipoPerfil.War && arts.Any(a => JsonAux.Txt(a, "war") == null)) throw new ErroRunner("war sem arquivo (aba Pacotes)");
        // war sem contexto = nome do arquivo (app.war -> /app), igual ao runner
        var ctx = arts.Where(a => JsonAux.Bool(a, "ativo", true))
            .Select(a => (JsonAux.Txt(a, "contexto") ?? (JsonAux.Txt(a, "war") is { } w ? "/" + Path.GetFileNameWithoutExtension(w) : "")).Trim('/').Replace('/', '#')).ToList();
        if (ctx.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ctx.Count) throw new ErroRunner("dois artefatos marcados com o mesmo contexto");
    }

    // ---------------------------------------------------------------- salvar, mesclar, criar, duplicar

    /// <summary>
    /// Troca o perfil <paramref name="nome"/> (que já existe) pelo que a superfície montou, depois de <see cref="Validar"/>.
    /// <paramref name="versao"/> é a que a superfície leu: mudou desde então = recusa. Devolve a versão nova.
    /// </summary>
    public static string Salvar(string nome, JsonObject perfil, string? versao)
    {
        Validar(perfil);
        return Config.Alterar(versao, cfg =>
        {
            var perfis = Perfis(cfg);
            if (!perfis.ContainsKey(nome)) throw new ErroRunner("perfil não existe: " + nome);
            perfis[nome] = perfil.DeepClone();
        });
    }

    /// <summary>
    /// Cria o perfil ou altera só os campos de <paramref name="dados"/> (os demais ficam). Sem versão da superfície: o
    /// merge é feito em cima do arquivo atual, dentro da mesma trava da gravação. Devolve a versão nova.
    /// </summary>
    public static string Mesclar(string nome, JsonObject dados)
    {
        if (!Config.NomeValido(nome)) throw new ErroRunner("nome de perfil inválido: " + nome);
        return Config.AlterarAtual(cfg =>
        {
            var perfis = Perfis(cfg);
            if (perfis[nome] is JsonObject existente)
                foreach (var (campo, valor) in dados.ToList())
                    existente[campo] = valor?.DeepClone();
            else perfis[nome] = dados.DeepClone();
        });
    }

    /// <summary>Adiciona o perfil <paramref name="nome"/> (não pode existir). Devolve a versão nova.</summary>
    public static string Criar(string nome, JsonObject perfil, string? versao)
    {
        ValidarNomeNovo(nome);
        return Config.Alterar(versao, cfg =>
        {
            var perfis = Perfis(cfg);
            if (perfis.ContainsKey(nome)) throw new ErroRunner("Já existe um perfil " + nome);
            perfis[nome] = perfil.DeepClone();
        });
    }

    /// <summary>
    /// Cria <paramref name="novo"/> a partir de uma cópia de <paramref name="origem"/> (o perfil do disco, ou o que a
    /// superfície estiver editando, em <paramref name="perfilEditado"/>), com portas novas (<see cref="PerfilDuplicado"/>).
    /// </summary>
    public static string Duplicar(string origem, string novo, string? versao, JsonObject? perfilEditado = null)
    {
        ValidarNomeNovo(novo);
        return Config.Alterar(versao, cfg =>
        {
            var perfis = Perfis(cfg);
            var salvo = perfis[origem] as JsonObject ?? throw new ErroRunner("perfil não existe: " + origem);
            var fonte = perfilEditado ?? salvo;
            if (perfis.ContainsKey(novo)) throw new ErroRunner("Já existe um perfil " + novo);
            perfis[novo] = PerfilDuplicado(cfg, fonte);
        });
    }

    /// <summary>
    /// Cria <paramref name="novo"/> copiando <paramref name="origem"/> com gravação atômica, permitindo sobrescrever
    /// <paramref name="repo"/> e/ou <paramref name="porta"/>. Garante base derivada do novo nome e ausência de colisão
    /// interna de portas.
    /// </summary>
    public static ResultadoCopiaPerfil Copiar(string origem, string novo, string? versao, string? repo = null, int? porta = null)
    {
        ValidarNomeNovo(novo);
        if (porta is < 1 or > 65535)
            throw new ErroRunner("porta precisa estar entre 1 e 65535");

        string? pastaRepo = null;
        if (repo != null)
        {
            var rTrim = repo.Trim();
            if (rTrim == "") throw new ErroRunner("informe a pasta em --repo");
            pastaRepo = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rTrim));
            if (!Directory.Exists(pastaRepo))
                throw new ErroRunner("pasta informada em --repo não existe: " + pastaRepo);
        }

        int? portaFinal = null;
        string baseFinal = "";
        string? repoFinal = null;

        var novaVersao = Config.Alterar(versao, cfg =>
        {
            var perfis = Perfis(cfg);
            var salvo = perfis[origem] as JsonObject ?? throw new ErroRunner("perfil não existe: " + origem);
            if (perfis.ContainsKey(novo)) throw new ErroRunner("Já existe um perfil " + novo);
            var tipo = Tipos.De(salvo, origem);
            var info = tipo.Info();

            var copia = PerfilDuplicado(cfg, salvo);
            copia.Remove("base");   // base sempre derivada de <novo> (evita herdar campo legado da origem)

            if (porta is int pExp)
            {
                if (tipo is TipoPerfil.Java or TipoPerfil.Zip)
                    throw new ErroRunner("perfil do tipo " + tipo.Id() + " não usa porta HTTP");
                var shutdownDelta = info.ShutdownDelta ?? 0;
                if (info.EhTomcat && pExp - shutdownDelta < 1)
                    throw new ErroRunner($"porta HTTP {pExp} é baixa demais para perfil {tipo.Id()} (a porta de shutdown derivada precisa ser maior que zero)");

                copia["porta"] = pExp;
                copia.Remove("portaShutdown");
                copia.Remove("url");

                var reservadas = new HashSet<int> { pExp };
                if (info.EhTomcat && shutdownDelta > 0) reservadas.Add(pExp - shutdownDelta);
                foreach (var k in new[] { "portaDebug", "portaJmx", "portaAjp" })
                {
                    if (JsonAux.Num(copia, k) is not int pv) continue;
                    if (reservadas.Contains(pv))
                    {
                        pv = PortaLivre(cfg, pv + 1, reservadas);
                        copia[k] = pv;
                    }
                    reservadas.Add(pv);
                }
                if (info.EhTomcat && JsonAux.Num(copia, "portaDebug") == null)
                {
                    var debugPadrao = info.PortaDebugOu(null);
                    if (reservadas.Contains(debugPadrao))
                        copia["portaDebug"] = PortaLivre(cfg, debugPadrao + 1, reservadas);
                }
            }

            if (pastaRepo != null)
            {
                repoFinal = AplicarRepoNaCopia(copia, tipo, origem, pastaRepo);
            }

            Validar(copia);
            perfis[novo] = copia;

            var perfilNovo = Config.LerPerfil(cfg, novo);
            portaFinal = info.Porta != null || JsonAux.Num(copia, "porta") != null ? perfilNovo.Porta : null;
            baseFinal = perfilNovo.Base;
        });

        return new ResultadoCopiaPerfil(novaVersao, portaFinal, baseFinal, repoFinal);
    }

    static string AplicarRepoNaCopia(JsonObject copia, TipoPerfil tipo, string origem, string pastaRepo)
    {
        var cmp = So.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var cmpSet = So.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        switch (tipo)
        {
            case TipoPerfil.Tomcat:
            {
                var arts = (copia["artefatos"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                var repos = arts.Select(a => JsonAux.Txt(a, "repo"))
                    .Where(r => !string.IsNullOrWhiteSpace(r))
                    .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r!)))
                    .Distinct(cmpSet)
                    .ToList();
                if (repos.Count == 0 && copia["projetos"] is JsonArray projs)
                {
                    repos = projs.Select(n => n?.ToString())
                        .Where(r => !string.IsNullOrWhiteSpace(r))
                        .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r!)))
                        .Distinct(cmpSet)
                        .ToList();
                }

                if (repos.Count >= 2)
                    throw new ErroRunner($"--repo não pode ser aplicado automaticamente porque o perfil '{origem}' usa mais de um repositório ({string.Join(", ", repos)})");

                if (repos.Count == 1)
                {
                    var repoAntigo = repos[0];
                    var prefixoAntigo = repoAntigo + Path.DirectorySeparatorChar;
                    foreach (var a in arts)
                    {
                        a["repo"] = pastaRepo;
                        if (JsonAux.Txt(a, "docBase") is { } db)
                        {
                            var dbNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(db));
                            if (string.Equals(dbNorm, repoAntigo, cmp) || dbNorm.StartsWith(prefixoAntigo, cmp))
                                a.Remove("docBase");
                        }
                    }
                    copia["projetos"] = new JsonArray((JsonNode)pastaRepo);
                    if (JsonAux.Txt(copia, "projetosDir") is { } pd &&
                        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(pd)), repoAntigo, cmp))
                    {
                        copia["projetosDir"] = pastaRepo;
                    }
                }
                else
                {
                    copia["projetos"] = new JsonArray((JsonNode)pastaRepo);
                    copia["projetosDir"] = pastaRepo;
                }
                return pastaRepo;
            }
            case TipoPerfil.Java:
            {
                string? novoModulo = null;
                if (JsonAux.Txt(copia, "modulo") is { } origemModulo)
                {
                    var modNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(origemModulo));
                    var raizAntiga = Directory.Exists(modNorm) ? JavaApp.RaizRepo(modNorm) : null;
                    if (raizAntiga != null)
                    {
                        var rel = Path.GetRelativePath(raizAntiga, modNorm);
                        var cand = rel == "." ? pastaRepo : Path.GetFullPath(Path.Combine(pastaRepo, rel));
                        if (File.Exists(Path.Combine(cand, "pom.xml")))
                            novoModulo = Path.TrimEndingDirectorySeparator(cand);
                    }
                }
                if (novoModulo == null && File.Exists(Path.Combine(pastaRepo, "pom.xml")))
                    novoModulo = pastaRepo;
                if (novoModulo == null)
                    throw new ErroRunner("pasta informada em --repo não contém pom.xml esperado para o perfil Java: " + pastaRepo);
                copia["modulo"] = novoModulo;
                return novoModulo;
            }
            case TipoPerfil.Npm:
                if (!File.Exists(Path.Combine(pastaRepo, "package.json")))
                    throw new ErroRunner("pasta informada em --repo não contém package.json: " + pastaRepo);
                copia["pasta"] = pastaRepo;
                return pastaRepo;
            case TipoPerfil.Comando:
                copia["pasta"] = pastaRepo;
                return pastaRepo;
            default:
                throw new ErroRunner("perfil do tipo " + tipo.Id() + " usa pacote pronto e não aceita --repo");
        }
    }

    /// <summary>
    /// Adiciona, atualiza (substituindo no lugar chaves -Dchave=... e -Xmx/-Xms sem duplicar) ou remove um argumento de
    /// JVM em <c>vmArgs</c> de um perfil compatível (Tomcat, War, Java, Zip), com gravação atômica em perfis.json.
    /// </summary>
    public static ResultadoVmArg DefinirVmArg(string nome, string argumento, string? versao, bool remover = false)
    {
        var arg = (argumento ?? "").Trim();
        if (arg.Length == 0 || arg.Contains('\r') || arg.Contains('\n') || !arg.StartsWith('-') || arg == "-")
            throw new ErroRunner($"argumento de JVM inválido: '{arg}' (ex.: -Dchave=valor)");
        if (arg.Contains('"') && arg.Contains('\''))
            throw new ErroRunner("argumento de JVM não pode combinar aspas simples e duplas no mesmo valor");

        Func<string, bool> casa;
        if (arg.StartsWith("-D", StringComparison.Ordinal))
        {
            var corpo = arg[2..];
            var eq = corpo.IndexOf('=');
            var chave = eq >= 0 ? corpo[..eq] : corpo;
            if (string.IsNullOrWhiteSpace(chave))
                throw new ErroRunner("propriedade -D inválida: informe a chave (ex.: -Dchave=valor)");
            var exato = "-D" + chave;
            var prefixo = exato + "=";
            casa = item => string.Equals(item, exato, StringComparison.Ordinal) || item.StartsWith(prefixo, StringComparison.Ordinal);
        }
        else if (arg.StartsWith("-Xmx", StringComparison.Ordinal) && arg.Length > 4)
        {
            casa = item => item.StartsWith("-Xmx", StringComparison.Ordinal);
        }
        else if (arg.StartsWith("-Xms", StringComparison.Ordinal) && arg.Length > 4)
        {
            casa = item => item.StartsWith("-Xms", StringComparison.Ordinal);
        }
        else
        {
            casa = item => string.Equals(item, arg, StringComparison.Ordinal);
        }

        var final = "";
        var alterado = false;
        var novaVersao = Config.Alterar(versao, cfg =>
        {
            var perfis = Perfis(cfg);
            var perfil = perfis[nome] as JsonObject ?? throw new ErroRunner("perfil não existe: " + nome);
            var tipo = Tipos.De(perfil, nome);
            if (!tipo.Info().EhTomcat && !tipo.Info().EhJava)
                throw new ErroRunner($"perfil '{nome}' ({tipo.Id()}) não suporta vmArgs");

            var itens = JavaApp.DividirArgs(JsonAux.Txt(perfil, "vmArgs"));
            if (remover)
            {
                alterado = itens.RemoveAll(i => casa(i)) > 0;
            }
            else
            {
                var substituiu = false;
                var novos = new List<string>(itens.Count + 1);
                foreach (var item in itens)
                {
                    if (!casa(item)) { novos.Add(item); continue; }
                    if (!substituiu) { novos.Add(arg); substituiu = true; }
                }
                if (!substituiu) novos.Add(arg);
                itens = novos;
                alterado = true;
            }

            final = FormatarVmArgs(itens);
            if (final == "") perfil.Remove("vmArgs");
            else perfil["vmArgs"] = final;
            Validar(perfil);
        });

        return new ResultadoVmArg(novaVersao, final, alterado);
    }

    static string FormatarVmArgs(List<string> itens) =>
        string.Join(" ", itens.Select(item =>
        {
            if (item.Contains('"')) return "'" + item + "'";
            return item.Any(char.IsWhiteSpace) ? "\"" + item + "\"" : item;
        }));

    static void ValidarNomeNovo(string nome)
    {
        if (!Config.NomeValido(nome)) throw new ErroRunner(NomePerfil.Mensagem);
    }

    static JsonObject Perfis(JsonObject cfg) =>
        cfg["perfis"] as JsonObject ?? throw new ErroRunner("config inválida: falta \"perfis\"");

    // ---------------------------------------------------------------- perfil novo, portas, projeto detectado

    /// <summary>
    /// Primeira porta livre a partir de <paramref name="inicio"/>, de 10 em 10, entre as que os perfis de
    /// <paramref name="cfg"/> já usam (porta, debug, shutdown, JMX e AJP; o shutdown do Tomcat é a HTTP − 75, então uma HTTP
    /// também não pode cair em cima do shutdown de outro). É a regra única de perfil novo, duplicado e detectado.
    /// </summary>
    public static int PortaLivre(JsonObject cfg, int inicio) => PortaLivre(cfg, inicio, null);

    static int PortaLivre(JsonObject cfg, int inicio, IReadOnlySet<int>? extras)
    {
        var usadas = (cfg["perfis"] as JsonObject ?? new JsonObject()).Select(kv => kv.Value as JsonObject)
            .SelectMany(p => ChavesPorta.Select(k => JsonAux.Num(p, k)))
            .OfType<int>().ToHashSet();
        var porta = inicio;
        var shutdown = TipoPerfil.Tomcat.Info().ShutdownDelta ?? 0;
        while (usadas.Contains(porta) || usadas.Contains(porta - shutdown) ||
               (extras != null && (extras.Contains(porta) || extras.Contains(porta - shutdown))))
        {
            porta += 10;
            if (porta > 65535) throw new ErroRunner("não há porta livre disponível");
        }
        return porta;
    }

    /// <summary>Perfil novo do tipo, com as portas livres do perfis.json atual (ou de <paramref name="cfg"/>).</summary>
    public static JsonObject Novo(TipoPerfil tipo, JsonObject? cfg = null)
    {
        cfg ??= Config.Ler();
        return Tipos.NovoPerfil(tipo, (_, inicio) => PortaLivre(cfg, inicio));
    }

    /// <summary>Cópia de <paramref name="origem"/> para um perfil novo: portas livres a partir da seguinte, sem shutdown nem url (derivados da porta).</summary>
    public static JsonObject PerfilDuplicado(JsonObject cfg, JsonObject origem)
    {
        var c = (JsonObject)origem.DeepClone();
        foreach (var k in new[] { "porta", "portaDebug", "portaJmx", "portaAjp" })
            if (JsonAux.Num(c, k) is int v) c[k] = PortaLivre(cfg, v + 1);
        c.Remove("portaShutdown");
        c.Remove("url");
        return c;
    }

    /// <summary>Perfil novo montado a partir do que a inspeção da pasta achou (npm, aplicação Java ou Tomcat com os wars).</summary>
    public static JsonObject PerfilDeProjeto(InspecaoResultado inspecao, JsonObject? cfg = null)
    {
        var tipo = Tipos.Ler(inspecao.Tipo);
        var novo = Novo(tipo, cfg);
        if (tipo == TipoPerfil.Npm)
        {
            novo["pasta"] = inspecao.Pasta;
            novo["script"] = inspecao.Script == "" ? TipoPerfil.Npm.Info().Script : inspecao.Script;
        }
        else if (tipo == TipoPerfil.Java)
        {
            novo["modulo"] = inspecao.Pasta;
            var mains = JavaApp.ClassesMain(inspecao.Pasta);
            if (mains.Count > 0) novo["mainClass"] = mains[0].Classe;
        }
        else
        {
            novo["projetosDir"] = inspecao.Pasta;
            novo["projetos"] = new JsonArray(inspecao.Projetos.Select(x => (JsonNode)x.Repo).ToArray());
            var artes = new JsonArray();
            foreach (var projeto in inspecao.Projetos)
                foreach (var a in projeto.Artefatos)
                {
                    var regras = new JsonArray(a.Sync.Select(s => (JsonNode)new JsonObject
                    {
                        ["de"] = s.De, ["para"] = s.Para
                    }).ToArray());
                    artes.Add(new JsonObject
                    {
                        ["repo"] = a.Repo, ["modulo"] = a.Modulo, ["contexto"] = a.Contexto,
                        ["build"] = a.Build, ["ativo"] = true, ["sync"] = regras,
                    });
                }
            novo["artefatos"] = artes;
        }
        return novo;
    }

    /// <summary>Repositórios já salvos no perfil (para a descoberta de projetos manter os que estão fora da pasta padrão).</summary>
    public static IEnumerable<string> ReposSalvos(JsonObject? perfil) =>
        (perfil?["projetos"] as JsonArray)?.Select(n => n?.ToString() ?? "") ??
        (perfil?["artefatos"] as JsonArray)?.OfType<JsonObject>().Select(a => JsonAux.Txt(a, "repo") ?? "") ?? [];
}
