using System.Diagnostics;

namespace Pitstop.Install;

public static class Bloqueadores
{
    /// <summary>Espera (até ~5 s) os processos Pitstop/pit da instalação saírem; se persistirem, lança
    /// IOException citando cada "(PID n)".</summary>
    public static void Aguardar(string destino)
    {
        string[] bloqueadores = [];
        for (var tentativa = 0; tentativa < 20; tentativa++)
        {
            bloqueadores = ProcessosPitstopNaInstalacao(destino);
            if (bloqueadores.Length == 0) return;
            Thread.Sleep(250);
        }

        throw new IOException(
            "Outro processo do Pitstop ainda está usando esta instalação: " +
            string.Join(", ", bloqueadores) +
            ". Feche-o e tente a atualização novamente.");
    }

    public static string[] ProcessosPitstopNaInstalacao(string destino)
    {
        var lista = new List<string>();
        foreach (var nome in new[] { "Pitstop", "pit" })
        {
            foreach (var processo in Process.GetProcessesByName(nome))
            {
                using (processo)
                {
                    if (processo.Id == Environment.ProcessId) continue;
                    try
                    {
                        var caminho = processo.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(caminho) && Caminhos.Dentro(caminho, destino))
                            lista.Add($"{processo.ProcessName}.exe (PID {processo.Id})");
                    }
                    catch
                    {
                        // Processos de outro usuário/sessão podem negar acesso ao módulo.
                    }
                }
            }
        }
        return lista.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Espera o processo do Pitstop que pediu a atualização encerrar (até 120 s).</summary>
    public static void EsperarProcesso(int pid)
    {
        try
        {
            using var processo = Process.GetProcessById(pid);
            InstalacaoLog.Registrar($"Aguardando Pitstop PID {pid} encerrar.");
            if (!processo.WaitForExit(120_000))
                throw new TimeoutException("O Pitstop não encerrou no tempo esperado.");
        }
        catch (ArgumentException)
        {
            // Já encerrou.
        }
    }
}
