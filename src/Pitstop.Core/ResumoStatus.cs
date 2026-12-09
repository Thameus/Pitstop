using System.Globalization;

namespace Pitstop;

/// <summary>
/// O status de um perfil em duas formas curtas: o objeto de <c>pit status --json</c> e a linha de <c>pit status</c>.
/// Uma regra só para quem mostra o status fora da tela (a CLI hoje; o texto da RAM é o mesmo do JSON de memória).
/// </summary>
public static class ResumoStatus
{
    /// <summary>Objeto de <c>pit status --json</c> (uma entrada por perfil).</summary>
    public static object Json(StatusPerfil s) => new
    {
        nome = s.Nome,
        tipo = s.Tipo,
        erro = s.Erro,
        porta = s.Porta,
        portaDebug = s.PortaDebug,
        emUso = s.EmUso,
        pid = s.Execucao?.Pid,
        memoriaBytes = s.Execucao?.MemoriaBytes,
        estadoMemoria = s.Execucao?.EstadoMemoria ?? "semPid",
        @base = s.Base,
        falha = s.Execucao?.Falha ?? s.Ultimo?.Falha,
        linhaFalha = s.Execucao?.LinhaFalha ?? s.Ultimo?.LinhaFalha,
        motivo = s.Execucao?.Motivo ?? s.Ultimo?.Motivo,
        servido = s.Servido,
    };

    /// <summary>Linha de <c>pit status</c>: NO AR/parado, nome, o que é do tipo, pid, RAM, motivo e último build/sync; perfil inválido mostra o erro.</summary>
    public static string Linha(StatusPerfil s)
    {
        if (s.Erro != null) return "INVÁLIDO  " + s.Nome + "  " + s.Erro;
        var motivo = s.Execucao?.Motivo ?? s.Ultimo?.Motivo;
        return (s.EmUso ? "NO AR " : "parado") + "  " + s.Nome + DetalheDoTipo(s) +
            (s.Execucao is { Pid: > 0 } ? "  pid " + s.Execucao.Pid : "") +
            (Memoria(s.Execucao) is { Length: > 0 } ram ? "  " + ram : "") +
            (motivo != null ? "  motivo: " + motivo : "") +
            (ServidoTexto(s.Servido) is { Length: > 0 } serv ? "  " + serv : "");
    }

    static string DetalheDoTipo(StatusPerfil s) => s.Info.Tipo switch
    {
        TipoPerfil.Java or TipoPerfil.Zip => "  [" + TipoPerfil.Java.Id() + "] " + (s.MainClass ?? s.Pacote),
        TipoPerfil.Npm => "  [" + TipoPerfil.Npm.Id() + "] " + s.Script + "  :" + s.Porta + "  " + s.Url,
        TipoPerfil.Comando => "  [" + TipoPerfil.Comando.Id() + "] " + (s.Comando ?? "") + (s.Porta is int pc ? "  :" + pc : ""),
        _ => "  :" + s.Porta + "  " + s.Url,
    };

    /// <summary>"RAM: 12.3 MB" (cultura invariante); vazio sem execução, "RAM: indisponível" quando a medição falhou.</summary>
    public static string Memoria(StatusExecucao? exec) => exec == null ? "" : exec.MemoriaBytes is long bytes
        ? "RAM: " + (bytes < 1024 * 1024 ? bytes + " B" : (bytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " MB")
        : "RAM: indisponível";

    /// <summary>Resumo curto do último build/sync (ex.: "build 14:32 @a1b2c3d", "sync 07/12 09:15 (web@a1b2c3d, api@9f8e7d6)").</summary>
    public static string ServidoTexto(UltimoServido? s, DateTimeOffset? agoraLocal = null)
    {
        if (s == null) return "";
        var agora = agoraLocal ?? DateTimeOffset.Now;
        var quando = DateTimeOffset.FromUnixTimeMilliseconds(s.Em).ToLocalTime();
        var hora = quando.Date == agora.Date
            ? quando.ToString("HH:mm", CultureInfo.InvariantCulture)
            : quando.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(s.Commit))
            return $"{s.Operacao} {hora} @{s.Commit}";
        if (s.Repos is { Count: > 0 })
        {
            var visiveis = s.Repos.Take(3).Select(r => string.IsNullOrEmpty(r.Commit) ? r.Nome : $"{r.Nome}@{r.Commit}");
            var resto = s.Repos.Count > 3 ? $" +{s.Repos.Count - 3}" : "";
            return $"{s.Operacao} {hora} ({string.Join(", ", visiveis)}{resto})";
        }
        return $"{s.Operacao} {hora}";
    }

    /// <summary>Texto completo para tooltip na interface (operação, data/hora completa e commit completo).</summary>
    public static string ServidoDetalhe(UltimoServido? s)
    {
        if (s == null) return "";
        var quando = DateTimeOffset.FromUnixTimeMilliseconds(s.Em).ToLocalTime()
            .ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(s.CommitCompleto))
            return $"{s.Operacao} em {quando} · commit {s.CommitCompleto}";
        if (!string.IsNullOrEmpty(s.Commit))
            return $"{s.Operacao} em {quando} · commit {s.Commit}";
        if (s.Repos is { Count: > 0 })
            return $"{s.Operacao} em {quando} · " + string.Join(", ",
                s.Repos.Select(r => !string.IsNullOrEmpty(r.CommitCompleto) ? $"{r.Nome}@{r.CommitCompleto}"
                    : !string.IsNullOrEmpty(r.Commit) ? $"{r.Nome}@{r.Commit}" : r.Nome));
        return $"{s.Operacao} em {quando}";
    }
}

/// <summary>
/// Opções com mais de uma grafia, num lugar só. O primeiro nome é o oficial; os outros são apelidos antigos que continuam
/// valendo (e a tabela de comandos da CLI os documenta).
/// </summary>
public static class Opcoes
{
    /// <summary>Remover o perfil e apagar também a pasta da base. CLI: <c>--apagar-base</c> (apelidos <c>--com-base</c>, <c>-b</c>).</summary>
    public static readonly IReadOnlyList<string> ApagarBaseCli = ["--apagar-base", "--com-base", "-b"];
    /// <summary>Mesma opção no corpo JSON do HTTP (o MCP só envia <c>apagarBase</c>).</summary>
    public static readonly IReadOnlyList<string> ApagarBaseHttp = ["apagarBase", "apagar_base"];
}
