using System.Text.Json.Nodes;

namespace Pitstop;

/// <summary>Gatilho que originou a verificação de recarregamento do <c>perfis.json</c>.</summary>
public enum MotivoRecarga
{
    Manual,
    AbrirBandeja,
    Periodico,
    AntesDeFechar,
}

/// <summary>Decisão tomada pelo <see cref="MonitorConfig"/> para a superfície desktop aplicar.</summary>
public enum AcaoRecarga
{
    Nenhuma,
    Recarregar,
    AdiadaPorEdicaoLocal,
    ErroLeitura,
}

/// <summary>Resultado da avaliação de recarregamento do <c>perfis.json</c>.</summary>
public sealed class ResultadoRecarga
{
    public required AcaoRecarga Acao { get; init; }
    public required MotivoRecarga Motivo { get; init; }
    public JsonObject? Config { get; init; }
    public string Versao { get; init; } = "";
    public string PerfilSelecionado { get; init; } = "";
    public bool SemPerfis { get; init; }
    public bool AtualizarEditor { get; init; }
    public bool ReconectarLog { get; init; }
    public bool RecuperouDeErro { get; init; }
    public bool Notificar { get; init; }
    public string? Mensagem { get; init; }
    public string? ClasseAviso { get; init; }
    public Exception? Excecao { get; init; }
}

/// <summary>
/// Coordena a detecção de alterações externas em <c>perfis.json</c> via <see cref="Config.Versao"/>,
/// classifica o impacto para a janela desktop (no-op, apenas lateral/cabeçalho, editor ou troca de perfil),
/// protege edições locais não salvas (<c>sujo</c>) e deduplica avisos de conflito e erro de leitura.
/// </summary>
public sealed class MonitorConfig
{
    static readonly string[] ChavesGlobais =
        ["tomcatHome", "javaHome", "mavenHome", "nodeHome", "basesDir", "projetosDir"];

    readonly object trava = new();
    JsonObject? ultimoCfg;
    string versaoConhecida = "";
    long geracao;
    string? versaoConflitoAvisada;
    (string Versao, string Mensagem)? erroAvisado;
    bool tinhaErroLeitura;

    /// <summary>Snapshot obtido fora da UI thread (<see cref="LerSeNecessario"/>) para avaliação segura na UI thread.</summary>
    public readonly record struct LeituraDisco(
        long GeracaoBase,
        string VersaoDisco,
        bool Leu,
        JsonObject? Config,
        Exception? Erro);

    /// <summary>Versão conhecida atualmente em memória (para diagnóstico/testes).</summary>
    public string VersaoConhecida { get { lock (trava) return versaoConhecida; } }

    /// <summary>Registra o estado atual já carregado ou salvo pela superfície, limpando avisos pendentes.</summary>
    public void RegistrarEstado(JsonObject cfg, string versao)
    {
        var copia = (JsonObject)cfg.DeepClone();
        lock (trava)
        {
            ultimoCfg = copia;
            versaoConhecida = versao;
            geracao++;
            versaoConflitoAvisada = null;
            erroAvisado = null;
            tinhaErroLeitura = false;
        }
    }

    /// <summary>Registra uma falha inicial de leitura para permitir aviso de recuperação quando o arquivo voltar a ser válido.</summary>
    public void RegistrarErro(string versaoDisco, string mensagem)
    {
        lock (trava)
        {
            tinhaErroLeitura = true;
            erroAvisado = (versaoDisco, mensagem);
        }
    }

    /// <summary>
    /// Executa apenas o I/O de disco (seguro para rodar em <see cref="Task.Run"/> sem tocar o estado da UI).
    /// Quando a versão não mudou e não há erro pendente, não parseia o JSON.
    /// </summary>
    public LeituraDisco LerSeNecessario(MotivoRecarga motivo, bool apenasVersao = false)
    {
        long geracaoBase;
        string conhecida;
        bool emErro;
        lock (trava)
        {
            geracaoBase = geracao;
            conhecida = versaoConhecida;
            emErro = tinhaErroLeitura;
        }

        string versaoDisco;
        try
        {
            versaoDisco = Config.Versao();
        }
        catch (Exception ex)
        {
            return new LeituraDisco(geracaoBase, "", Leu: true, null, ex);
        }

        var precisaLer = motivo == MotivoRecarga.Manual || emErro || !string.Equals(versaoDisco, conhecida, StringComparison.Ordinal);
        if (!precisaLer || (apenasVersao && motivo != MotivoRecarga.Manual))
            return new LeituraDisco(geracaoBase, versaoDisco, Leu: false, null, null);

        try
        {
            var lido = Config.Ler();
            var versaoLida = Config.VersaoDe(lido) ?? versaoDisco;
            return new LeituraDisco(geracaoBase, versaoLida, Leu: true, lido, null);
        }
        catch (Exception ex)
        {
            return new LeituraDisco(geracaoBase, versaoDisco, Leu: true, null, ex);
        }
    }

    /// <summary>Verificação síncrona completa (para F5 manual, fechamento da janela e testes automatizados).</summary>
    public ResultadoRecarga Verificar(
        MotivoRecarga motivo,
        string? perfilAtual,
        bool sujo,
        bool ocupadoOuDialogo,
        bool logConectado)
    {
        if (motivo != MotivoRecarga.Manual && ocupadoOuDialogo)
            return Nenhuma(motivo);

        var leitura = LerSeNecessario(motivo, apenasVersao: motivo != MotivoRecarga.Manual && sujo);
        return AplicarLeitura(leitura, motivo, perfilAtual, sujo, ocupadoOuDialogo, logConectado);
    }

    /// <summary>
    /// Avalia na thread da UI o resultado de <see cref="LerSeNecessario"/>, revalidando <paramref name="sujo"/>,
    /// <paramref name="ocupadoOuDialogo"/> e concorrência com gravações locais ocorridas durante o <c>await</c>.
    /// </summary>
    public ResultadoRecarga AplicarLeitura(
        LeituraDisco leitura,
        MotivoRecarga motivo,
        string? perfilAtual,
        bool sujo,
        bool ocupadoOuDialogo,
        bool logConectado)
    {
        if (motivo != MotivoRecarga.Manual && ocupadoOuDialogo)
            return Nenhuma(motivo);

        // Proteção contra corrida: se uma ação local (Salvar/Criar/Renomear/Excluir/F5) mudou a geração durante o Task.Run, descarta leitura antiga.
        lock (trava)
        {
            if (motivo != MotivoRecarga.Manual && leitura.GeracaoBase != geracao)
                return Nenhuma(motivo);
        }

        // Recarga automática com edição local não salva: nunca sobrescreve nem altera versaoConhecida.
        if (motivo != MotivoRecarga.Manual && sujo)
        {
            lock (trava)
            {
                if (string.Equals(leitura.VersaoDisco, versaoConhecida, StringComparison.Ordinal))
                {
                    versaoConflitoAvisada = null;
                    return Nenhuma(motivo);
                }
                var notificarConflito = motivo is MotivoRecarga.Periodico or MotivoRecarga.AbrirBandeja &&
                    !string.Equals(versaoConflitoAvisada, leitura.VersaoDisco, StringComparison.Ordinal);
                if (notificarConflito) versaoConflitoAvisada = leitura.VersaoDisco;
                return new ResultadoRecarga
                {
                    Acao = AcaoRecarga.AdiadaPorEdicaoLocal,
                    Motivo = motivo,
                    Versao = versaoConhecida,
                    Notificar = notificarConflito,
                    Mensagem = notificarConflito
                        ? "perfis.json mudou fora da janela — salve ou pressione F5 para recarregar"
                        : null,
                    ClasseAviso = notificarConflito ? "busy" : null,
                };
            }
        }

        // Se só lemos a versão antes (ex.: sujo era true antes do await e foi desfeito durante o await), lê o arquivo agora se necessário.
        if (!leitura.Leu)
        {
            bool precisaLerAgora;
            lock (trava)
                precisaLerAgora = motivo == MotivoRecarga.Manual || tinhaErroLeitura ||
                    !string.Equals(leitura.VersaoDisco, versaoConhecida, StringComparison.Ordinal);
            if (!precisaLerAgora) return Nenhuma(motivo);
            leitura = LerSeNecessario(motivo, apenasVersao: false);
        }

        if (leitura.Erro != null || leitura.Config == null)
        {
            var ex = leitura.Erro ?? new ErroRunner("config inválida: " + Config.Arquivo);
            var msg = "não li o perfis.json: " + ex.Message;
            var chave = (leitura.VersaoDisco, ex.Message);
            bool notificarErro;
            lock (trava)
            {
                tinhaErroLeitura = true;
                if (motivo == MotivoRecarga.Manual)
                {
                    erroAvisado = chave;
                    notificarErro = true;
                }
                else if (motivo == MotivoRecarga.AntesDeFechar)
                {
                    notificarErro = false;
                }
                else
                {
                    notificarErro = erroAvisado == null || erroAvisado.Value != chave;
                    if (notificarErro) erroAvisado = chave;
                }
            }
            return new ResultadoRecarga
            {
                Acao = AcaoRecarga.ErroLeitura,
                Motivo = motivo,
                Versao = leitura.VersaoDisco,
                Notificar = notificarErro,
                Mensagem = msg,
                ClasseAviso = "err",
                Excecao = ex,
            };
        }

        var novaCfg = leitura.Config;
        var novaVersao = Config.VersaoDe(novaCfg) ?? leitura.VersaoDisco;
        var nomes = Config.NomesPerfis(novaCfg).ToList();
        var atualNorm = perfilAtual ?? "";

        JsonObject? anterior;
        bool recuperou;
        lock (trava)
        {
            anterior = ultimoCfg;
            recuperou = tinhaErroLeitura;
            ultimoCfg = (JsonObject)novaCfg.DeepClone();
            versaoConhecida = novaVersao;
            geracao++;
            versaoConflitoAvisada = null;
            erroAvisado = null;
            tinhaErroLeitura = false;
        }

        var notificar = motivo == MotivoRecarga.Manual ||
            (recuperou && motivo is MotivoRecarga.Periodico or MotivoRecarga.AbrirBandeja);
        var mensagem = motivo == MotivoRecarga.Manual ? "recarregado do disco"
            : notificar ? "perfis.json recarregado"
            : null;
        var classe = notificar ? "on" : null;

        if (nomes.Count == 0)
        {
            return new ResultadoRecarga
            {
                Acao = AcaoRecarga.Recarregar,
                Motivo = motivo,
                Config = novaCfg,
                Versao = novaVersao,
                PerfilSelecionado = "",
                SemPerfis = true,
                AtualizarEditor = false,
                ReconectarLog = false,
                RecuperouDeErro = recuperou,
                Notificar = notificar,
                Mensagem = mensagem,
                ClasseAviso = classe,
            };
        }

        var mantemAtual = atualNorm != "" && nomes.Contains(atualNorm);
        var selecionado = mantemAtual ? atualNorm : nomes[0];
        bool atualizarEditor;
        bool reconectarLog;

        if (motivo == MotivoRecarga.Manual)
        {
            atualizarEditor = true;
            reconectarLog = true;
        }
        else if (!mantemAtual)
        {
            atualizarEditor = true;
            reconectarLog = true;
        }
        else
        {
            var mudouAtual = !GlobaisIguais(anterior, novaCfg) || !PerfilAtualIgual(anterior, novaCfg, selecionado);
            atualizarEditor = mudouAtual;
            reconectarLog = !logConectado;
        }

        return new ResultadoRecarga
        {
            Acao = AcaoRecarga.Recarregar,
            Motivo = motivo,
            Config = novaCfg,
            Versao = novaVersao,
            PerfilSelecionado = selecionado,
            SemPerfis = false,
            AtualizarEditor = atualizarEditor,
            ReconectarLog = reconectarLog,
            RecuperouDeErro = recuperou,
            Notificar = notificar,
            Mensagem = mensagem,
            ClasseAviso = classe,
        };
    }

    static ResultadoRecarga Nenhuma(MotivoRecarga motivo) => new()
    {
        Acao = AcaoRecarga.Nenhuma,
        Motivo = motivo,
    };

    static bool GlobaisIguais(JsonObject? anterior, JsonObject nova)
    {
        if (anterior == null) return false;
        foreach (var k in ChavesGlobais)
            if (!string.Equals(JsonAux.Txt(anterior, k), JsonAux.Txt(nova, k), StringComparison.Ordinal))
                return false;
        return true;
    }

    static bool PerfilAtualIgual(JsonObject? anterior, JsonObject nova, string nome)
    {
        if (anterior == null) return false;
        var pAnt = (anterior["perfis"] as JsonObject)?[nome];
        var pNov = (nova["perfis"] as JsonObject)?[nome];
        return pAnt != null && pNov != null && JsonNode.DeepEquals(pAnt, pNov);
    }
}
