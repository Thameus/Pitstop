using System.Security.Cryptography;
using System.Text;

namespace Pitstop.Install;

/// <summary>Mutex por instalação. Setup --update e Updater usam o mesmo nome (esta classe), então se
/// excluem mutuamente.</summary>
public sealed class BloqueioAtualizacao : IDisposable
{
    readonly Mutex _mutex;

    BloqueioAtualizacao(Mutex mutex) => _mutex = mutex;

    public static string NomeMutex(string destino)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(destino).ToUpperInvariant()));
        return "Pitstop.Update." + Convert.ToHexString(bytes.AsSpan(0, 12));
    }

    public static BloqueioAtualizacao Adquirir(string destino)
    {
        var mutex = new Mutex(false, NomeMutex(destino));
        try
        {
            bool possui;
            try { possui = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { possui = true; }
            if (!possui)
                throw new InvalidOperationException("Já existe uma atualização do Pitstop em andamento para esta instalação.");
            return new BloqueioAtualizacao(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}
