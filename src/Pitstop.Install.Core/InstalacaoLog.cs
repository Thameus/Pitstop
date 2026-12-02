using System.Text;

namespace Pitstop.Install;

public static class InstalacaoLog
{
    /// <summary>Persistente fora da instalação e do diretório de downloads, inclusive quando ocorre falha.</summary>
    public static string Arquivo => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Pitstop", "updates", "updater.log");

    public static void Registrar(string texto)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Arquivo)!);
            File.AppendAllText(Arquivo,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [PID " + Environment.ProcessId + "] " +
                texto + Environment.NewLine, new UTF8Encoding(false));
        }
        catch
        {
            // O log nunca deve derrubar a atualização.
        }
    }
}
