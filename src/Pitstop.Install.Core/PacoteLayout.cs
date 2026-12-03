using System.Text.Json;

namespace Pitstop.Install;

/// <summary>Layout do pacote do Pitstop. A definição vive em scripts/release/pacote-layout.json
/// (embutida neste assembly) e é a mesma lida pelo empacotar.ps1 e pelo smoke-package.ps1.</summary>
public static class PacoteLayout
{
    static readonly Lazy<JsonDocument> Documento = new(Carregar);

    static JsonDocument Carregar()
    {
        using var stream = typeof(PacoteLayout).Assembly.GetManifestResourceStream("Pitstop.PacoteLayout.json")
            ?? throw new InvalidOperationException("Definição do layout do pacote não encontrada no assembly.");
        return JsonDocument.Parse(stream);
    }

    static string[] Lista(JsonElement pai, string nome) =>
        pai.GetProperty(nome).EnumerateArray().Select(e => e.GetString()!).ToArray();

    /// <summary>Pastas do programa, trocadas por inteiro a cada atualização (app, web, third-party, docs).</summary>
    public static string[] PastasPrograma => Lista(Documento.Value.RootElement, "pastasPrograma");

    /// <summary>Arquivo que identifica a raiz de uma instalação/payload do Pitstop.</summary>
    public const string ExecutavelPrincipal = "app/Pitstop.exe";

    /// <summary>Arquivos que um pacote Windows deve ter (comuns + específicos do Windows), com '/'.</summary>
    public static string[] ObrigatoriosWindows =>
        Lista(Documento.Value.RootElement, "obrigatorios")
            .Concat(Lista(Documento.Value.RootElement.GetProperty("windows"), "obrigatorios"))
            .ToArray();

    /// <summary>Caminho absoluto de um item do layout dentro de <paramref name="raiz"/>.</summary>
    public static string Caminho(string raiz, string relativo) =>
        Path.Combine(raiz, relativo.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Primeiro item obrigatório do pacote Windows que falta em <paramref name="raiz"/>, ou null.</summary>
    public static string? PrimeiroObrigatorioWindowsAusente(string raiz) =>
        ObrigatoriosWindows.FirstOrDefault(rel => !File.Exists(Caminho(raiz, rel)));

    /// <summary>Acha a raiz do payload extraído: a própria pasta ou uma única subpasta com app/Pitstop.exe.</summary>
    public static string EncontrarRaizPayload(string extraido)
    {
        var candidatos = new List<string>();
        if (File.Exists(Caminho(extraido, ExecutavelPrincipal))) candidatos.Add(extraido);
        candidatos.AddRange(Directory.GetDirectories(extraido)
            .Where(d => File.Exists(Caminho(d, ExecutavelPrincipal))));

        candidatos = candidatos.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (candidatos.Count != 1)
            throw new InvalidDataException("O pacote de atualização não possui uma única raiz válida do Pitstop.");
        return candidatos[0];
    }
}
