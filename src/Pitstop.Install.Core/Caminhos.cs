namespace Pitstop.Install;

public static class Caminhos
{
    /// <summary>Expande variáveis de ambiente e aspas e devolve o caminho absoluto.</summary>
    public static string Expandir(string raw) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"')));

    /// <summary>Regra do destino da instalação: usa a pasta como está se já houver uma instalação ou se ela
    /// se chama Pitstop; caso contrário instala numa subpasta Pitstop. (instalar.ps1 e o .run do Linux
    /// repetem a regra na própria linguagem.)</summary>
    public static string NormalizarDestino(string raw)
    {
        var full = Expandir(raw);
        var semSeparadorFinal = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Já existe uma instalação do Pitstop aqui: usa como está (reinstalar/atualizar não aninha subpasta).
        if (File.Exists(PacoteLayout.Caminho(full, PacoteLayout.ExecutavelPrincipal)))
            return full;
        var nomeFinal = Path.GetFileName(semSeparadorFinal);
        if (string.Equals(nomeFinal, "Pitstop", StringComparison.OrdinalIgnoreCase))
            return full;
        return Path.Combine(full, "Pitstop");
    }

    public static bool Dentro(string caminho, string raiz)
    {
        var full = Path.GetFullPath(caminho).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(raiz).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Valor do argumento <paramref name="nome"/> (o item seguinte), ou null.</summary>
    public static string? Argumento(string[] args, string nome)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(nome, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
