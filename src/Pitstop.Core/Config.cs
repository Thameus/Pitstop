using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pitstop;

public sealed record RegraSync(string De, string Para);

public sealed class Artefato
{
    public bool Ativo { get; init; } = true;
    public string Repo { get; init; } = "";
    public string Modulo { get; init; } = "";
    public string Contexto { get; init; } = "";
    public string? Build { get; init; }
    public List<RegraSync> Sync { get; init; } = [];
    /// <summary>Fixo no perfil; vazio = pasta explodida mais nova em target\.</summary>
    public string? DocBase { get; init; }
    /// <summary>Perfil "war": o .war pronto (ex.: o app.war de um release) no lugar do repo/módulo.</summary>
    public string? War { get; init; }
    /// <summary>Perfil "war": pasta onde o war é extraído (cache\&lt;perfil&gt;\war\&lt;contexto&gt;-&lt;chave&gt;).</summary>
    public string Extracao { get; init; } = "";
}

/// <summary>
/// Perfil normalizado (portas padrão, base, só artefatos ativos). Tomcat, aplicação Java ou npm; "war" é um Tomcat
/// com os wars prontos no lugar dos projetos e "zip" é uma aplicação Java com o pacote pronto (.zip ou .jar).
/// </summary>
public sealed class Perfil
{
    public string Nome { get; init; } = "";
    public TipoPerfil Tipo { get; init; } = TipoPerfil.Tomcat;
    /// <summary>Registro do tipo (nomes, padrões, ações aceitas).</summary>
    public InfoTipo Info => Tipo.Info();
    public bool EhTomcat => Info.EhTomcat;
    public bool EhJava => Info.EhJava;
    public bool EhNpm => Tipo == TipoPerfil.Npm;
    public bool EhComando => Tipo == TipoPerfil.Comando;
    public bool EhWar => Tipo == TipoPerfil.War;
    public bool EhZip => Tipo == TipoPerfil.Zip;

    // Tomcat
    public string? Home { get; init; }
    public string? JavaHome { get; init; }
    /// <summary>Maven do build (Tomcat e app Java); vazio = mvn do PATH.</summary>
    public string? MavenHome { get; init; }
    /// <summary>CATALINA_BASE do perfil (Tomcat) ou cache\&lt;perfil&gt; (Java): o pit.pid mora aqui.</summary>
    public string Base { get; init; } = "";
    public string? ConfOrigem { get; init; }
    public int Porta { get; init; }
    public int PortaShutdown { get; init; }
    public int PortaDebug { get; init; }
    public int? PortaJmx { get; init; }
    public int? PortaAjp { get; init; }
    public string VmArgs { get; init; } = "";
    public string? Url { get; init; }
    /// <summary>Endpoint localhost opcional para confirmar aplicação pronta após a subida do Tomcat.</summary>
    public string? ProntoUrl { get; init; }
    public List<Artefato> Artefatos { get; init; } = [];
    /// <summary>Preparação Maven automática antes de iniciar projetos Tomcat (não se aplica a WAR pronto).</summary>
    public bool PrepararAoIniciar { get; init; }
    /// <summary>Monitorar alterações e sincronizar arquivos durante o desenvolvimento.</summary>
    public bool SyncAutomatico { get; init; }
    /// <summary>Publica recursos e classes diretamente via Tomcat ResourceSets (exige artefato anterior para libs).</summary>
    public bool PublicacaoDireta { get; init; }
    /// <summary>Tomcat recarrega contexto quando classes/JARs mudam; tem custo de monitoramento, padrão desligado.</summary>
    public bool ReloadAutomatico { get; init; }

    // aplicação Java (ex.: app desktop Swing/JavaFX)
    public string MainClass { get; init; } = "";
    public string Modulo { get; init; } = "";
    public string Trabalho { get; init; } = "";
    /// <summary>JDK do Maven; o app pode rodar num JRE.</summary>
    public string? JavaHomeBuild { get; init; }
    public string Args { get; init; } = "";
    public string PathExtra { get; init; } = "";
    public bool CompilarAntes { get; init; }
    public string ProntoLog { get; init; } = "";
    /// <summary>Texto literal; a primeira linha que o contém marca falha sem parar o processo.</summary>
    public string FalhaLog { get; init; } = "";
    public string Cache { get; init; } = "";

    // pacote Java (tipo "zip"); usa também JavaHome, VmArgs, Args, PortaDebug, PathExtra, ProntoLog e Trabalho
    /// <summary>.zip (extraído em cache/&lt;perfil&gt;/pacote) ou um .jar executável (roda de onde está).</summary>
    public string Pacote { get; init; } = "";
    /// <summary>Pasta de extração do zip; vazio = pacote .jar.</summary>
    public string Extracao { get; init; } = "";
    /// <summary>Jar relativo à extração; vazio = o jar com Main-Class fora de lib\.</summary>
    public string Jar { get; init; } = "";
    /// <summary>Pasta copiada (sem sobrescrever) para <see cref="ConfDestino"/> antes de subir; vazio = nada.</summary>
    public string ConfApp { get; init; } = "";
    /// <summary>Relativo à pasta de trabalho; vazio = a própria pasta de trabalho.</summary>
    public string ConfDestino { get; init; } = "";

    // npm (ex.: frontend Angular/React/Vite); usa também Porta, Url, Args, ProntoLog, Cache e Base
    /// <summary>Pasta do package.json.</summary>
    public string Pasta { get; init; } = "";
    public string Script { get; init; } = "";
    /// <summary>Pasta do Node (a raiz da distribuição ou a bin); vazio = o do PATH.</summary>
    public string? NodeHome { get; init; }
    /// <summary>Variáveis extras, CHAVE=valor;CHAVE=valor.</summary>
    public string Env { get; init; } = "";
    /// <summary>Comando do botão Build (roda na pasta); vazio = sem build.</summary>
    public string Build { get; init; } = "";

    // comando genérico; reutiliza Pasta, Env, Porta, Url, ProntoLog, Cache e Base
    public string Comando { get; init; } = "";
    public string ShellComando { get; init; } = "auto";
    public string ShellPersonalizado { get; init; } = "";
    public string EnvArquivo { get; init; } = "";
    public bool AbrirNavegadorPronto { get; init; }
    public bool AutoIniciar { get; init; }
    public int? TimeoutExecucaoSeg { get; init; }
    /// <summary>Parada opt-in contada somente depois de a execução do Runner ficar pronta.</summary>
    public int? AutoPararAposSeg { get; init; }
    /// <summary>Comando opcional de linha única executado antes da subida; saída != 0 impede a subida.</summary>
    public string AntesDeSubir { get; init; } = "";
    /// <summary>Comando opcional de linha única executado uma vez após o perfil ficar pronto.</summary>
    public string AposPronto { get; init; } = "";
}

/// <summary>config/perfis.json + globais do .env (o .env manda sobre o bloco global; o perfil ainda sobrescreve).</summary>
public static class Config
{
    public static readonly string Arquivo =
        Path.GetFullPath(Path.Combine(Raiz.Dir, Env.Txt("PERFIS_ARQUIVO", "config/perfis.json")));
    public static readonly int LogMax = Env.Num("LOG_MAX_LINHAS", 5000);
    public static readonly int StopTimeout = Env.Num("STOP_TIMEOUT_SEG", Ajustes.StopTimeoutPadrao);
    public static readonly string MavenArgs = Env.Txt("MAVEN_ARGS", Ajustes.MavenArgsPadrao);
    public static readonly int ReplayMax = Env.Num("LOG_REPLAY_LINHAS", 1500);

    static readonly (string Chave, string Env)[] GlobaisEnv =
        [("tomcatHome", "TOMCAT_HOME"), ("javaHome", "JDK_HOME"), ("mavenHome", "MAVEN_HOME"), ("nodeHome", "NODE_HOME"),
         ("basesDir", "BASES_DIR"), ("projetosDir", "PROJETOS_DIR")];

    static readonly object TravaArquivo = new();

    /// <summary>Onde ficam os CATALINA_BASE quando o .env não diz: &lt;raiz&gt;/bases.</summary>
    public static string BasesPadrao => Path.Combine(Raiz.Dir, "bases");

    /// <summary>Primeira execução: sem perfis.json, cria um vazio (a tela mostra "crie seu primeiro perfil").</summary>
    public static void GarantirArquivo()
    {
        lock (TravaArquivo)
        {
            if (File.Exists(Arquivo)) return;
            try { GravarAtomico(Arquivo, "{\n  \"perfis\": {}\n}\n", backup: false); }
            catch (IOException) when (File.Exists(Arquivo)) { /* outra instância criou o perfis.json primeiro: vale o dela */ }
        }
    }

    public static JsonObject Ler()
    {
        lock (TravaArquivo)
        {
            GarantirArquivo();
            var cfg = LerArquivo() as JsonObject
                      ?? throw new ErroRunner("config inválida: " + Arquivo);
            ValidarNomesPerfis(cfg);
            MigrarFormatoAntigo(cfg);
            foreach (var (k, e) in GlobaisEnv)
                if (Env.Txt(e) is { } v) cfg[k] = v;
            cfg["_versao"] = Versao();
            return cfg;
        }
    }

    /// <summary>Versão que <see cref="Ler"/> pôs no objeto lido: a que a superfície devolve ao salvar, criar, renomear ou remover.</summary>
    public static string? VersaoDe(JsonObject cfg) => JsonAux.Txt(cfg, "_versao");

    /// <summary>
    /// Formato antigo na leitura (o arquivo só muda quando alguém salva): perfil Tomcat sem "projetos" ganha a lista deduzida
    /// dos repositórios dos artefatos.
    /// </summary>
    static void MigrarFormatoAntigo(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (_, node) in perfis)
        {
            if (node is not JsonObject p || p["projetos"] is not null || p["artefatos"] is not JsonArray artefatos) continue;
            if (!string.IsNullOrEmpty(JsonAux.Txt(p, "tipo")) && JsonAux.Txt(p, "tipo") != TipoPerfil.Tomcat.Id()) continue;
            var repos = artefatos.OfType<JsonObject>().Select(a => JsonAux.Txt(a, "repo") ?? "")
                .Where(r => r != "").Distinct(StringComparer.OrdinalIgnoreCase);
            p["projetos"] = new JsonArray(repos.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        }
    }

    static JsonNode? LerArquivo()
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Arquivo, Encoding.UTF8));
        }
        catch (JsonException e)
        {
            long? linha = e.LineNumber is long l ? l + 1 : null;
            long? coluna = e.BytePositionInLine is long c ? c + 1 : null;
            var posicao = linha is null
                ? ""
                : $" (linha {linha}, coluna {coluna})";
            var backup = Arquivo + ".bak";
            var aviso = File.Exists(backup)
                ? $" Existe um backup em {backup}; restaure-o ou corrija o arquivo."
                : "";
            throw new ErroRunner($"perfis.json inválido: {Arquivo}{posicao}: {e.Message}{aviso}");
        }
    }

    /// <summary>Assinatura (data + hash) do perfis.json. A tela devolve no PUT/ações: mudou desde a leitura = gravação recusada.</summary>
    public static string Versao()
    {
        lock (TravaArquivo)
        {
            if (!File.Exists(Arquivo)) return "0";
            try
            {
                var ticks = File.GetLastWriteTimeUtc(Arquivo).Ticks;
                var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Arquivo)));
                return $"{ticks}-{hash}";
            }
            catch (FileNotFoundException)
            {
                return "0";
            }
        }
    }

    /// <summary>
    /// Recusa a operação se o perfis.json mudou desde a leitura da tela (<paramref name="lida"/>). Sem
    /// <paramref name="durante"/> a mudança foi antes de começar; com ele, no meio da operação.
    /// </summary>
    static void ExigirVersao(string lida, string? durante = null)
    {
        if (lida == Versao()) return;
        throw new ErroRunner(durante == null
            ? "perfis.json mudou fora desta tela (outra aba ou edição manual): recarregue a tela (F5) e refaça a alteração"
            : "perfis.json mudou durante " + durante + ": recarregue a tela (F5) e refaça a alteração");
    }

    /// <summary>
    /// Grava o que a tela mandou (com .bak), sem copiar para o json as chaves que são do .env. A tela manda o arquivo
    /// inteiro que leu ao abrir: exige _versao e relê o disco antes de gravar, recusando se o arquivo mudou por fora.
    /// Devolve a versão nova.
    /// </summary>
    public static string Gravar(JsonNode? cfg)
    {
        if (cfg is not JsonObject obj || obj["perfis"] is null) throw new ErroRunner("config inválida: falta \"perfis\"");
        ValidarNomesPerfis(obj);
        ValidarTiposPerfis(obj);
        ValidarPerfisComando(obj);
        ValidarAutoParada(obj);
        ValidarAntesDeSubir(obj);
        ValidarAposPronto(obj);
        var lida = JsonAux.Txt(obj, "_versao")
            ?? throw new ErroRunner("gravar exige a versão atual de perfis.json; recarregue a configuração");
        var salvar = (JsonObject)obj.DeepClone();
        salvar.Remove("_versao");
        foreach (var (k, e) in GlobaisEnv)
            if (Env.Txt(e) != null) salvar.Remove(k);
        var json = salvar.ToJsonString(JsonAux.Indentado) + "\n";
        lock (TravaArquivo)
        {
            ExigirVersao(lida);
            if (File.Exists(Arquivo))
            {
                _ = LerArquivo();
                ExigirVersao(lida, "a gravação");
            }
            GravarAtomico(Arquivo, json);
            return Versao();
        }
    }

    /// <summary>
    /// Muda o perfis.json em cima da versão que a superfície leu: confere a versão, relê o arquivo, aplica
    /// <paramref name="mudar"/> e grava com as mesmas conferências de <see cref="Gravar"/>. Qualquer erro (versão, validação,
    /// disco) deixa o arquivo como estava. Devolve a versão nova.
    /// </summary>
    public static string Alterar(string? versaoLida, Action<JsonObject> mudar)
    {
        if (string.IsNullOrWhiteSpace(versaoLida))
            throw new ErroRunner("gravar exige a versão atual de perfis.json; recarregue a configuração");
        lock (TravaArquivo)
        {
            ExigirVersao(versaoLida);
            var cfg = Ler();
            mudar(cfg);
            cfg["_versao"] = versaoLida;
            return Gravar(cfg);
        }
    }

    /// <summary>Como <see cref="Alterar"/>, em cima do arquivo atual (sem conferência): para quem altera campos sem ter tela aberta.</summary>
    public static string AlterarAtual(Action<JsonObject> mudar)
    {
        lock (TravaArquivo) return Alterar(Versao(), mudar);
    }

    static readonly System.Text.RegularExpressions.Regex RegexNome =
        new(@"^[\w.-]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    static readonly System.Text.RegularExpressions.Regex RegexNomeReservadoWindows =
        new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Nome de perfil: vira chave do json, pasta (base/cache) e argumento do pit. Sem separadores de caminho,
    /// ponto no início/fim ou nomes de dispositivo reservados pelo Windows.
    /// </summary>
    public static bool NomeValido(string nome) =>
        nome.Length is > 0 and <= 64 &&
        nome[0] != '.' && nome[^1] != '.' &&
        RegexNome.IsMatch(nome) &&
        !RegexNomeReservadoWindows.IsMatch(nome);

    static void ValidarNomesPerfis(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) throw new ErroRunner("config inválida: \"perfis\" precisa ser um objeto");
        foreach (var nome in perfis.Select(kv => kv.Key))
            if (!NomeValido(nome))
                throw new ErroRunner("nome de perfil inválido: " + nome + " (use até 64 letras/números e - . _, sem ponto no início/fim)");
    }

    /// <summary>Tipo desconhecido no perfil é erro claro (antes virava Tomcat em silêncio).</summary>
    public static void ValidarTiposPerfis(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (nome, node) in perfis)
            if (node is JsonObject p) _ = Tipos.De(p, nome);
    }

    /// <summary>Erro do tipo do perfil (nomeia o perfil e o tipo), ou nulo se o tipo vale. Não lê o resto do perfil.</summary>
    public static string? ErroTipo(JsonObject cfg, string nome)
    {
        if ((cfg["perfis"] as JsonObject)?[nome] is not JsonObject p) return null;
        try { _ = Tipos.De(p, nome); return null; }
        catch (ErroRunner e) { return e.Message; }
    }

    /// <summary>Como <see cref="LerPerfil"/>, mas nulo quando o tipo é inválido (remover/renomear não dependem dele).</summary>
    public static Perfil? LerPerfilOuNulo(JsonObject cfg, string nome) => ErroTipo(cfg, nome) == null ? LerPerfil(cfg, nome) : null;

    static void ValidarPerfisComando(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (nome, node) in perfis)
            if (node is JsonObject p && Tipos.De(p, nome) == TipoPerfil.Comando)
                ComandoApp.Validar(PerfilComando(cfg, nome, p));
    }

    static void ValidarAutoParada(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (nome, valor) in perfis)
            if (valor is JsonObject p && JsonAux.Num(p, "autoPararAposSeg") is int segundos && segundos <= 0)
                throw new ErroRunner("perfil " + nome + ": autoPararAposSeg precisa ser maior que zero");
    }

    static void ValidarAntesDeSubir(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (nome, valor) in perfis)
            if (valor is JsonObject p && JsonAux.Txt(p, "antesDeSubir") is { } cmd &&
                (cmd.Contains('\r') || cmd.Contains('\n')))
                throw new ErroRunner("perfil " + nome + ": antesDeSubir deve ser um comando de linha única (para vários passos, chame um script)");
    }

    static void ValidarAposPronto(JsonObject cfg)
    {
        if (cfg["perfis"] is not JsonObject perfis) return;
        foreach (var (nome, valor) in perfis)
            if (valor is JsonObject p && JsonAux.Txt(p, "aposPronto") is { } cmd && (cmd.Contains('\r') || cmd.Contains('\n')))
                throw new ErroRunner("perfil " + nome + ": aposPronto deve ser um comando de linha única (para vários passos, chame um script)");
    }

    /// <summary>
    /// Troca a chave do perfil no perfis.json (com .bak), mantendo a posição na lista. Lê o arquivo cru, sem os
    /// globais do .env. Devolve a versão nova.
    /// </summary>
    public static string Renomear(string velho, string novo, string? versaoLida = null)
    {
        if (!NomeValido(novo)) throw new ErroRunner("nome de perfil inválido: " + novo);
        if (string.IsNullOrWhiteSpace(versaoLida))
            throw new ErroRunner("renomear exige a versão atual de perfis.json; recarregue a configuração");
        lock (TravaArquivo)
        {
            ExigirVersao(versaoLida);
            var raiz = LerArquivo() as JsonObject
                       ?? throw new ErroRunner("config inválida: " + Arquivo);
            ExigirVersao(versaoLida, "a renomeação");
            if (raiz["perfis"] is not JsonObject perfis || !perfis.ContainsKey(velho)) throw new ErroRunner("perfil não existe: " + velho);
            if (perfis.ContainsKey(novo)) throw new ErroRunner("já existe um perfil " + novo);
            var novos = new JsonObject();
            foreach (var (k, v) in perfis.ToList())
            {
                perfis.Remove(k);
                novos[k == velho ? novo : k] = v;
            }
            raiz["perfis"] = novos;
            GravarAtomico(Arquivo, raiz.ToJsonString(JsonAux.Indentado) + "\n");
            return Versao();
        }
    }

    /// <summary>Remove somente a chave do perfil do perfis.json; bases, caches e logs nunca fazem parte desta operação.</summary>
    public static string Remover(string nome, string? versaoLida = null)
    {
        if (string.IsNullOrWhiteSpace(versaoLida))
            throw new ErroRunner("remover exige a versão atual de perfis.json; recarregue a configuração");
        lock (TravaArquivo)
        {
            ExigirVersao(versaoLida);
            var raiz = LerArquivo() as JsonObject
                       ?? throw new ErroRunner("config inválida: " + Arquivo);
            ExigirVersao(versaoLida, "a remoção");
            if (raiz["perfis"] is not JsonObject perfis || !perfis.Remove(nome))
                throw new ErroRunner("perfil não existe: " + nome);
            GravarAtomico(Arquivo, raiz.ToJsonString(JsonAux.Indentado) + "\n");
            return Versao();
        }
    }

    internal static void GravarAtomico(string arquivo, string conteudo, bool backup = true)
    {
        var caminho = Path.GetFullPath(arquivo);
        var diretorio = Path.GetDirectoryName(caminho)!;
        Directory.CreateDirectory(diretorio);
        var temporario = Path.Combine(diretorio, Path.GetFileName(caminho) + ".tmp-" + Guid.NewGuid().ToString("N"));
        lock (TravaArquivo)
        {
            try
            {
                using (var fs = new FileStream(temporario, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(conteudo);
                    sw.Flush();
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(caminho))
                {
                    if (backup)
                    {
                        try
                        {
                            File.Replace(temporario, caminho, caminho + ".bak", ignoreMetadataErrors: true);
                        }
                        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                        {
                            File.Copy(caminho, caminho + ".bak", true);
                            File.Move(temporario, caminho, overwrite: true);
                        }
                    }
                    else
                    {
                        File.Move(temporario, caminho, overwrite: true);
                    }
                }
                else
                {
                    File.Move(temporario, caminho);
                }
            }
            finally
            {
                try { if (File.Exists(temporario)) File.Delete(temporario); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("temporário de gravação não apagado: " + temporario, e); }
            }
        }
    }

    public static IEnumerable<string> NomesPerfis(JsonObject cfg) =>
        (cfg["perfis"] as JsonObject)?.Select(kv => kv.Key) ?? [];

    public static Perfil LerPerfil(JsonObject cfg, string nome)
    {
        if ((cfg["perfis"] as JsonObject)?[nome] is not JsonObject p) throw new ErroRunner("perfil não existe: " + nome);
        var tipo = Tipos.De(p, nome);
        switch (tipo)
        {
            case TipoPerfil.Java: return PerfilJava(cfg, nome, p);
            case TipoPerfil.Zip: return PerfilZip(cfg, nome, p);
            case TipoPerfil.Npm: return PerfilNpm(cfg, nome, p);
            case TipoPerfil.Comando: return PerfilComando(cfg, nome, p);
        }
        var info = tipo.Info();
        var war = tipo == TipoPerfil.War;
        var cache = Path.Combine(Raiz.Dir, "cache", nome);
        var porta = info.PortaOu(JsonAux.Num(p, "porta"));
        var home = TomcatHome(cfg, p);
        var todos = (p["artefatos"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(a => war ? LerWar(a, cache) : LerArtefato(a)).ToList();
        return new Perfil
        {
            Nome = nome,
            Tipo = tipo,
            Cache = cache,
            Home = home,
            JavaHome = JavaHome(cfg, p),
            MavenHome = MavenHome(cfg, p),
            Base = Path.Combine(JsonAux.Txt(cfg, "basesDir") ?? BasesPadrao, nome),
            ConfOrigem = JsonAux.Txt(p, "confOrigem") ?? (home != null ? Path.Combine(home, "conf") : null),
            Porta = porta,
            PortaShutdown = info.ShutdownOu(JsonAux.Num(p, "portaShutdown"), porta),
            PortaDebug = info.PortaDebugOu(JsonAux.Num(p, "portaDebug")),
            PortaJmx = JsonAux.Num(p, "portaJmx"),
            PortaAjp = JsonAux.Num(p, "portaAjp"),
            VmArgs = JsonAux.Txt(p, "vmArgs") ?? "",
            Url = JsonAux.Txt(p, "url") ?? "http://localhost:" + porta + UrlContexto(todos),
            ProntoUrl = JsonAux.Txt(p, "prontoUrl"),
            FalhaLog = JsonAux.Txt(p, "falhaLog") ?? "",
            Artefatos = todos.Where(a => a.Ativo).ToList(),
            PrepararAoIniciar = JsonAux.Bool(p, "prepararAoIniciar"),
            SyncAutomatico = JsonAux.Bool(p, "syncAutomatico"),
            PublicacaoDireta = JsonAux.Bool(p, "publicacaoDireta"),
            ReloadAutomatico = JsonAux.Bool(p, "reloadAutomatico"),
            AutoPararAposSeg = JsonAux.Num(p, "autoPararAposSeg"),
            AntesDeSubir = (JsonAux.Txt(p, "antesDeSubir") ?? "").Trim(),
            AposPronto = (JsonAux.Txt(p, "aposPronto") ?? "").Trim(),
        };
    }

    // ---- cascata das pastas de ferramenta: perfil, depois global (.env / bloco global), depois o ambiente do sistema

    /// <summary>JDK padrão global: JDK_HOME/javaHome do bloco global ou JAVA_HOME do sistema.</summary>
    public static string? JavaPadrao(JsonObject cfg) => JsonAux.Txt(cfg, "javaHome") ?? Environment.GetEnvironmentVariable("JAVA_HOME");
    public static string? JavaHome(JsonObject cfg, JsonObject p) => JsonAux.Txt(p, "javaHome") ?? JavaPadrao(cfg);
    public static string? MavenHome(JsonObject cfg, JsonObject p) => JsonAux.Txt(p, "mavenHome") ?? JsonAux.Txt(cfg, "mavenHome");
    public static string? NodeHome(JsonObject cfg, JsonObject p) => JsonAux.Txt(p, "nodeHome") ?? JsonAux.Txt(cfg, "nodeHome");
    public static string? TomcatHome(JsonObject cfg, JsonObject p) => JsonAux.Txt(p, "tomcatHome") ?? JsonAux.Txt(cfg, "tomcatHome");

    static Artefato LerArtefato(JsonObject a) => new()
    {
        Ativo = JsonAux.Bool(a, "ativo", true),
        Repo = JsonAux.Txt(a, "repo") ?? "",
        Modulo = JsonAux.Txt(a, "modulo") ?? "",
        Contexto = JsonAux.Txt(a, "contexto") ?? "",
        Build = JsonAux.Txt(a, "build"),
        DocBase = JsonAux.Txt(a, "docBase"),
        // perfis gravados no Windows usam \ (target\classes): / vale nos dois sistemas
        Sync = (a["sync"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(s => new RegraSync(Barra(JsonAux.Txt(s, "de")), Barra(JsonAux.Txt(s, "para")))).ToList(),
    };

    /// <summary>Caminho relativo do perfil com / (o Windows aceita; no Linux \ seria parte do nome).</summary>
    public static string Barra(string? rel) => (rel ?? "").Replace('\\', '/');

    /// <summary>
    /// Artefato do perfil "war": o .war e o contexto (vazio = nome do arquivo: app.war -> /app). A extração
    /// fica no cache do perfil, uma pasta por contexto.
    /// </summary>
    static Artefato LerWar(JsonObject a, string cache)
    {
        var war = JsonAux.Txt(a, "war") is { } w ? Path.GetFullPath(w, Raiz.Dir) : "";
        var ctx = JsonAux.Txt(a, "contexto") ?? (war != "" ? "/" + Path.GetFileNameWithoutExtension(war) : "/");
        var c = ctx.Trim('/');
        return new Artefato
        {
            Ativo = JsonAux.Bool(a, "ativo", true),
            Contexto = ctx,
            War = war,
            Extracao = Pacote.Destino(Path.Combine(cache, "war"), c == "" ? "ROOT" : c.Replace('/', '#'), war),
        };
    }

    /// <summary>URL padrão: contexto do primeiro artefato marcado.</summary>
    static string UrlContexto(List<Artefato> artefatos)
    {
        var c = artefatos.FirstOrDefault(x => x.Ativo)?.Contexto.Trim('/') ?? "";
        return c != "" ? "/" + c + "/" : "/";
    }

    /// <summary>
    /// Perfil "aplicação Java": java direto, sem Tomcat. Pasta de trabalho padrão = pasta do módulo
    /// (o que o IntelliJ usa quando a Run Configuration não define WORKING_DIRECTORY).
    /// </summary>
    static Perfil PerfilJava(JsonObject cfg, string nome, JsonObject p)
    {
        // relativo = à raiz do runner, não à pasta atual do processo (a tray do autostart sobe em qualquer uma)
        var modulo = JsonAux.Txt(p, "modulo") is { } m ? Path.GetFullPath(m, Raiz.Dir) : "";
        var cache = Path.Combine(Raiz.Dir, "cache", nome);
        var javaPadrao = JavaPadrao(cfg);
        var trabalho = JsonAux.Txt(p, "trabalho");
        return new Perfil
        {
            Nome = nome,
            Tipo = TipoPerfil.Java,
            MainClass = JsonAux.Txt(p, "mainClass") ?? "",
            Modulo = modulo,
            Trabalho = trabalho != null ? Path.GetFullPath(Path.Combine(modulo, Barra(trabalho))) : modulo,
            JavaHome = JavaHome(cfg, p),
            JavaHomeBuild = JsonAux.Txt(p, "javaHomeBuild") ?? javaPadrao,
            MavenHome = MavenHome(cfg, p),
            VmArgs = JsonAux.Txt(p, "vmArgs") ?? "",
            Args = JsonAux.Txt(p, "args") ?? "",
            PathExtra = JsonAux.Txt(p, "pathExtra") ?? "",
            PortaDebug = TipoPerfil.Java.Info().PortaDebugOu(JsonAux.Num(p, "portaDebug")),
            CompilarAntes = JsonAux.Bool(p, "compilarAntes", true),
            ProntoLog = JsonAux.Txt(p, "prontoLog") ?? "",
            FalhaLog = JsonAux.Txt(p, "falhaLog") ?? "",
            AutoPararAposSeg = JsonAux.Num(p, "autoPararAposSeg"),
            AntesDeSubir = (JsonAux.Txt(p, "antesDeSubir") ?? "").Trim(),
            AposPronto = (JsonAux.Txt(p, "aposPronto") ?? "").Trim(),
            Cache = cache,
            Base = cache,
        };
    }

    /// <summary>
    /// Perfil "zip": pacote pronto (.zip de um release ou um .jar executável), java -jar sem Maven. O zip é extraído
    /// em cache/&lt;perfil&gt;/pacote; trabalho vazio = pasta do jar; conf (opcional) é copiada sem sobrescrever para
    /// confDestino (relativo ao trabalho; vazio = a própria pasta de trabalho).
    /// </summary>
    static Perfil PerfilZip(JsonObject cfg, string nome, JsonObject p)
    {
        var pacote = JsonAux.Txt(p, "pacote") is { } f ? Path.GetFullPath(f, Raiz.Dir) : "";
        var cache = Path.Combine(Raiz.Dir, "cache", nome);
        var ehJar = pacote.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        return new Perfil
        {
            Nome = nome,
            Tipo = TipoPerfil.Zip,
            Pacote = pacote,
            Extracao = ehJar ? "" : Pitstop.Pacote.Destino(Path.Combine(cache, "pacote"), "pacote", pacote),
            Jar = Barra(JsonAux.Txt(p, "jar")),
            Trabalho = Barra(JsonAux.Txt(p, "trabalho")),
            ConfApp = JsonAux.Txt(p, "conf") is { } c ? Path.GetFullPath(c, Raiz.Dir) : "",
            ConfDestino = JsonAux.Txt(p, "confDestino") is { } cd ? Barra(cd) : ".",
            JavaHome = JavaHome(cfg, p),
            VmArgs = JsonAux.Txt(p, "vmArgs") ?? "",
            Args = JsonAux.Txt(p, "args") ?? "",
            PathExtra = JsonAux.Txt(p, "pathExtra") ?? "",
            PortaDebug = TipoPerfil.Zip.Info().PortaDebugOu(JsonAux.Num(p, "portaDebug")),
            ProntoLog = JsonAux.Txt(p, "prontoLog") ?? "",
            FalhaLog = JsonAux.Txt(p, "falhaLog") ?? "",
            AutoPararAposSeg = JsonAux.Num(p, "autoPararAposSeg"),
            AntesDeSubir = (JsonAux.Txt(p, "antesDeSubir") ?? "").Trim(),
            AposPronto = (JsonAux.Txt(p, "aposPronto") ?? "").Trim(),
            Cache = cache,
            Base = cache,
        };
    }

    /// <summary>
    /// Pronto do dev server: "Compiled successfully" (webpack/Angular CLI), "compiled with warnings", "ready in"
    /// (Vite) ou "Local: http" (Vite/Next). Falha de compilação não marca pronto, mas o servidor segue no ar.
    /// </summary>
    const string ProntoNpm = @"(?i)compiled successfully|compiled with warnings|ready in \d|Local:\s+https?://";

    /// <summary>Perfil "comando": usa a pasta do perfil, depois a pasta global de projetos e por fim o HOME.</summary>
    static Perfil PerfilComando(JsonObject cfg, string nome, JsonObject p)
    {
        var pastaPerfil = JsonAux.Txt(p, "pasta");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") ?? Raiz.Dir;
        string pasta;
        if (!string.IsNullOrWhiteSpace(pastaPerfil))
        {
            pasta = Path.GetFullPath(pastaPerfil, Raiz.Dir);
        }
        else
        {
            var global = JsonAux.Txt(cfg, "projetosDir");
            var pastaGlobal = !string.IsNullOrWhiteSpace(global) ? Path.GetFullPath(global, Raiz.Dir) : null;
            pasta = pastaGlobal != null && Directory.Exists(pastaGlobal) ? pastaGlobal : Path.GetFullPath(home);
        }
        var cache = Path.Combine(Raiz.Dir, "cache", nome);
        var envArq = JsonAux.Txt(p, "envArquivo");
        return new Perfil
        {
            Nome = nome,
            Tipo = TipoPerfil.Comando,
            Pasta = pasta,
            Comando = JsonAux.Txt(p, "comando") ?? "",
            ShellComando = JsonAux.Txt(p, "shell") ?? "auto",
            ShellPersonalizado = JsonAux.Txt(p, "shellPersonalizado") ?? "",
            Env = JsonAux.Txt(p, "env") ?? "",
            EnvArquivo = envArq != null ? Path.GetFullPath(envArq, Raiz.Dir) : "",
            Porta = JsonAux.Num(p, "porta") ?? 0,
            Url = JsonAux.Txt(p, "url"),
            ProntoLog = JsonAux.Txt(p, "prontoLog") ?? "",
            FalhaLog = JsonAux.Txt(p, "falhaLog") ?? "",
            AbrirNavegadorPronto = JsonAux.Bool(p, "abrirNavegadorPronto"),
            AutoIniciar = JsonAux.Bool(p, "autoIniciar"),
            TimeoutExecucaoSeg = JsonAux.Num(p, "timeoutExecucaoSeg"),
            AutoPararAposSeg = JsonAux.Num(p, "autoPararAposSeg"),
            AntesDeSubir = (JsonAux.Txt(p, "antesDeSubir") ?? "").Trim(),
            AposPronto = (JsonAux.Txt(p, "aposPronto") ?? "").Trim(),
            Cache = cache,
            Base = cache,
        };
    }

    /// <summary>Perfil "npm": npm run &lt;script&gt; na pasta do package.json. prontoLog vazio = padrão dos dev servers.</summary>
    static Perfil PerfilNpm(JsonObject cfg, string nome, JsonObject p)
    {
        var pasta = JsonAux.Txt(p, "pasta") is { } d ? Path.GetFullPath(d, Raiz.Dir) : "";
        var cache = Path.Combine(Raiz.Dir, "cache", nome);
        var info = TipoPerfil.Npm.Info();
        var porta = info.PortaOu(JsonAux.Num(p, "porta"));
        return new Perfil
        {
            Nome = nome,
            Tipo = TipoPerfil.Npm,
            Pasta = pasta,
            Script = JsonAux.Txt(p, "script") ?? info.Script!,
            Args = JsonAux.Txt(p, "args") ?? "",
            NodeHome = NodeHome(cfg, p),
            Env = JsonAux.Txt(p, "env") ?? "",
            Build = JsonAux.Txt(p, "build") ?? "",
            Porta = porta,
            Url = JsonAux.Txt(p, "url") ?? "http://localhost:" + porta + "/",
            ProntoLog = JsonAux.Txt(p, "prontoLog") ?? ProntoNpm,
            FalhaLog = JsonAux.Txt(p, "falhaLog") ?? "",
            AutoPararAposSeg = JsonAux.Num(p, "autoPararAposSeg"),
            AntesDeSubir = (JsonAux.Txt(p, "antesDeSubir") ?? "").Trim(),
            AposPronto = (JsonAux.Txt(p, "aposPronto") ?? "").Trim(),
            Cache = cache,
            Base = cache,
        };
    }
}
