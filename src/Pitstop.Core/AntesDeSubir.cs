using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Pitstop;

/// <summary>
/// Executa o comando opcional <c>antesDeSubir</c> de um perfil antes de iniciar o serviço.
/// Código de saída 0 libera a subida; código diferente de 0, falha ao iniciar, timeout ou cancelamento
/// bloqueiam a subida com <see cref="ErroRunner"/> contendo o motivo e a saída capturada.
/// </summary>
public static class AntesDeSubir
{
    const int MaxLinhasErro = 10;
    const int MaxCaracteresErro = 500;
    static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]");

    /// <summary>Diretório de trabalho adequado ao tipo do perfil, com fallback garantido para <see cref="Raiz.Dir"/>.</summary>
    public static string PastaDe(Perfil p)
    {
        string? candidata = p.Tipo switch
        {
            TipoPerfil.Java => Existe(p.Trabalho) ?? Existe(p.Modulo),
            TipoPerfil.Npm or TipoPerfil.Comando => Existe(p.Pasta),
            TipoPerfil.Tomcat or TipoPerfil.War => Existe(p.Base) ?? p.Artefatos.Select(a => Existe(a.Repo)).FirstOrDefault(x => x != null),
            TipoPerfil.Zip => Existe(string.IsNullOrWhiteSpace(p.Pacote) ? null : Path.GetDirectoryName(p.Pacote)) ?? Existe(p.Cache),
            _ => null,
        };
        return candidata != null && Directory.Exists(candidata) ? candidata : Raiz.Dir;
    }

    static string? Existe(string? pasta) =>
        !string.IsNullOrWhiteSpace(pasta) && Directory.Exists(pasta) ? pasta : null;

    /// <summary>Variáveis de contexto seguras expostas ao comando <c>antesDeSubir</c> (nunca inclui segredos).</summary>
    public static Dictionary<string, string> AmbienteDe(Perfil p)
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
    /// Executa <see cref="Perfil.AntesDeSubir"/> quando preenchido. Encaminha stdout/stderr (sem ANSI) para
    /// <paramref name="log"/> e encerra toda a árvore do processo em timeout ou cancelamento.
    /// </summary>
    public static async Task Executar(
        Perfil p,
        Action<string> log,
        Action<int, bool> encerrarProcesso,
        Action<Process?>? aoRegistrarProcesso,
        CancellationToken cancelamento,
        TimeSpan? timeout = null)
    {
        var comando = p.AntesDeSubir.Trim();
        if (comando.Length == 0) return;
        if (comando.Contains('\r') || comando.Contains('\n'))
            throw new ErroRunner("antesDeSubir deve ser um comando de linha única (para vários passos, chame um script)");
        if (cancelamento.IsCancellationRequested)
            throw new ErroRunner("subida cancelada durante antesDeSubir") { Cancelado = true };

        var cwd = PastaDe(p);
        log("[pit] antesDeSubir: " + comando);
        var psi = So.Linha(comando, cwd, redirecionar: true, Encoding.UTF8);
        foreach (var (k, v) in AmbienteDe(p)) psi.Environment[k] = v;

        var prazo = timeout ?? Tempos.TimeoutAntesDeSubir;
        var t0 = Agora.Ms;
        var proc = Proc.Disparar(psi);
        var travaSaida = new object();
        var linhasStderr = new List<string>();
        var linhasStdout = new List<string>();

        try
        {
            aoRegistrarProcesso?.Invoke(proc);
            if (cancelamento.IsCancellationRequested)
            {
                EncerrarSeguro(proc, encerrarProcesso);
                log("[pit] antesDeSubir cancelado");
                throw new ErroRunner("subida cancelada durante antesDeSubir") { Cancelado = true };
            }

            var leituraOut = LerFluxo(proc.StandardOutput, linhasStdout, travaSaida, log);
            var leituraErr = LerFluxo(proc.StandardError, linhasStderr, travaSaida, log);

            using var ctsTimeout = new CancellationTokenSource(prazo);
            using var vinculado = CancellationTokenSource.CreateLinkedTokenSource(cancelamento, ctsTimeout.Token);
            try
            {
                await proc.WaitForExitAsync(vinculado.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                EncerrarSeguro(proc, encerrarProcesso);
                await DrenarSeguro(leituraOut, leituraErr, 500).ConfigureAwait(false);
                if (cancelamento.IsCancellationRequested)
                {
                    log("[pit] antesDeSubir cancelado");
                    throw new ErroRunner("subida cancelada durante antesDeSubir") { Cancelado = true };
                }
                var seg = Math.Max(1, (int)Math.Ceiling(prazo.TotalSeconds));
                var detalheTimeout = FormatarDetalhe(linhasStderr, linhasStdout, travaSaida);
                log($"[pit] antesDeSubir excedeu o tempo limite ({seg}s) e foi encerrado");
                throw new ErroRunner($"antesDeSubir excedeu o tempo limite ({seg}s) e foi encerrado{detalheTimeout}");
            }

            await DrenarSeguro(leituraOut, leituraErr, 1500).ConfigureAwait(false);
            var codigo = proc.ExitCode;
            if (codigo == 0)
            {
                log("[pit] antesDeSubir ok em " + Agora.Duracao(Agora.Ms - t0));
                return;
            }

            var detalhe = FormatarDetalhe(linhasStderr, linhasStdout, travaSaida);
            throw new ErroRunner($"antesDeSubir impediu a subida (código {codigo}){detalhe}");
        }
        finally
        {
            aoRegistrarProcesso?.Invoke(null);
            try { proc.Dispose(); }
            catch { /* processo já encerrado ou descartado */ }
        }
    }

    static async Task LerFluxo(StreamReader leitor, List<string> destino, object trava, Action<string> log)
    {
        try
        {
            while (await leitor.ReadLineAsync().ConfigureAwait(false) is { } linha)
            {
                if (linha.Contains('\x1B')) linha = Ansi.Replace(linha, "");
                var limpa = linha.Trim();
                if (limpa.Length == 0) continue;
                log("[pit] antesDeSubir | " + limpa);
                lock (trava)
                {
                    if (destino.Count < MaxLinhasErro * 2) destino.Add(limpa);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            /* fluxo encerrado ao finalizar ou matar o processo */
        }
    }

    static async Task DrenarSeguro(Task leituraOut, Task leituraErr, int limiteMs)
    {
        try
        {
            await Task.WhenAny(Task.WhenAll(leituraOut, leituraErr), Task.Delay(limiteMs)).ConfigureAwait(false);
        }
        catch { /* leitura encerrada */ }
    }

    static void EncerrarSeguro(Process proc, Action<int, bool> encerrarProcesso)
    {
        try
        {
            if (!proc.HasExited) encerrarProcesso(proc.Id, true);
        }
        catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* processo já saiu */ }
    }

    static string FormatarDetalhe(List<string> stderr, List<string> stdout, object trava)
    {
        var escolhidas = new List<string>(MaxLinhasErro);
        lock (trava)
        {
            foreach (var l in stderr)
            {
                if (escolhidas.Count >= MaxLinhasErro) break;
                escolhidas.Add(l);
            }
            foreach (var l in stdout)
            {
                if (escolhidas.Count >= MaxLinhasErro) break;
                escolhidas.Add(l);
            }
        }
        if (escolhidas.Count == 0) return "";
        var texto = string.Join(" | ", escolhidas);
        if (texto.Length > MaxCaracteresErro)
            texto = texto[..(MaxCaracteresErro - 1)].TrimEnd() + "…";
        return ": " + texto;
    }
}
