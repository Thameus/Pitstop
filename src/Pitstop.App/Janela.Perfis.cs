using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Pitstop.App;

sealed partial class Janela
{
    JsonObject Perfis => cfg["perfis"] as JsonObject ?? throw new ErroRunner("config inválida: falta \"perfis\"");
    JsonObject? PerfilCfg(string n) => (cfg["perfis"] as JsonObject)?[n] as JsonObject;
    /// <summary>Tipo do perfil; desconhecido é erro (Carregar recusa o perfis.json antes de chegar aqui).</summary>
    static TipoPerfil TipoDe(JsonObject? p) => Tipos.De(p);
    TipoPerfil TipoAtual => ErroAtual == null ? TipoDe(PerfilCfg(atual)) : TipoPerfil.Tomcat;
    /// <summary>Mensagem de tipo inválido do perfil atual (nulo = perfil normal). Perfil inválido nunca chega aos editores.</summary>
    string? ErroAtual => atual == "" ? null : Config.ErroTipo(cfg, atual);

    /// <summary>Mostra o aviso de perfil inválido no lugar do editor. true = o perfil atual é inválido.</summary>
    bool MostrarInvalido()
    {
        var erro = ErroAtual;
        corpo.IsVisible = erro == null;
        invalido.IsVisible = erro != null;
        if (erro != null)
        {
            invalidoTxt.Text = erro;
            DesconectarLog();
        }
        return erro != null;
    }

    static string Base(string? p) => (p ?? "").Split('\\', '/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
    /// <summary>.../v1.2.0/app.war -> v1.2.0</summary>
    static string VersaoDe(string? f)
    {
        var partes = (f ?? "").Split('\\', '/', StringSplitOptions.RemoveEmptyEntries);
        return partes.Length >= 2 ? partes[^2] : "";
    }

    // ---------------------------------------------------------------- carga e troca de perfil

    void Carregar(string? sel)
    {
        try
        {
            cfg = Config.Ler();
            versao = Config.VersaoDe(cfg) ?? "";
            monitorConfig.RegistrarEstado(cfg, versao);
        }
        catch (Exception e)
        {
            var versaoErro = "";
            try { versaoErro = Config.Versao(); } catch { /* segue com versão vazia */ }
            monitorConfig.RegistrarErro(versaoErro, e.Message);
            Aviso("não li o perfis.json: " + e.Message, "err");
            return;
        }
        var nomes = Config.NomesPerfis(cfg).ToList();
        sujo = false;
        PintarSujo();
        itensPerfil.Clear();   // lista pode ter mudado (novo, excluído, renomeado)
        if (nomes.Count == 0)
        {
            atual = "";
            corpo.IsVisible = false;
            invalido.IsVisible = false;
            vazio.IsVisible = true;
            DesconectarLog();
            PintarPerfis();
            return;
        }
        corpo.IsVisible = true;
        invalido.IsVisible = false;
        vazio.IsVisible = false;
        atual = sel != null && nomes.Contains(sel) ? sel : nomes[0];
        if (prefs.Perfil != atual)
        {
            prefs.Perfil = atual;
            Prefs.Gravar();
        }
        PintarPerfis();
        if (MostrarInvalido()) { AtualizarStatus(); return; }
        Preencher();
        ConectarLog();
        AtualizarStatus();
    }

    void Recarregar()
    {
        var resultado = monitorConfig.Verificar(MotivoRecarga.Manual, atual, sujo, ocupadoOuDialogo: false, logConectado);
        AplicarRecarga(resultado, atualizarStatus: true);
    }

    void AplicarRecarga(ResultadoRecarga resultado, bool atualizarStatus)
    {
        switch (resultado.Acao)
        {
            case AcaoRecarga.Nenhuma:
                return;
            case AcaoRecarga.AdiadaPorEdicaoLocal:
                if (resultado.Notificar && resultado.Mensagem != null)
                    Aviso(resultado.Mensagem, resultado.ClasseAviso ?? "busy");
                return;
            case AcaoRecarga.ErroLeitura:
                if (resultado.Excecao != null) Diag.Aviso("recarregar perfis.json", resultado.Excecao);
                if (resultado.Notificar && resultado.Mensagem != null)
                    Aviso(resultado.Mensagem, resultado.ClasseAviso ?? "err");
                return;
            case AcaoRecarga.Recarregar:
                cfg = resultado.Config!;
                versao = resultado.Versao;
                if (resultado.Motivo == MotivoRecarga.Manual || resultado.AtualizarEditor || resultado.SemPerfis)
                {
                    sujo = false;
                    PintarSujo();
                }
                if (resultado.SemPerfis)
                {
                    atual = "";
                    corpo.IsVisible = false;
                    invalido.IsVisible = false;
                    vazio.IsVisible = true;
                    DesconectarLog();
                    PintarPerfis();
                }
                else
                {
                    var mudouPerfil = atual != resultado.PerfilSelecionado;
                    atual = resultado.PerfilSelecionado;
                    vazio.IsVisible = false;
                    if (mudouPerfil && prefs.Perfil != atual)
                    {
                        prefs.Perfil = atual;
                        Prefs.Gravar();
                    }
                    PintarPerfis();
                    if (!MostrarInvalido())
                    {
                        if (resultado.AtualizarEditor) Preencher();
                        else PintarCabecalho();
                        if (resultado.ReconectarLog) ConectarLog();
                    }
                }
                if (resultado.Notificar && resultado.Mensagem != null)
                    Aviso(resultado.Mensagem, resultado.ClasseAviso ?? "on");
                else if (resultado.RecuperouDeErro)
                {
                    toastRelogio.Stop();
                    toast.IsVisible = false;
                }
                if (atualizarStatus) AtualizarStatus();
                return;
        }
    }

    void Selecionar(string n)
    {
        if (n == atual) return;
        if (sujo)
        {
            try { Salvar(); }
            catch (Exception e) { Aviso("não salvei " + atual + ": " + e.Message, "err"); return; }
        }
        atual = n;
        prefs.Perfil = n;
        Prefs.Gravar();
        sujo = false;
        PintarSujo();
        PintarPerfis();
        if (MostrarInvalido()) { AtualizarStatus(); return; }
        Preencher();
        ConectarLog();
        AtualizarStatus();
    }

    // ---------------------------------------------------------------- lateral

    void PintarPerfis()
    {
        var nomes = Config.NomesPerfis(cfg).ToList();
        if (!nomes.SequenceEqual(itensPerfil.Keys))
        {
            listaPerfis.Children.Clear();
            itensPerfil.Clear();
            if (nomes.Count == 0)
                listaPerfis.Children.Add(Ui.Paragrafo("Nenhum perfil ainda. Use o + acima.", 12).Also(t => t.Margin = new Thickness(12, 8)));
            foreach (var n in nomes)
            {
                var ponto = Ui.Ponto(8);
                var meta = Ui.Txt("", 12, "Mut");
                var est = Ui.Txt("", 12, "Mut");
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                ponto.Margin = new Thickness(0, 0, 12, 0);
                g.Children.Add(ponto);
                var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                txt.Children.Add(Ui.Txt(n, 14, "Fg", FontWeight.SemiBold));
                txt.Children.Add(meta);
                Grid.SetColumn(txt, 1);
                g.Children.Add(txt);
                est.VerticalAlignment = VerticalAlignment.Center;
                est.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(est, 2);
                g.Children.Add(est);
                var b = new Button { Content = g };
                b.Classes.Add("perfil");
                var nome = n;
                b.Click += (_, _) => Selecionar(nome);
                listaPerfis.Children.Add(b);
                itensPerfil[n] = (b, ponto, meta, est);
            }
        }
        foreach (var (n, (b, ponto, meta, estTxt)) in itensPerfil)
        {
            var p = PerfilCfg(n);
            if (Config.ErroTipo(cfg, n) != null)
            {
                Ui.PintarPonto(ponto, "erro");
                meta.Text = "inválido · tipo desconhecido: " + (JsonAux.Txt(p, "tipo") ?? "");
                estTxt.Text = "inválido";
                b.Classes.Set("sel", n == atual);
                continue;
            }
            var t = TipoDe(p);
            var est = Estados.EstadoDe(status.FirstOrDefault(s => s.Nome == n));
            Ui.PintarPonto(ponto, est.K);
            meta.Text = t switch
            {
                TipoPerfil.Java => "app Java",
                TipoPerfil.Npm => "npm · :" + t.Info().PortaOu(JsonAux.Num(p, "porta")),
                TipoPerfil.Comando => "comando" + (JsonAux.Num(p, "porta") is int cp ? " · :" + cp : ""),
                TipoPerfil.Zip => "pacote · " + (VersaoDe(JsonAux.Txt(p, "pacote")) is { Length: > 0 } v ? v : "Java"),
                _ => (t == TipoPerfil.War ? "war" : "Tomcat") + " · :" + t.Info().PortaOu(JsonAux.Num(p, "porta")),
            };
            estTxt.Text = est.Rotulo + ComRam(MemoriaTexto(status.FirstOrDefault(s => s.Nome == n)?.Execucao));
            b.Classes.Set("sel", n == atual);
        }
    }

    // ---------------------------------------------------------------- cabeçalho

    void PintarCabecalho()
    {
        var p = PerfilCfg(atual);
        if (p == null || ErroAtual != null) return;
        var st = StatusAtual;
        var est = Estados.EstadoDe(st);
        var tipo = TipoAtual;
        var info = tipo.Info();
        nomeTxt.Text = atual;
        tipoTxt.Text = info.NomeCurto;
        Ui.PintarPonto(pillPonto, est.K);
        pillTxt.Text = est.Texto + ComRam(MemoriaTexto(st?.Execucao));
        var pacote = JsonAux.Txt(p, "pacote");
        alvoTxt.Text = tipo switch
        {
            TipoPerfil.Java => JsonAux.Txt(p, "mainClass") ?? "sem classe main",
            TipoPerfil.Zip => pacote != null ? Base(pacote) + (VersaoDe(pacote) is { Length: > 0 } v ? " · " + v : "") : "sem pacote",
            TipoPerfil.Npm => "npm run " + (JsonAux.Txt(p, "script") ?? info.Script) + (JsonAux.Txt(p, "pasta") is { } pa ? " · " + Base(pa) : ""),
            TipoPerfil.Comando => (JsonAux.Txt(p, "comando") ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "sem comando",
            _ => JsonAux.Txt(p, "url") ?? st?.Url ?? "",
        };

        // uma primária por estado (design visual do Pitstop § Componentes); o catálogo de ações (Core) diz quem aceita cada botão,
        // quando aparece e quando habilita
        var livre = est.Livre;
        var url = JsonAux.Txt(p, "url");
        var buildNpm = JsonAux.Txt(p, "build");
        foreach (var a in CatalogoAcoes.Todas.Where(a => a.Botao && botoes.ContainsKey(a.Id)))
        {
            var b = botoes[a.Id];
            Ui.Mostrar(b, a.Aceita(info) && est.Atende(a.Mostrar) && !(a.Id == AcaoPerfil.Abrir && info.AbrirSoComUrl && url == null));
            if (!ocupado) b.IsEnabled = est.Atende(a.Habilitar) && !(a.Id == AcaoPerfil.Build && tipo == TipoPerfil.Npm && buildNpm == null);
        }
        pararTxt.Text = est.Build ? "Cancelar build" : CatalogoAcoes.Obter(AcaoPerfil.Stop)!.Rotulo;
        ToolTip.SetTip(buildBtn, est.Build ? "Build em andamento"
            : !livre ? "Pare o perfil antes do build (os arquivos estão em uso)"
            : tipo == TipoPerfil.Java ? "Regera o classpath e compila a cadeia inteira"
            : info.PacotePronto ? "Extrai o pacote de novo (descarta o que o app gravou na extração)"
            : tipo == TipoPerfil.Npm ? (buildNpm != null ? buildNpm + " (em " + Base(JsonAux.Txt(p, "pasta")) + ")" : "Sem comando de build (aba Projeto)")
            : "Build dos artefatos ativos");

        var u = st?.Ultimo is { Tipo: TipoExecucao.Build } ub ? ub : null;
        var serv = st?.Servido;
        var falhaRecente = u is { Ok: false } && (serv == null || u.Fim >= serv.Em);
        string ultimo, ultimoDica;
        if (falhaRecente)
        {
            ultimo = u!.Cancelado == true ? "cancelado" : "falhou";
            ultimoDica = u.Erro ?? ultimo;
        }
        else if (serv != null)
        {
            ultimo = ResumoStatus.ServidoTexto(serv);
            ultimoDica = ResumoStatus.ServidoDetalhe(serv);
        }
        else if (u != null)
        {
            ultimo = "ok · " + Dur(u.Duracao);
            ultimoDica = ultimo;
        }
        else
        {
            ultimo = "—";
            ultimoDica = "—";
        }
        string Num(string k, int padrao) => (JsonAux.Num(p, k) ?? padrao).ToString();
        var porta = info.PortaOu(JsonAux.Num(p, "porta"));
        var java = JsonAux.Txt(p, "javaHome") is { } jh ? Base(jh) : JsonAux.Txt(cfg, "javaHome") is { } jg ? Base(jg) : "JAVA_HOME";
        (string Rotulo, string Valor, string? Dica)[] linhas = tipo switch
        {
            TipoPerfil.Java => [("Debug", Num("portaDebug", info.PortaDebugOu(null)), null), ("Java", java, null), ("Módulo", Base(JsonAux.Txt(p, "modulo")) is { Length: > 0 } m ? m : "—", null), ("Última compilação", ultimo, ultimoDica)],
            TipoPerfil.Zip => [("Debug", Num("portaDebug", info.PortaDebugOu(null)), null), ("Java", java, null), ("Versão", VersaoDe(pacote) is { Length: > 0 } vz ? vz : "—", null), ("Última extração", ultimo, ultimoDica)],
            TipoPerfil.War => [("HTTP", porta.ToString(), null), ("Debug", Num("portaDebug", info.PortaDebugOu(null)), null), ("Versão", VersoesWar(p), null), ("Última extração", ultimo, ultimoDica)],
            TipoPerfil.Npm => [("HTTP", porta.ToString(), null), ("Script", JsonAux.Txt(p, "script") ?? info.Script!, null), ("Node", JsonAux.Txt(p, "nodeHome") is { } nh ? Base(nh) : "PATH", null), ("Último build", ultimo, ultimoDica)],
            TipoPerfil.Comando => [("Pasta", Base(st?.Pasta) is { Length: > 0 } pcwd ? pcwd : "HOME", null), ("Shell", JsonAux.Txt(p, "shell") ?? "auto", null), ("Porta", JsonAux.Num(p, "porta")?.ToString() ?? "—", null), ("Última execução", UltimoComando(st?.Ultimo), null)],
            _ => [("HTTP", porta.ToString(), null), ("Shutdown", info.ShutdownOu(JsonAux.Num(p, "portaShutdown"), porta).ToString(), null), ("Debug", Num("portaDebug", info.PortaDebugOu(null)), null), ("Último build", ultimo, ultimoDica)],
        };
        PintarStats(linhas);
    }

    static string UltimoComando(Ultimo? u) => u == null ? "—"
        : u.Motivo == "timeout" ? "timeout"
        : u.Motivo == "auto-duracao" ? "auto-parado após duração"
        : u.Motivo == "usuario" ? "interrompida"
        : u.Ok ? "ok · " + Dur(u.Duracao)
        : "falhou" + (u.Codigo is int c ? " · " + c : "");

    static string VersoesWar(JsonObject p)
    {
        var l = (p["artefatos"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(a => JsonAux.Bool(a, "ativo", true)).Select(a => VersaoDe(JsonAux.Txt(a, "war"))).Where(v => v != "").Distinct().ToList();
        return l.Count > 0 ? string.Join(", ", l) : "—";
    }

    void PintarStats((string Rotulo, string Valor, string? Dica)[] linhas)
    {
        if (stats.Children.Count != linhas.Length)
        {
            stats.Children.Clear();
            foreach (var _ in linhas)
            {
                var sp = new StackPanel { Spacing = 6 };
                sp.Children.Add(Ui.Txt("", 12, "Mut"));
                sp.Children.Add(Ui.Txt("", 18, "Fg", FontWeight.Medium, mono: true));
                var c = Ui.Cartao(sp, 12, new Thickness(16, 14));
                c.Margin = new Thickness(6, 0);
                stats.Children.Add(c);
            }
        }
        for (var i = 0; i < linhas.Length; i++)
        {
            var sp = (StackPanel)((Border)stats.Children[i]).Child!;
            ((TextBlock)sp.Children[0]).Text = linhas[i].Rotulo;
            var v = (TextBlock)sp.Children[1];
            v.Text = linhas[i].Valor;
            ToolTip.SetTip(v, linhas[i].Dica ?? linhas[i].Valor);
        }
    }

    // ---------------------------------------------------------------- ações

    async void Executar(string a)
    {
        if (ocupado || atual == "" || ErroAtual != null) return;
        var def = CatalogoAcoes.Obter(a) ?? throw new ArgumentException("ação desconhecida: " + a);
        ocupado = true;
        Aviso(def.Verbo + "…", "busy");
        var nome = atual;
        var tipo = TipoAtual;
        try
        {
            if (def.SalvaAntes) Salvar();
            var r = await Task.Run(() => runner.Acao(nome, a));
            var texto = def.Mensagem(tipo.Info(), r.Copiados);
            if (r.Aviso != null) Aviso(texto + " — " + r.Aviso, "busy");
            else Aviso(texto, "on");
            if (def.AbreLog) EscolherAba("log");
        }
        catch (Exception e) { Aviso(e.Message, "err"); }
        ocupado = false;
        AtualizarStatus();
    }

    // ---------------------------------------------------------------- salvar

    void MarcarSujo()
    {
        if (preenchendo || atual == "" || ErroAtual != null) return;
        var alterado = true;
        try { alterado = !JsonNode.DeepEquals(Coletar(), PerfilCfg(atual)); }
        catch { /* enquanto o usuário digita um valor incompleto, continua pendente */ }
        if (sujo == alterado) return;
        sujo = alterado;
        PintarSujo();
    }

    void PintarSujo() => Ui.Mostrar(salvarBtn, sujo);

    /// <summary>Grava o perfil atual (validação + conferência de versão do perfis.json). Erro = exceção.</summary>
    void Salvar()
    {
        if (atual == "" || ErroAtual != null) return;
        var p = Coletar();
        versao = OperacoesPerfil.Salvar(atual, p, versao);   // valida, confere a versão e grava (arquivo intacto se recusar)
        Perfis[atual] = p;
        monitorConfig.RegistrarEstado(cfg, versao);
        DepoisDeSalvar(p);
        sujo = false;
        PintarSujo();
        PintarPerfis();
        PintarCabecalho();
    }

    void SalvarComAviso()
    {
        try { Salvar(); Aviso("salvo", "on"); }
        catch (Exception e) { Aviso(e.Message, "err"); }
    }

    // ---------------------------------------------------------------- criar, renomear, duplicar, excluir

    string ValidarNome(string n) =>
        !Config.NomeValido(n) ? NomePerfil.Mensagem
        : PerfilCfg(n) != null ? "Já existe um perfil " + n : "";

    static string IconeDe(TipoPerfil tipo) => tipo.Info().Icone;

    async Task<T> ComVeu<T>(Func<Task<T>> f)
    {
        veu.IsVisible = true;
        try { return await f(); }
        finally { veu.IsVisible = false; }
    }

    JsonObject NovoPerfil(TipoPerfil tipo) => OperacoesPerfil.Novo(tipo, cfg);

    // ---- caminhos pedidos ao criar (cada tipo pede só o que precisa; vazio = o padrão de Ajustes)

    string? Global(string k) => JsonAux.Txt(cfg, k);
    bool TemJavaPadrao => Global("javaHome") != null || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JAVA_HOME"));

    CampoDialogo CampoJava(string rotulo = "JDK (JAVA_HOME)") => new("javaHome", rotulo, "",
        Global("javaHome") is { } j ? "vazio = " + j : TemJavaPadrao ? "vazio = JAVA_HOME do sistema" : "pasta do JDK (com bin/java)",
        "Sem JDK? Eclipse Temurin é gratuito: adoptium.net", Pasta: true, Obrigatorio: !TemJavaPadrao);

    List<CampoDialogo> CamposNovo(TipoPerfil tipo) => tipo switch
    {
        TipoPerfil.Tomcat =>
        [
            new("tomcatHome", "Tomcat (CATALINA_HOME)", "", Global("tomcatHome") is { } t ? "vazio = " + t : "pasta do Tomcat (com bin/" + So.Catalina + ")",
                "Sem Tomcat? Baixe o zip/tar.gz em tomcat.apache.org e descompacte", Pasta: true, Obrigatorio: Global("tomcatHome") == null),
            CampoJava(),
            new("projetosDir", "Pasta dos projetos", "", Global("projetosDir") is { } d ? "vazio = " + d : "pasta com os repositórios Maven",
                null, Pasta: true, Obrigatorio: Global("projetosDir") == null),
        ],
        TipoPerfil.War =>
        [
            new("tomcatHome", "Tomcat (CATALINA_HOME)", "", Global("tomcatHome") is { } t2 ? "vazio = " + t2 : "pasta do Tomcat",
                null, Pasta: true, Obrigatorio: Global("tomcatHome") == null),
            CampoJava(),
        ],
        TipoPerfil.Java =>
        [
            new("modulo", "Módulo Maven", "", "pasta com o pom.xml da aplicação", null, Pasta: true, Obrigatorio: true),
            CampoJava("Java (JAVA_HOME)"),
        ],
        TipoPerfil.Zip =>
        [
            new("pacote", "Pacote (.zip ou .jar)", "", "arquivo do release", null, Arquivo: true, Extensoes: [".zip", ".jar"], Obrigatorio: true),
            CampoJava("Java (JAVA_HOME)"),
        ],
        TipoPerfil.Npm =>
        [
            new("pasta", "Pasta do projeto", "", "pasta com o package.json", null, Pasta: true, Obrigatorio: true),
            new("nodeHome", "Node.js", "", "vazio = node do PATH", "Sem Node? nodejs.org (versão LTS)", Pasta: true),
        ],
        TipoPerfil.Comando =>
        [
            new("comando", "Comando inicial", "", "ex.: dotnet run", "Depois você pode usar várias linhas na aba Comando.", Obrigatorio: true),
            new("pasta", "Pasta de execução", "", Global("projetosDir") is { } d ? "vazio = " + d : "vazio = HOME do usuário", null, Pasta: true),
        ],
        _ => [],
    };

    /// <summary>Confere os caminhos informados; vazio passa (usa o padrão).</summary>
    static void ValidarCaminhos(TipoPerfil tipo, IReadOnlyDictionary<string, string> v)
    {
        string? V(string k) => v.TryGetValue(k, out var s) && s != "" ? s : null;
        if (V("tomcatHome") is { } t && Ferramentas.Erro(Ferramenta.Tomcat, t) is { } et) throw new ErroRunner(et);
        if (V("javaHome") is { } j && Ferramentas.Erro(Ferramenta.Java, j) is { } ej) throw new ErroRunner(ej);
        if (V("projetosDir") is { } d && !Directory.Exists(d)) throw new ErroRunner("pasta não existe: " + d);
        if (V("modulo") is { } m && !File.Exists(Path.Combine(m, "pom.xml"))) throw new ErroRunner("sem pom.xml em " + m);
        if (V("pacote") is { } pc && !File.Exists(pc)) throw new ErroRunner("arquivo não existe: " + pc);
        if (V("pasta") is { } pa)
        {
            if (tipo == TipoPerfil.Npm && !File.Exists(Path.Combine(pa, "package.json"))) throw new ErroRunner("sem package.json em " + pa);
            if (tipo == TipoPerfil.Comando && !Directory.Exists(pa)) throw new ErroRunner("pasta não existe: " + pa);
        }
        if (V("nodeHome") is { } n && Ferramentas.Erro(Ferramenta.Node, n) is { } en) throw new ErroRunner(en);
    }

    async Task Criar(JsonObject p, string? titulo = null, string sugestao = "", bool pedirCaminhos = true)
    {
        var tipo = TipoDe(p);
        var extras = pedirCaminhos ? CamposNovo(tipo) : [];
        var (n, _) = await ComVeu(() => Dialogo.Nome(this, titulo ?? tipo.Info().TituloNovo,
            "O nome aparece na lateral, na bandeja e no pit up <nome>." + (extras.Count > 0 ? " Os caminhos dá para mudar depois nas abas do perfil." : ""),
            IconeDe(tipo), "Nome do perfil", sugestao, "Criar perfil",
            ValidarNome, (nome, valores) =>
            {
                ValidarCaminhos(tipo, valores);
                foreach (var (k, v) in valores) if (v != "") p[k] = v;
                // projeto npm: a pasta sugere o nome do script e do perfil não muda; Tomcat: a pasta de projetos fica no perfil
                versao = OperacoesPerfil.Criar(nome, p, versao);
                return Task.CompletedTask;
            }, extras));
        if (n == null) return;
        sujo = false;
        Carregar(n);
        EscolherAba(tipo.Info().AbaInicial);
    }

    async Task Renomear()
    {
        if (atual == "") return;
        if (!Estados.EstadoDe(StatusAtual).Livre) { Aviso("pare o " + atual + " antes de renomear", "err"); return; }
        if (sujo)
        {
            try { Salvar(); }
            catch (Exception e) { Aviso("não salvei " + atual + ": " + e.Message, "err"); return; }
        }
        var velho = atual;
        var lida = versao;
        var (n, _) = await ComVeu(() => Dialogo.Nome(this, "Renomear perfil", "A pasta do perfil (base do Tomcat ou cache) e o log vão junto.",
            IconeDe(TipoAtual), "Nome do perfil", velho, "Renomear", ValidarNome, (nome, _) =>
            {
                runner.Renomear(velho, nome, lida);
                return Task.CompletedTask;
            }));
        if (n == null) return;
        Aviso(velho + " agora é " + n, "on");
        Carregar(n);
    }

    async Task Duplicar()
    {
        JsonObject c;
        try { c = Coletar(); }
        catch (Exception e) { Aviso(e.Message, "err"); return; }
        c = OperacoesPerfil.PerfilDuplicado(cfg, c);
        await Criar(c, "Duplicar " + atual, atual + "-copia", pedirCaminhos: false);
    }

    async Task Excluir()
    {
        var alvo = atual;
        if (alvo == "") return;
        var ok = await ComVeu(() => Dialogo.Confirmar(this, "Excluir " + alvo + "?",
            "Sai do perfis.json (a versão anterior fica em perfis.json.bak). Por padrão a pasta da base é mantida.",
            "Excluir perfil",
            "Apagar também a pasta da base (bases/" + alvo + ")",
            apagarBase =>
            {
                runner.Remover(alvo, versao, apagarBase);
            }));
        if (!ok) return;
        sujo = false;
        Carregar(null);
    }

    // ---------------------------------------------------------------- menus

    void MenuMais()
    {
        var est = Estados.EstadoDe(StatusAtual);
        var livre = est.Livre;
        var m = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Item(string texto, Action a, bool ativo = true, bool perigo = false)
        {
            var mi = new MenuItem { Header = texto, IsEnabled = ativo };
            if (perigo) mi.Classes.Add("perigo");
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
        }
        var invalidoAtual = ErroAtual != null;
        Item("Salvar agora", SalvarComAviso, atual != "" && sujo);
        if (!invalidoAtual && TipoAtual.Info().TemBuild) Item("Build completo", () => Executar("build"), livre);
        if (!invalidoAtual && TipoAtual.Info().TemSync) Item("Sincronizar agora", () => Executar("sync"), !est.Build);
        Item(livre ? "Renomear perfil" : "Renomear perfil (pare antes)", () => _ = Renomear(), livre && atual != "");
        Item("Duplicar perfil", () => _ = Duplicar(), atual != "" && !invalidoAtual);
        Item("Recarregar do disco (F5)", Recarregar);
        m.Items.Add(new Separator());
        Item("Abrir a tela web", () => Proc.AbrirUrl("http://localhost:" + Instancia.Porta + "/"));
        Item("Ajustes…", () => Assistente.Abrir(bandeja, primeiraVez: false));
        m.Items.Add(new Separator());
        Item("Excluir perfil", () => _ = Excluir(), atual != "", true);
        Item("Parar e sair do Pitstop", () => _ = bandeja.Sair());
        m.ShowAt(maisBtn);
    }

    void MenuNovo(Control alvo)
    {
        var m = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        m.Items.Add(new MenuItem { Header = Ui.Rotulo("Novo perfil"), IsEnabled = false });
        var detectar = new MenuItem { Header = "Detectar projeto pela pasta…" };
        detectar.Click += async (_, _) =>
        {
            try
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Escolha a pasta do projeto"
                });
                var pasta = r.FirstOrDefault()?.TryGetLocalPath();
                if (pasta == null) return;
                var inspecao = await Task.Run(() => InspecaoProjeto.Inspecionar(pasta));
                var novo = await Task.Run(() => OperacoesPerfil.PerfilDeProjeto(inspecao, cfg));
                await Criar(novo, "Novo projeto identificado", inspecao.Nome, pedirCaminhos: false);
            }
            catch (Exception ex) { Aviso("não consegui detectar o projeto: " + ex.Message, "err"); }
        };
        m.Items.Add(detectar);
        m.Items.Add(new Separator());
        foreach (var info in Tipos.Todos)
        {
            var g = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            g.Children.Add(Ui.IconeTipo(info.Icone));
            var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            tx.Children.Add(Ui.Txt(info.Nome, 14, "Fg", FontWeight.SemiBold));
            tx.Children.Add(Ui.Txt(info.Descricao, 12, "Mut"));
            g.Children.Add(tx);
            var mi = new MenuItem { Header = g, MinWidth = 320 };
            var t = info.Tipo;
            mi.Click += (_, _) => _ = Criar(NovoPerfil(t));
            m.Items.Add(mi);
        }
        m.ShowAt(alvo);
    }

    // ---------------------------------------------------------------- aviso (toast)

    /// <summary>Canto inferior direito; some em 4 s (erro fica até o próximo aviso). busy · on · err.</summary>
    void Aviso(string texto, string cls)
    {
        toastTxt.Text = texto;
        Ui.PintarPonto(toastPonto, cls switch { "on" => "noar", "err" => "erro", _ => "ocupado" });
        toast.IsVisible = true;
        toastRelogio.Stop();
        if (cls != "err") toastRelogio.Start();
    }

    /// <summary>Ajustes gravados (assistente): relê a config para os padrões aparecerem nos campos.</summary>
    public void AjustesMudaram() => Carregar(atual == "" ? null : atual);
}
