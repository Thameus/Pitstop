using System.Diagnostics;
using System.Runtime.Versioning;

namespace Pitstop.Install;

/// <summary>Atualização de uma instalação existente. É o único caminho usado tanto por
/// Pitstop.Updater.exe quanto por Pitstop-Setup.exe --update, então os dois produzem a mesma instalação.</summary>
public static class Atualizacao
{
    /// <param name="destino">Raiz da instalação (já normalizada).</param>
    /// <param name="extrairPara">Extrai o payload (zip) numa pasta vazia; quem chama decide a origem do zip.</param>
    /// <param name="pidPai">PID do Pitstop a aguardar encerrar (texto; vazio/inválido ignora).</param>
    /// <param name="reiniciar">Abre o Pitstop depois de atualizar.</param>
    [SupportedOSPlatform("windows")]
    public static void Executar(string destino, Action<string> extrairPara, string? pidPai, bool reiniciar)
    {
        // Defesa em profundidade: mesmo iniciado a partir de <raiz>\app, sai da árvore que será renomeada.
        Environment.CurrentDirectory = Path.GetTempPath();

        using var bloqueio = BloqueioAtualizacao.Adquirir(destino);
        if (!Directory.Exists(destino))
            throw new DirectoryNotFoundException("Instalação do Pitstop não encontrada: " + destino);

        var trabalho = Path.Combine(Path.GetTempPath(), "Pitstop", "apply", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(trabalho);
        try
        {
            // Extrai e valida a estrutura antes de esperar/parar a instalação antiga.
            extrairPara(trabalho);
            var origem = PacoteLayout.EncontrarRaizPayload(trabalho);

            if (!string.IsNullOrWhiteSpace(pidPai) && int.TryParse(pidPai, out var pid) &&
                pid > 0 && pid != Environment.ProcessId)
                Bloqueadores.EsperarProcesso(pid);

            Bloqueadores.Aguardar(destino);
            TrocaTransacional.Aplicar(origem, destino, trabalho);
            RegistroInstalacao.Atualizar(destino);
        }
        finally
        {
            try { if (Directory.Exists(trabalho)) Directory.Delete(trabalho, true); } catch { }
        }

        if (reiniciar) Reiniciar(destino);
    }

    public static void Reiniciar(string destino)
    {
        var exe = PacoteLayout.Caminho(destino, PacoteLayout.ExecutavelPrincipal);
        var appDir = Path.GetDirectoryName(exe)!;
        if (!File.Exists(exe)) throw new FileNotFoundException("Pitstop.exe não existe após a atualização.", exe);
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = appDir });
    }
}
