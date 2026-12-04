using System.Text;

namespace Pitstop;

/// <summary>
/// Registro de falhas que o runner contorna (arquivo que não apagou, leitura que virou "vazio") em logs/pitstop.log.
/// É o único escritor desse arquivo (a janela chama <see cref="Registrar"/> pelo <c>Registro.Erro</c>): uma trava só.
/// Nunca lança: registrar não pode piorar a falha. A mesma mensagem não entra de novo em menos de 5 minutos
/// (guardada por mensagem, então duas falhas alternadas, como dois perfis com pit.pid ilegível, não enchem o arquivo).
/// </summary>
public static class Diag
{
    static readonly TimeSpan Janela = TimeSpan.FromMinutes(5);
    static readonly object Trava = new();
    static readonly Dictionary<string, DateTime> Vistas = new();

    public static void Aviso(string onde, Exception e) =>
        Registrar("[aviso] " + onde + ": " + e.GetType().Name + ": " + e.Message);

    public static void Registrar(string texto)
    {
        try
        {
            texto = texto.Trim();
            var agora = DateTime.Now;
            lock (Trava)
            {
                if (Vistas.TryGetValue(texto, out var quando) && agora - quando < Janela) return;
                foreach (var velha in Vistas.Where(kv => agora - kv.Value >= Janela).Select(kv => kv.Key).ToList())
                    Vistas.Remove(velha);
                Vistas[texto] = agora;
                Directory.CreateDirectory(Raiz.Logs);
                // ReadWrite: a janela e o CLI são processos distintos escrevendo no mesmo arquivo
                using var fs = new FileStream(Path.Combine(Raiz.Logs, "pitstop.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var linha = Encoding.UTF8.GetBytes($"{agora:yyyy-MM-dd HH:mm:ss} {texto}{Environment.NewLine}");
                fs.Write(linha, 0, linha.Length);
            }
        }
        catch (Exception) { /* sem onde registrar (disco cheio, sem permissão): o chamador já contornou a falha original */ }
    }

    /// <summary>Últimas linhas do arquivo; arquivo ausente ou ilegível = vazio (a falha de leitura é registrada).</summary>
    public static IEnumerable<string> LerFim(string? arquivo, int maxLinhas)
    {
        if (arquivo == null) return [];
        try
        {
            // FileShare.ReadWrite: lê também enquanto outro processo grava (o log de um perfil iniciado com --detach)
            using var fs = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var fila = new Queue<string>(Math.Min(maxLinhas, 1024));
            while (sr.ReadLine() is { } linha)
            {
                if (fila.Count >= maxLinhas) fila.Dequeue();
                fila.Enqueue(linha);
            }
            return fila.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Aviso("leitura do log " + arquivo, e);
            return [];
        }
    }
}
