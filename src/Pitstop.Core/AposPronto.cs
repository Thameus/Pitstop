using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>
/// Execução do gancho opcional <c>aposPronto</c> de um perfil: dispara uma única vez após o perfil atingir o estado
/// pronto, encaminha stdout/stderr para o log do perfil, aplica prazo limite e encerra toda a árvore de processos em
/// caso de timeout ou parada do perfil, sem jamais derrubar o serviço principal.
/// </summary>
public static class AposPronto
{
    static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]");

    /// <summary>Diretório de trabalho adequado ao tipo do perfil (com fallback garantido para <see cref="Raiz.Dir"/>).</summary>
    public static string PastaDe(Perfil p, string? trabalho = null)
    {
        var candidata = p.Tipo switch
        {
            TipoPerfil.Zip => !string.IsNullOrWhiteSpace(trabalho) && Directory.Exists(trabalho) ? trabalho : p.Cache,
            TipoPerfil.Java => !string.IsNullOrWhiteSpace(p.Trabalho) && Directory.Exists(p.Trabalho) ? p.Trabalho
                : !string.IsNullOrWhiteSpace(p.Modulo) && Directory.Exists(p.Modulo) ? p.Modulo
                : p.Cache,
            TipoPerfil.Npm or TipoPerfil.Comando => !string.IsNullOrWhiteSpace(p.Pasta) && Directory.Exists(p.Pasta) ? p.Pasta : p.Cache,
            _ => !string.IsNullOrWhiteSpace(p.Base) && Directory.Exists(p.Base) ? p.Base : Raiz.Dir,
        };
        return !string.IsNullOrWhiteSpace(candidata) && Directory.Exists(candidata) ? candidata : Raiz.Dir;
    }

    /// <summary>Variáveis de ambiente de contexto do perfil para o comando <c>aposPronto</c> (sem segredos).</summary>
    public static IReadOnlyDictionary<string, string> AmbienteDe(Perfil p)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PIT_PERFIL"] = p.Nome,
        };
        if (!string.IsNullOrWhiteSpace(p.Base)) env["PIT_BASE"] = p.Base;
        if (p.Porta > 0) env["PIT_PORTA"] = p.Porta.ToString();
        if (!string.IsNullOrWhiteSpace(p.Url)) env["PIT_URL"] = p.Url;
        if (!string.IsNullOrWhiteSpace(p.JavaHome)) env["JAVA_HOME"] = p.JavaHome;
        return env;
    }

    /// <summary>
    /// Executa o comando <paramref name="comando"/> redirecionando stdout/stderr para <paramref name="log"/>.
    /// Nunca propaga exceção: qualquer falha, timeout ou cancelamento é registrado no log do perfil.
    /// </summary>
    internal static async Task Executar(
        string comando,
        string cwd,
        IReadOnlyDictionary<string, string>? envExtras,
        Action<string> log,
        Action<int, bool> encerrarProcesso,
        Func<Process?, bool>? aoRegistrarProcesso,
        CancellationToken cancelamento,
        TimeSpan? timeout = null)
    {
        var cmd = (comando ?? "").Trim();
        if (cmd == "") return;
        if (cancelamento.IsCancellationRequested) return;

        var pasta = !string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd) ? cwd : Raiz.Dir;
        var limite = timeout ?? Tempos.TimeoutAposPronto;
        var t0 = Agora.Ms;
        Process? proc = null;

        try
        {
            log("[pit] aposPronto: " + cmd);
            var psi = So.Linha(cmd, pasta, redirecionar: true, Encoding.UTF8);
            if (envExtras != null)
                foreach (var (k, v) in envExtras)
                    psi.Environment[k] = v;

            proc = Proc.Disparar(psi);
            var aceito = aoRegistrarProcesso?.Invoke(proc) ?? true;
            if (!aceito || cancelamento.IsCancellationRequested)
            {
                EncerrarSeguro(proc, encerrarProcesso);
                log("[pit] aposPronto cancelado (perfil encerrado)");
                return;
            }

            var leituraOut = EncaminharFluxo(proc.StandardOutput, log);
            var leituraErr = EncaminharFluxo(proc.StandardError, log);

            using var timeoutCts = new CancellationTokenSource(limite);
            using var combinado = CancellationTokenSource.CreateLinkedTokenSource(cancelamento, timeoutCts.Token);
            try
            {
                await proc.WaitForExitAsync(combinado.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                EncerrarSeguro(proc, encerrarProcesso);
                try { await Task.WhenAny(Task.WhenAll(leituraOut, leituraErr), Task.Delay(500)).ConfigureAwait(false); }
                catch { /* melhor esforço para drenar últimas linhas */ }

                if (cancelamento.IsCancellationRequested)
                {
                    log("[pit] aposPronto cancelado (perfil encerrado)");
                }
                else
                {
                    var seg = Math.Max(1, (int)Math.Round(limite.TotalSeconds));
                    log($"[pit] ERRO aposPronto excedeu o tempo limite ({seg}s) e foi encerrado");
                }
                return;
            }

            await Task.WhenAll(leituraOut, leituraErr).ConfigureAwait(false);
            var duracao = Agora.Duracao(Agora.Ms - t0);
            if (proc.ExitCode == 0)
                log("[pit] aposPronto concluído em " + duracao);
            else
                log($"[pit] ERRO aposPronto falhou (código {proc.ExitCode}) em {duracao}");
        }
        catch (Exception ex)
        {
            log("[pit] ERRO aposPronto: " + ex.Message);
        }
        finally
        {
            aoRegistrarProcesso?.Invoke(null);
            proc?.Dispose();
        }
    }

    static async Task EncaminharFluxo(StreamReader leitor, Action<string> log)
    {
        try
        {
            while (await leitor.ReadLineAsync().ConfigureAwait(false) is { } linha)
            {
                if (linha.Contains('\x1B')) linha = Ansi.Replace(linha, "");
                log("[pit] aposPronto | " + linha);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // processo encerrado durante leitura
        }
    }

    static void EncerrarSeguro(Process proc, Action<int, bool> encerrarProcesso)
    {
        try
        {
            if (!proc.HasExited) encerrarProcesso(proc.Id, true);
        }
        catch (Exception ex) when (So.FalhaDeProcesso(ex) || ex is ObjectDisposedException)
        {
            // processo já terminou
        }
    }
}
