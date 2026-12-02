using System.IO.Compression;

namespace Pitstop.Install;

public static class ZipSeguro
{
    public static void Extrair(string arquivoZip, string destino)
    {
        using var zip = ZipFile.OpenRead(arquivoZip);
        Extrair(zip, destino);
    }

    public static void Extrair(Stream stream, string destino)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        Extrair(zip, destino);
    }

    /// <summary>Extrai recusando entradas que escapem de <paramref name="destino"/> (zip-slip).</summary>
    public static void Extrair(ZipArchive zip, string destino)
    {
        var root = Path.GetFullPath(destino) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            var full = Path.GetFullPath(Path.Combine(destino, entry.FullName));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Caminho inválido no pacote: " + entry.FullName);

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(full);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
        }
    }
}
