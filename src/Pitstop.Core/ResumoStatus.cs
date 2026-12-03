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
    };

    /// <summary>Linha de <c>pit status</c>: NO AR/parado, nome, o que é do tipo, pid, RAM e motivo; perfil inválido mostra o erro.</summary>
    public static string Linha(StatusPerfil s)
    {
        if (s.Erro != null) return "INVÁLIDO  " + s.Nome + "  " + s.Erro;
        var motivo = s.Execucao?.Motivo ?? s.Ultimo?.Motivo;
        return (s.EmUso ? "NO AR " : "parado") + "  " + s.Nome + DetalheDoTipo(s) +
            (s.Execucao is { Pid: > 0 } ? "  pid " + s.Execucao.Pid : "") +
            (Memoria(s.Execucao) is { Length: > 0 } ram ? "  " + ram : "") +
            (motivo != null ? "  motivo: " + motivo : "");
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
