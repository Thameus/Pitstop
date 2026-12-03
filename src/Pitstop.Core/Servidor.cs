using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Pitstop;

/// <summary>
/// Tela (web\ui.html) + API HTTP. Escuta só em 127.0.0.1.
/// Proteções: Host precisa ser localhost/127.0.0.1:&lt;porta&gt; (DNS rebinding); método que não é GET exige
/// o cabeçalho X-PIT: 1 (POST vindo de outra página), assim como todo GET que recebe caminho local
/// (<see cref="GetsProtegidos"/>); a checagem é uma só, antes do roteamento; corpo limitado a 1 MB.
/// Erros: <see cref="ErroRunner"/> = 400, arquivo/pasta inexistente = 404, qualquer outra exceção = 500.
/// </summary>
public sealed class Servidor(Runner runner, int porta)
{
    static readonly Regex RotaPerfil = new(@"^/api/p/([\w.-]+)/(log|" + string.Join("|", CatalogoAcoes.Ids) + ")$");
    static readonly Regex RotaRenomear = new(@"^/api/p/([\w.-]+)/renomear$");
    static readonly Regex RotaRemover = new(@"^/api/p/([\w.-]+)/remover$");
    static readonly Regex RotaPerfilUnico = new(@"^/api/p/([\w.-]+)$");
    static readonly Regex RotaMesclar = new(@"^/api/p/([\w.-]+)/mesclar$");
    static readonly Regex RotaDuplicar = new(@"^/api/p/([\w.-]+)/duplicar$");
    /// <summary>
    /// GETs de /api que recebem caminho/dado local e por isso exigem X-PIT (impede que outra origem sonde o disco).
    /// Rota nova que lê caminho local entra aqui. Fora da lista: cfg, versao e novo (só devolvem a versão do perfis.json e um perfil-modelo, sem caminho local), status, tomcats, tipos, capacidades, ajustes e o SSE de log
    /// (EventSource não manda cabeçalho). Todo método que não é GET exige X-PIT, em qualquer rota.
    /// </summary>
    static readonly HashSet<string> GetsProtegidos = new(StringComparer.Ordinal)
    {
        "/api/pastas", "/api/inspecionar", "/api/projetos", "/api/mains", "/api/scripts", "/api/versoes", "/api/perfil-de-projeto",
    };
    static readonly Dictionary<string, (string Arquivo, string Tipo)> Icones = new()
    {
        ["/favicon.ico"] = ("icone.ico", "image/x-icon"),
        ["/icone.svg"] = ("icone.svg", "image/svg+xml"),
    };

    WebApplication? app;

    public int Porta => porta;
    public string Endereco => "http://localhost:" + porta + "/";

    /// <summary>Chamado depois do /api/sair (perfis já parados). Padrão: derruba o que sobrou e sai do processo.</summary>
    public Action Encerrar { get; set; } = () => { runner.MatarTodos(); Environment.Exit(0); };

    /// <summary>POST /api/tela: segunda instância do Pitstop.exe pedindo para mostrar a janela nativa. Nulo = 404.</summary>
    public Action? MostrarTela { get; set; }

    /// <summary>Sobe o servidor. false = porta já em uso (outro runner no ar).</summary>
    public async Task<bool> Iniciar()
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = Raiz.Dir });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, porta);
            o.Limits.MaxRequestBodySize = 1_000_000;
        });
        app = b.Build();
        app.Run(ctx => Tratar(ctx));
        try
        {
            await app.StartAsync().ConfigureAwait(false);
            return true;
        }
        catch
        {
            // Kestrel embrulha o "address already in use" em IOException; confere pela porta em vez do tipo
            await app.DisposeAsync().ConfigureAwait(false);
            app = null;
            if (await Proc.PortaOcupada(porta).ConfigureAwait(false)) return false;
            throw;
        }
    }

    async Task Tratar(HttpContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        res.Headers["Referrer-Policy"] = "no-referrer";
        var host = req.Headers.Host.ToString();
        if (host != "localhost:" + porta && host != "127.0.0.1:" + porta) { res.StatusCode = 403; return; }
        var url = req.Path.Value ?? "/";
        var get = HttpMethods.IsGet(req.Method);
        // proteção X-PIT central (antes do roteamento): vale para qualquer método que não é GET e para os GETs com caminho local
        if ((!get || GetsProtegidos.Contains(url)) && req.Headers["X-PIT"].ToString() != "1") { res.StatusCode = 403; return; }
        try
        {
            if (get && (url == "/" || url == "/index.html"))
            {
                res.ContentType = "text/html; charset=utf-8";
                await res.SendFileAsync(Path.Combine(Raiz.Web, "ui.html"));
                return;
            }
            // ícone da aba / janela --app (web\icone.svg é a fonte; web\icone.ico é o mesmo desenho em 16-256 px)
            if (get && Icones.TryGetValue(url, out var icone))
            {
                var arq = Path.Combine(Raiz.Web, icone.Arquivo);
                if (!File.Exists(arq)) { res.StatusCode = 404; return; }
                res.ContentType = icone.Tipo;
                res.Headers.CacheControl = "max-age=86400";
                await res.SendFileAsync(arq);
                return;
            }
            // fontes da tela (web\fonts, OFL): o runner roda sem internet, então não dependem do Google Fonts
            if (get && url is "/fonts/SpaceGrotesk.woff2" or "/fonts/JetBrainsMono.woff2")
            {
                var arq = Path.Combine(Raiz.Web, "fonts", url["/fonts/".Length..]);
                if (!File.Exists(arq)) { res.StatusCode = 404; return; }
                res.ContentType = "font/woff2";
                res.Headers.CacheControl = "max-age=31536000, immutable";
                await res.SendFileAsync(arq);
                return;
            }
            if (get && url == "/api/cfg")
            {
                // a versão também vai no cabeçalho: a tela devolve em salvar/criar/renomear/remover sem mexer no corpo
                var cfgLida = Config.Ler();
                res.Headers["X-Versao"] = Config.VersaoDe(cfgLida);
                await Responder(res, 200, cfgLida);
                return;
            }
            if (get && url == "/api/versao") { await Responder(res, 200, new { versao = Config.Versao() }); return; }
            // perfil novo do tipo, com as portas livres do perfis.json atual (?tipo=<id>; vazio = Tomcat)
            if (get && url == "/api/novo")
            {
                await Responder(res, 200, OperacoesPerfil.Novo(Tipos.Ler(req.Query["tipo"].ToString())));
                return;
            }
            if (get && url == "/api/status") { await Responder(res, 200, await runner.Status()); return; }
            if (get && url == "/api/tomcats") { await Responder(res, 200, Tomcat.Instalados()); return; }
            if (get && url == "/api/tipos") { await Responder(res, 200, Tipos.Catalogo()); return; }
            if (get && url == "/api/capacidades") { await Responder(res, 200, CatalogoAcoes.Capacidades()); return; }
            // Navegador local de diretórios. Apenas nomes de pastas, nunca conteúdo dos arquivos.
            // O cabeçalho personalizado impede consulta cross-origin direta pelo navegador.
            if (get && url == "/api/pastas")
            {
                await Responder(res, 200, ListarPastas(req.Query["dir"].ToString()));
                return;
            }
            // Cadastro guiado: inspeciona a pasta indicada sem criar arquivos nem executar comandos.
            if (get && url == "/api/inspecionar")
            {
                await Responder(res, 200, InspecaoProjeto.Inspecionar(req.Query["dir"].ToString()));
                return;
            }
            // ?dir= pasta de projetos do perfil (vazio = PROJETOS_DIR do .env)
            if (get && url == "/api/projetos")
            {
                // Repositorios adicionais: apenas os caminhos ja salvos no perfil local.
                // A API nao aceita uma lista arbitraria de caminhos na query HTTP.
                var perfilNome = req.Query["perfil"].ToString();
                var cfg = Config.Ler()["perfis"] as JsonObject;
                var salvo = Config.NomeValido(perfilNome) ? cfg?[perfilNome] as JsonObject : null;
                await Responder(res, 200, Projetos.Listar(req.Query["dir"].ToString(), OperacoesPerfil.ReposSalvos(salvo)));
                return;
            }
            // seletor de classe da tela: classes com main nos fontes do módulo (?modulo=<pasta com pom.xml>)
            if (get && url == "/api/mains")
            {
                var mod = req.Query["modulo"].ToString();
                if (mod == "" || !File.Exists(Path.Combine(mod, "pom.xml"))) { await Responder(res, 400, new { erro = "módulo sem pom.xml: " + mod }); return; }
                await Responder(res, 200, JavaApp.ClassesMain(mod));
                return;
            }
            // seletor de script npm: recebe só o nome de um perfil já salvo; o caminho vem do perfis.json local.
            // X-PIT impede que uma página de outra origem use o navegador para sondar arquivos locais.
            if (get && url == "/api/scripts")
            {
                var nome = req.Query["perfil"].ToString();
                if (!Config.NomeValido(nome)) throw new ErroRunner("perfil inválido");
                var perfil = Config.LerPerfil(Config.Ler(), nome);
                if (!perfil.EhNpm) throw new ErroRunner("perfil não é npm: " + nome);
                await Responder(res, 200, new { pasta = perfil.Pasta, scripts = NodeApp.Scripts(perfil.Pasta) });
                return;
            }
            // seletor de versão dos perfis war/zip: o mesmo arquivo nas pastas irmãs (?arq=<caminho>&ext=<.war|.zip,.jar se vazio>)
            if (get && url == "/api/versoes")
            {
                await Responder(res, 200, Pacote.Versoes(req.Query["arq"].ToString(), req.Query["ext"].ToString()));
                return;
            }
            // cadastro guiado: o perfil novo que a inspeção da pasta sugere ({ nome, tipo, perfil }); não grava nada
            if (get && url == "/api/perfil-de-projeto")
            {
                var inspecao = InspecaoProjeto.Inspecionar(req.Query["dir"].ToString());
                await Responder(res, 200, new { nome = inspecao.Nome, tipo = inspecao.Tipo, perfil = OperacoesPerfil.PerfilDeProjeto(inspecao) });
                return;
            }
            // ajustes globais (.env): campos, valores, sugestões do ambiente e se é a primeira execução
            if (get && url == "/api/ajustes")
            {
                await Responder(res, 200, new
                {
                    campos = Ajustes.Campos, valores = Ajustes.Ler(), sugestoes = Ajustes.Sugestoes(),
                    primeiraVez = Ajustes.PrimeiraVez, so = So.Windows ? "windows" : "linux",
                });
                return;
            }

            var m = RotaPerfil.Match(url);
            if (m.Success && get && m.Groups[2].Value == "log") { await Log(ctx, m.Groups[1].Value); return; }

            if (HttpMethods.IsPut(req.Method) && url == "/api/cfg")
            {
                var versao = Config.Gravar(await LerCorpo(req, vazioComoObjeto: true));
                await Responder(res, 200, new { ok = true, versao });
                return;
            }
            // operações de perfil (OperacoesPerfil): versao = a que a tela leu (X-Versao de GET /api/cfg); conflito = 400
            if (HttpMethods.IsPost(req.Method) && url == "/api/validar")
            {
                OperacoesPerfil.Validar(Objeto(await LerCorpo(req), "perfil"));
                await Responder(res, 200, new { ok = true });
                return;
            }
            // salvar: corpo { "perfil": {...}, "versao": "..." }
            if (HttpMethods.IsPut(req.Method) && RotaPerfilUnico.Match(url) is { Success: true } ms)
            {
                var corpo = await LerCorpo(req);
                var versao = OperacoesPerfil.Salvar(ms.Groups[1].Value, Objeto(corpo, "perfil"), JsonAux.Txt(corpo, "versao"));
                await Responder(res, 200, new { ok = true, versao });
                return;
            }
            // mesclar (cria se não existir): corpo { "dados": {...} }
            if (HttpMethods.IsPost(req.Method) && RotaMesclar.Match(url) is { Success: true } mm)
            {
                var versao = OperacoesPerfil.Mesclar(mm.Groups[1].Value, Objeto(await LerCorpo(req), "dados"));
                await Responder(res, 200, new { ok = true, versao });
                return;
            }
            // criar: corpo { "nome": "...", "perfil": {...}, "versao": "..." }
            if (HttpMethods.IsPost(req.Method) && url == "/api/perfis")
            {
                var corpo = await LerCorpo(req);
                var nome = JsonAux.Txt(corpo, "nome") ?? throw new ErroRunner("informe o nome do perfil");
                var versao = OperacoesPerfil.Criar(nome, Objeto(corpo, "perfil"), JsonAux.Txt(corpo, "versao"));
                await Responder(res, 200, new { ok = true, versao, nome });
                return;
            }
            // duplicar: corpo { "para": "<nome novo>", "versao": "...", "perfil": {...opcional: o que a tela está editando} }
            if (HttpMethods.IsPost(req.Method) && RotaDuplicar.Match(url) is { Success: true } md2)
            {
                var corpo = await LerCorpo(req);
                var para = JsonAux.Txt(corpo, "para") ?? throw new ErroRunner("informe o nome novo");
                var editado = (corpo as JsonObject)?["perfil"] as JsonObject;
                var versao = OperacoesPerfil.Duplicar(md2.Groups[1].Value, para, JsonAux.Txt(corpo, "versao"), editado);
                await Responder(res, 200, new { ok = true, versao, nome = para });
                return;
            }
            if (HttpMethods.IsPut(req.Method) && url == "/api/ajustes")
            {
                var corpo = await LerCorpo(req) as JsonObject ?? new JsonObject();
                Ajustes.Gravar(corpo.ToDictionary(kv => kv.Key, kv => JsonAux.Txt(corpo, kv.Key)));
                await Responder(res, 200, new { ok = true });
                return;
            }
            if (HttpMethods.IsPost(req.Method) && url == "/api/sair") { await Sair(ctx); return; }
            if (HttpMethods.IsPost(req.Method) && url == "/api/tela" && MostrarTela is { } mostrar)
            {
                mostrar();
                await Responder(res, 200, new { ok = true });
                return;
            }
            // renomear: corpo { "para": "<nome novo>" }
            if (HttpMethods.IsPost(req.Method) && RotaRenomear.Match(url) is { Success: true } mr)
            {
                var corpo = await LerCorpo(req);
                var para = JsonAux.Txt(corpo, "para") ?? throw new ErroRunner("informe o nome novo");
                var versao = JsonAux.Txt(corpo, "versao") ?? throw new ErroRunner("informe a versão atual de perfis.json");
                await Responder(res, 200, runner.Renomear(mr.Groups[1].Value, para, versao));
                return;
            }
            if (HttpMethods.IsPost(req.Method) && RotaRemover.Match(url) is { Success: true } md)
            {
                var corpo = await LerCorpo(req);
                var versao = JsonAux.Txt(corpo, "versao") ?? throw new ErroRunner("informe a versão atual de perfis.json");
                var apagarBase = BoolJson(corpo, "apagarBase") || BoolJson(corpo, "apagar_base");
                await Responder(res, 200, runner.Remover(md.Groups[1].Value, versao, apagarBase));
                return;
            }
            if (m.Success && HttpMethods.IsPost(req.Method))
            {
                await Responder(res, 200, await runner.Acao(m.Groups[1].Value, m.Groups[2].Value));
                return;
            }
            res.StatusCode = 404;
        }
        catch (Exception e)
        {
            if (res.HasStarted) return;
            // erro do usuário = 400; arquivo/pasta que não existe = 404; o resto é falha interna (IO, bug) = 500
            var codigo = e switch
            {
                ErroRunner => 400,
                FileNotFoundException or DirectoryNotFoundException => 404,
                _ => 500,
            };
            await Responder(res, codigo, new { erro = e.Message });
        }
    }

    /// <summary>
    /// Lê o corpo da requisição como JSON. JSON malformado vira <see cref="ErroRunner"/> (400);
    /// corpo vazio também, exceto com <paramref name="vazioComoObjeto"/> (devolve {}).
    /// </summary>
    static async Task<JsonNode?> LerCorpo(HttpRequest req, bool vazioComoObjeto = false)
    {
        using var sr = new StreamReader(req.Body, Encoding.UTF8);
        var txt = await sr.ReadToEndAsync();
        if (vazioComoObjeto && txt.Trim() == "") return new JsonObject();
        try { return JsonNode.Parse(txt); }
        catch (System.Text.Json.JsonException e) { throw new ErroRunner("JSON inválido: " + e.Message); }
    }

    /// <summary>SSE do log do perfil: o fim do buffer na hora, depois lotes de 150 ms.</summary>
    async Task Log(HttpContext ctx, string nome)
    {
        var res = ctx.Response;
        res.ContentType = "text/event-stream";
        res.Headers.CacheControl = "no-cache";
        var canal = runner.Logs.Ouvir(nome);
        try
        {
            await res.StartAsync(ctx.RequestAborted);
            await foreach (var ev in canal.Reader.ReadAllAsync(ctx.RequestAborted))
            {
                await res.WriteAsync(ev, ctx.RequestAborted);
                await res.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally { runner.Logs.Largar(nome, canal); }
    }

    /// <summary>
    /// Processo sem console: não há janela para fechar nem sinal, a saída vem por aqui.
    /// Normal: stop gracioso de cada perfil. ?rapido=1: derruba direto.
    /// </summary>
    async Task Sair(HttpContext ctx)
    {
        var nomes = runner.EmExecucao();
        await Responder(ctx.Response, 200, new { ok = true, parando = nomes });
        await ctx.Response.CompleteAsync();
        if (!runner.IniciarSaida()) return;   // segundo clique em Sair: o primeiro já está parando
        var rapido = ctx.Request.Query["rapido"].ToString() == "1";
        _ = Task.Run(async () =>
        {
            if (!rapido) await runner.PararTodos().ConfigureAwait(false);
            await Task.Delay(100).ConfigureAwait(false);
            Encerrar();
        });
    }

    /// <summary>Lista até 200 subpastas para seleção na UI web, sem expor arquivos nem ler seu conteúdo.</summary>
    static object ListarPastas(string? solicitada)
    {
        var inicial = JsonAux.Txt(Config.Ler(), "projetosDir")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var caminho = Path.GetFullPath(string.IsNullOrWhiteSpace(solicitada) ? inicial : solicitada.Trim());
        if (!Directory.Exists(caminho)) throw new ErroRunner("pasta não encontrada: " + caminho);
        var pastas = Directory.EnumerateDirectories(caminho)
            .Take(251).Select(p => new DirectoryInfo(p))
            .Where(p =>
            {
                try { return (p.Attributes & FileAttributes.ReparsePoint) == 0; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            })
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new
        {
            caminho,
            pai = Directory.GetParent(caminho)?.FullName,
            raizes = (So.Windows ? Directory.GetLogicalDrives() : ["/"])
                .Where(Directory.Exists).ToArray(),
            limitado = pastas.Count > 200,
            pastas = pastas.Take(200).Select(p => new { nome = p.Name, caminho = p.FullName }).ToList(),
        };
    }

    static JsonObject Objeto(JsonNode? corpo, string chave) =>
        (corpo as JsonObject)?[chave] as JsonObject ?? throw new ErroRunner("informe \"" + chave + "\" (objeto JSON)");

    static bool BoolJson(JsonNode? o, string chave) =>
        o is JsonObject obj && obj.TryGetPropertyValue(chave, out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;

    static async Task Responder(HttpResponse res, int codigo, object? corpo)
    {
        res.StatusCode = codigo;
        res.ContentType = "application/json; charset=utf-8";
        await res.WriteAsync(JsonAux.Serializar(corpo), Encoding.UTF8);
    }

    public async Task Parar()
    {
        if (app != null) await app.StopAsync().ConfigureAwait(false);
    }
}
