namespace Pitstop;

/// <summary>
/// Registro de falhas que o runner contorna (arquivo que não apagou, leitura que virou "vazio"): grava em
/// logs/pitstop.log, o mesmo arquivo do <c>Registro.Erro</c> da janela. Nunca lança: registrar não pode piorar a falha.
/// Repetição idêntica em menos de 5 minutos é ignorada (um laço de status não enche o arquivo).
/// </summary>
public static class Diag
{
    static readonly object Trava = new();
    static string ultimo = "";
    static DateTime em = DateTime.MinValue;

    public static void Aviso(string onde, Exception e)
    {
        try
        {
            var txt = onde + ": " + e.GetType().Name + ": " + e.Message;
            lock (Trava)
            {
                if (txt == ultimo && (DateTime.Now - em).TotalMinutes < 5) return;
                ultimo = txt;
                em = DateTime.Now;
                Directory.CreateDirectory(Raiz.Logs);
                File.AppendAllText(Path.Combine(Raiz.Logs, "pitstop.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [aviso] {txt}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* sem onde registrar (disco cheio, sem permissão): o chamador já contornou a falha original */ }
    }

    /// <summary>Últimas linhas do arquivo; arquivo ausente ou ilegível = vazio (a falha de leitura é registrada).</summary>
    public static IEnumerable<string> LerFim(string? arquivo, int maxLinhas)
    {
        if (arquivo == null) return [];
        try { return File.ReadLines(arquivo).TakeLast(maxLinhas).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Aviso("leitura do log " + arquivo, e);
            return [];
        }
    }
}
