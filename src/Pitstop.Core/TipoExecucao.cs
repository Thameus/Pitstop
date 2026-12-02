using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pitstop;

/// <summary>
/// O que o runner está fazendo num perfil (<see cref="Execucao.Tipo"/>, <see cref="Reserva.Tipo"/>, o "tipo" da execução e do
/// último resultado no status). No JSON da API, da tela, da CLI e do MCP continua o texto de <see cref="TiposExecucao.Id"/>.
/// </summary>
[JsonConverter(typeof(TipoExecucaoJson))]
public enum TipoExecucao
{
    Build, Tomcat, Debug, Java, Npm, Comando,
    /// <summary>Subiu fora desta tela (pit up, outra instância): só aparece no status.</summary>
    Externo,
    Reinicio, Renomear, Remover,
}

public static class TiposExecucao
{
    static readonly Dictionary<TipoExecucao, string> Ids = new()
    {
        [TipoExecucao.Build] = "build", [TipoExecucao.Tomcat] = "tomcat", [TipoExecucao.Debug] = "debug",
        [TipoExecucao.Java] = "java", [TipoExecucao.Npm] = "npm", [TipoExecucao.Comando] = "comando",
        [TipoExecucao.Externo] = "externo", [TipoExecucao.Reinicio] = "reinicio",
        [TipoExecucao.Renomear] = "renomear", [TipoExecucao.Remover] = "remover",
    };

    static readonly Dictionary<string, TipoExecucao> PorId = Ids.ToDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal);

    /// <summary>Texto que a API, o log e as mensagens usam ("build", "tomcat", "debug"...).</summary>
    public static string Id(this TipoExecucao tipo) => Ids[tipo];

    public static bool TentarLer(string? id, out TipoExecucao tipo)
    {
        tipo = default;
        return id != null && PorId.TryGetValue(id, out tipo);
    }
}

/// <summary>Lê e grava o <see cref="TipoExecucao"/> com o mesmo texto de sempre.</summary>
public sealed class TipoExecucaoJson : JsonConverter<TipoExecucao>
{
    public override TipoExecucao Read(ref Utf8JsonReader reader, Type tipo, JsonSerializerOptions opcoes) =>
        TiposExecucao.TentarLer(reader.GetString(), out var t) ? t : throw new JsonException("tipo de execução desconhecido: " + reader.GetString());

    public override void Write(Utf8JsonWriter writer, TipoExecucao valor, JsonSerializerOptions opcoes) =>
        writer.WriteStringValue(valor.Id());
}
