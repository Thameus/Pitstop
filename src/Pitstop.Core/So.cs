using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Pitstop;

/// <summary>
/// O que muda entre Windows e Linux: shell, nome dos executáveis e scripts, separador do PATH, encerrar processo.
/// O resto do runner pergunta aqui em vez de escrever "cmd.exe" ou "catalina.bat".
/// </summary>
public static class So
{
    public static bool Windows => OperatingSystem.IsWindows();

    /// <summary>
    /// Falha esperada ao consultar um processo que pode ter saído ou não ser nosso: pid inexistente
    /// (ArgumentException), já encerrado (InvalidOperationException), sem acesso, /proc ilegível.
    /// </summary>
    internal static bool FalhaDeProcesso(Exception e) =>
        e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException
            or UnauthorizedAccessException or NotSupportedException or FormatException or OverflowException
            or IndexOutOfRangeException;

    /// <summary>Executável dentro de uma pasta bin: java -> java.exe no Windows.</summary>
    public static string Exe(string nome) => Windows ? nome + ".exe" : nome;

    /// <summary>catalina.bat / catalina.sh.</summary>
    public static string Catalina => Windows ? "catalina.bat" : "catalina.sh";

    /// <summary>npm.cmd / npm, mvn.cmd / mvn: o lançador em lote do Windows e o script do Linux.</summary>
    public static string Lancador(string nome) => Windows ? nome + ".cmd" : nome;

    /// <summary>Nome do processo do shell que dispara Tomcat, Maven e npm (o que o pit.pid guarda).</summary>
    public static string Shell => Windows ? "cmd" : "sh";

    /// <summary>Junta pastas para o PATH (; no Windows, : no Linux).</summary>
    public static string JuntarPath(IEnumerable<string> pastas) => string.Join(Path.PathSeparator, pastas.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>Põe pastas na frente do PATH do processo filho.</summary>
    public static void PrefixarPath(IDictionary<string, string?> env, params string?[] pastas)
    {
        env.TryGetValue("PATH", out var atual);
        env["PATH"] = JuntarPath(pastas.Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).Append(atual ?? ""));
    }

    /// <summary>
    /// Processo que roda uma linha de comando no shell do sistema: cmd.exe /d /s /c "linha" no Windows,
    /// /bin/sh -c "linha" no Linux. Caminhos com espaço vão entre aspas duplas (valem nos dois).
    /// </summary>
    public static ProcessStartInfo Linha(string linha, string cwd, bool redirecionar, Encoding? codificacao = null)
    {
        if (Windows)
        {
            var psi = Proc.Psi("cmd.exe", cwd, redirecionar, codificacao);
            psi.Arguments = "/d /s /c \"" + linha + "\"";
            return psi;
        }
        var sh = Proc.Psi("/bin/sh", cwd, redirecionar, codificacao);
        sh.ArgumentList.Add("-c");
        sh.ArgumentList.Add(linha);
        return sh;
    }

    /// <summary>Script de um programa instalado (catalina.sh, npm) pode ter vindo de um .zip sem o bit de execução.</summary>
    public static void GarantirExecutavel(string arquivo)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(arquivo)) return;
        try
        {
            var m = File.GetUnixFileMode(arquivo);
            const UnixFileMode x = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((m & UnixFileMode.UserExecute) == 0) File.SetUnixFileMode(arquivo, m | x);
        }
        catch { /* sem permissão: a subida vai reclamar com a mensagem do shell */ }
    }

    /// <summary>
    /// Marca de início do processo que não muda entre leituras (pid + isso identifica o processo mesmo com pid
    /// reciclado). Windows: hora de início. Linux: o starttime cru de /proc/&lt;pid&gt;/stat (o Process.StartTime do .NET
    /// é recalculado a partir do relógio a cada leitura e varia alguns milissegundos).
    /// </summary>
    public static long Inicio(Process p)
    {
        if (Windows) return p.StartTime.ToUniversalTime().Ticks;
        var stat = File.ReadAllText("/proc/" + p.Id + "/stat");
        // campos depois de "(comm)": [0] = estado (campo 3) ... [19] = starttime (campo 22)
        var resto = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return long.Parse(resto[19]);
    }

    /// <summary>Verifica se o PID está ativo (no Linux, ignora processos zumbi/encerrados em /proc).</summary>
    public static bool ProcessoVivo(int pid)
    {
        if (pid <= 0) return false;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var fim = stat.LastIndexOf(')');
                if (fim < 0 || fim + 2 >= stat.Length) return false;
                var estado = stat[(fim + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                return estado is not ("Z" or "X" or "x");
            }
            catch (Exception e) when (FalhaDeProcesso(e)) { return false; /* sem /proc/<pid>: o processo não existe mais */ }
        }
        try
        {
            using var pr = Process.GetProcessById(pid);
            return !pr.HasExited;
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return false; /* pid inexistente ou sem acesso: não está vivo para nós */ }
    }

    public static long? TentarInicio(int pid)
    {
        if (!ProcessoVivo(pid)) return null;
        try
        {
            using var pr = Process.GetProcessById(pid);
            return Inicio(pr);
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return null; /* saiu ou sem acesso: sem marca de início */ }
    }

    public static string? NomeProcesso(int pid)
    {
        if (!ProcessoVivo(pid)) return null;
        try
        {
            using var pr = Process.GetProcessById(pid);
            return pr.ProcessName;
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return null; /* saiu ou sem acesso: sem nome */ }
    }

    /// <summary>
    /// Todos os descendentes vivos de <paramref name="raiz"/> (filhos primeiro, sem incluir a raiz),
    /// filtrando <c>início(filho) &gt;= início(pai)</c> em cada nível para impedir adoção de processos alheios
    /// por reúso de PID. Quando <paramref name="inicioRaiz"/> é informado e o PID da raiz já pertence a outro
    /// processo (<c>atual != inicioRaiz</c>), devolve lista vazia sem descer.
    /// </summary>
    public static List<int> Descendentes(
        int raiz,
        ArvoreProcessos? arvore = null,
        long? inicioRaiz = null,
        Func<int, long?>? obterInicio = null)
    {
        if (raiz <= 0) return [];
        var mapa = (arvore ?? ArvoreProcessos.Capturar())?.Filhos;
        if (mapa == null) return [];
        var consultar = obterInicio ?? TentarInicio;
        var cacheInicio = new Dictionary<int, long?>();
        long? InicioDe(int pid)
        {
            if (cacheInicio.TryGetValue(pid, out var salvo)) return salvo;
            var lido = consultar(pid);
            cacheInicio[pid] = lido;
            return lido;
        }

        var atualRaiz = InicioDe(raiz);
        long iniRaiz;
        if (inicioRaiz is long esperado)
        {
            // Se o PID da raiz ainda (ou novamente) existe com outra marca de início, já pertence a outro dono.
            if (atualRaiz is long atual && atual != esperado) return [];
            iniRaiz = esperado;
        }
        else if (atualRaiz is long atual)
        {
            iniRaiz = atual;
        }
        else
        {
            // Sem marca de início conhecida nem legível para a raiz, não há como validar a linhagem com segurança.
            return [];
        }

        var ordem = new List<int>();
        var visitados = new HashSet<int> { raiz };
        void Andar(int atual, long iniAtual)
        {
            if (!mapa.TryGetValue(atual, out var filhos)) return;
            foreach (var f in filhos)
            {
                if (!visitados.Add(f)) continue;
                if (InicioDe(f) is not long iniFilho || iniFilho < iniAtual) continue;
                Andar(f, iniFilho);
                ordem.Add(f);
            }
        }
        Andar(raiz, iniRaiz);
        return ordem;
    }

    // ---------------------------------------------------------------- sessão Linux (/proc)

    public readonly record struct ProcessoSessao(int Pid, long Inicio, string Nome);

    static readonly string? BootIdCache = LerBootIdLinux();

    static string? LerBootIdLinux()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            var txt = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
            return txt.Length > 0 ? txt : null;
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return null; }
    }

    /// <summary>Identificador único do boot atual no Linux (/proc/sys/kernel/random/boot_id); nulo fora do Linux ou se indisponível.</summary>
    public static string? BootIdLinux() => BootIdCache;

    /// <summary>Sessão (SID) do processo atual no Linux; nulo fora do Linux ou se /proc estiver indisponível.</summary>
    public static int? SessaoAtual() => SessaoProcesso(Environment.ProcessId);

    /// <summary>Sessão (SID) de <paramref name="pid"/> lida de /proc/&lt;pid&gt;/stat no Linux.</summary>
    public static int? SessaoProcesso(int pid)
    {
        if (!OperatingSystem.IsLinux() || pid <= 0) return null;
        return LerStatLinux(pid, out var estado, out var sid, out _) && estado is not ("Z" or "X" or "x") && sid > 0
            ? sid
            : null;
    }

    /// <summary>Marca de início (starttime em /proc/&lt;pid&gt;/stat) do PID no Linux; nulo fora do Linux ou se o PID não existir.</summary>
    public static long? InicioStatLinux(int pid)
    {
        if (!OperatingSystem.IsLinux() || pid <= 0) return null;
        return LerStatLinux(pid, out _, out _, out var starttime) ? starttime : null;
    }

    static bool LerStatLinux(int pid, out string estado, out int sid, out long starttime)
    {
        estado = "";
        sid = 0;
        starttime = 0;
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var fim = stat.LastIndexOf(')');
            if (fim < 0 || fim + 2 >= stat.Length) return false;
            var resto = stat[(fim + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // campos após "(comm)": [0]=state, [1]=ppid, [2]=pgrp, [3]=session (SID), ..., [19]=starttime
            if (resto.Length <= 19) return false;
            estado = resto[0];
            return int.TryParse(resto[3], out sid) && long.TryParse(resto[19], out starttime);
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return false; }
    }

    /// <summary>
    /// Lista processos vivos da sessão Linux <paramref name="sid"/> iniciados a partir de <paramref name="inicioMinimo"/>,
    /// ignorando o próprio processo, zumbis, PIDs em <paramref name="ignorar"/> e comandos <c>catalina stop</c>.
    /// </summary>
    public static List<ProcessoSessao> ProcessosDaSessao(int sid, long? inicioMinimo = null, IReadOnlySet<int>? ignorar = null)
    {
        var lista = new List<ProcessoSessao>();
        if (!OperatingSystem.IsLinux() || sid <= 0) return lista;
        var meuPid = Environment.ProcessId;
        try
        {
            // Enumerar "/proc" sem padrão glob ("[0-9]*" é tratado como literal no .NET em Linux).
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid) || pid <= 0 || pid == meuPid) continue;
                if (ignorar != null && ignorar.Contains(pid)) continue;
                if (!LerStatLinux(pid, out var estado, out var sidProc, out var inicio)) continue;
                if (sidProc != sid || estado is "Z" or "X" or "x") continue;
                if (inicioMinimo is long min && inicio < min) continue;
                try
                {
                    var bytes = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
                    if (bytes.Length > 0)
                    {
                        var args = Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                        if (EhComandoStopTomcat(args)) continue;
                    }
                }
                catch (Exception e) when (FalhaDeProcesso(e)) { /* processo saiu ou cmdline ilegível */ }
                lista.Add(new ProcessoSessao(pid, inicio, NomeProcesso(pid) ?? ""));
            }
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { Diag.Aviso("listar processos da sessão " + sid + " em /proc", e); }
        return lista;
    }

    // ---------------------------------------------------------------- descoberta de processos Tomcat e porta

    public readonly record struct ProcessoTomcat(int Pid, long? Inicio, string BaseNormalizada, string Nome);

    public static string NormalizarCaminho(string caminho)
    {
        var limpo = caminho.Trim().Trim('"');
        if (limpo.Length == 0) return "";
        try { limpo = Path.GetFullPath(limpo); }
        catch { /* mantém o texto caso contenha caractere inválido para GetFullPath */ }
        return limpo.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string? ExtrairCatalinaBase(IReadOnlyList<string> args)
    {
        const string prefixo = "-Dcatalina.base=";
        foreach (var arg in args)
        {
            if (arg.StartsWith(prefixo, StringComparison.Ordinal))
            {
                var valor = NormalizarCaminho(arg[prefixo.Length..]);
                if (valor.Length > 0) return valor;
            }
        }
        return null;
    }

    /// <summary>Evita adotar a JVM transitória de `catalina stop` / `Bootstrap stop` como servidor em execução.</summary>
    public static bool EhComandoStopTomcat(IReadOnlyList<string> args)
    {
        var viuBootstrap = false;
        var viuCatalina = false;
        foreach (var arg in args)
        {
            if (arg.Equals("org.apache.catalina.startup.Bootstrap", StringComparison.Ordinal))
                viuBootstrap = true;
            else if (arg.Contains("catalina.sh", StringComparison.OrdinalIgnoreCase) ||
                     arg.Contains("catalina.bat", StringComparison.OrdinalIgnoreCase))
                viuCatalina = true;
            else if ((viuBootstrap || viuCatalina) && arg.Equals("stop", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Lista processos ativos no sistema que carregam `-Dcatalina.base=...` (exceto comandos de stop).</summary>
    public static IReadOnlyList<ProcessoTomcat> ListarProcessosTomcat()
    {
        var lista = new List<ProcessoTomcat>();
        var meuPid = Environment.ProcessId;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories("/proc"))
                {
                    if (!int.TryParse(Path.GetFileName(dir), out var pid) || pid <= 0 || pid == meuPid) continue;
                    try
                    {
                        var bytes = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
                        if (bytes.Length == 0) continue;
                        var bruto = Encoding.UTF8.GetString(bytes);
                        if (!bruto.Contains("-Dcatalina.base=", StringComparison.Ordinal)) continue;
                        var args = bruto.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                        if (EhComandoStopTomcat(args)) continue;
                        var baseNorm = ExtrairCatalinaBase(args);
                        if (baseNorm == null || !ProcessoVivo(pid)) continue;
                        lista.Add(new ProcessoTomcat(pid, TentarInicio(pid), baseNorm, NomeProcesso(pid) ?? ""));
                    }
                    catch (Exception e) when (FalhaDeProcesso(e)) { /* processo saiu ou sem permissão */ }
                }
            }
            catch (Exception e) when (FalhaDeProcesso(e)) { Diag.Aviso("listar processos Tomcat em /proc", e); }
            return lista;
        }
        if (Windows)
        {
            try
            {
                foreach (var pr in Process.GetProcesses())
                {
                    using (pr)
                    {
                        var pid = pr.Id;
                        if (pid <= 4 || pid == meuPid) continue;
                        try
                        {
                            var linha = LinhaComandoWindows(pid);
                            if (string.IsNullOrEmpty(linha) || !linha.Contains("-Dcatalina.base=", StringComparison.Ordinal)) continue;
                            var args = JavaApp.DividirArgs(linha);
                            if (EhComandoStopTomcat(args)) continue;
                            var baseNorm = ExtrairCatalinaBase(args);
                            if (baseNorm == null || pr.HasExited) continue;
                            long? inicio = null;
                            try { inicio = Inicio(pr); } catch (Exception e) when (FalhaDeProcesso(e)) { /* sem a hora de início: a identidade fica só no pid */ }
                            lista.Add(new ProcessoTomcat(pid, inicio, baseNorm, pr.ProcessName));
                        }
                        catch (Exception e) when (FalhaDeProcesso(e) || e is OutOfMemoryException or SEHException) { /* acesso negado ou processo saiu (OutOfMemory: AllocHGlobal da leitura da linha de comando) */ }
                    }
                }
            }
            catch (Exception e) when (FalhaDeProcesso(e)) { Diag.Aviso("listar processos Tomcat no Windows", e); }
        }
        return lista;
    }

    public static List<ProcessoTomcat> EncontrarProcessosTomcat(string baseDir, IReadOnlyList<ProcessoTomcat>? snapshot = null, IReadOnlySet<int>? ignorar = null)
    {
        var alvo = NormalizarCaminho(baseDir);
        if (alvo.Length == 0) return [];
        var cmp = Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var todos = snapshot ?? ListarProcessosTomcat();
        var encontrados = new List<ProcessoTomcat>();
        foreach (var item in todos)
        {
            if (ignorar != null && ignorar.Contains(item.Pid)) continue;
            if (!string.Equals(item.BaseNormalizada, alvo, cmp)) continue;
            if (ProcessoVivo(item.Pid)) encontrados.Add(item);
        }
        return encontrados;
    }

    /// <summary>Diagnóstico somente leitura: identifica o PID escutando na porta TCP local, se acessível.</summary>
    public static int? PidNaPorta(int porta)
    {
        if (porta <= 0) return null;
        if (OperatingSystem.IsLinux()) return PidNaPortaLinux(porta);
        if (Windows) return PidNaPortaWindows(porta);
        return null;
    }

    static int? PidNaPortaLinux(int porta)
    {
        try
        {
            var inodes = new HashSet<string>(StringComparer.Ordinal);
            var hexPorta = porta.ToString("X4");
            foreach (var arq in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
            {
                if (!File.Exists(arq)) continue;
                foreach (var linha in File.ReadLines(arq).Skip(1))
                {
                    var partes = linha.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (partes.Length < 10 || partes[3] != "0A") continue; // 0A = TCP_LISTEN
                    var idx = partes[1].LastIndexOf(':');
                    if (idx < 0) continue;
                    if (string.Equals(partes[1][(idx + 1)..], hexPorta, StringComparison.OrdinalIgnoreCase) && partes[9] != "0")
                        inodes.Add("socket:[" + partes[9] + "]");
                }
            }
            if (inodes.Count == 0) return null;
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid) || pid <= 0) continue;
                var fdDir = Path.Combine(dir, "fd");
                if (!Directory.Exists(fdDir)) continue;
                try
                {
                    foreach (var fd in Directory.EnumerateFileSystemEntries(fdDir))
                    {
                        try
                        {
                            var alvo = File.ResolveLinkTarget(fd, false)?.Name;
                            if (alvo != null && inodes.Contains(alvo)) return pid;
                        }
                        catch (Exception e) when (FalhaDeProcesso(e)) { /* fd fechou durante a leitura */ }
                    }
                }
                catch (Exception e) when (FalhaDeProcesso(e)) { /* sem permissão em /proc/<pid>/fd (processo de outro usuário) */ }
            }
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { Diag.Aviso("pid na porta " + porta + " (/proc)", e); }
        return null;
    }

    static int? PidNaPortaWindows(int porta)
    {
        try
        {
            if (PidNaTabelaTcpWindows(2 /* AF_INET */, porta, 24, 8, 20) is int v4) return v4;
            if (PidNaTabelaTcpWindows(23 /* AF_INET6 */, porta, 56, 20, 52) is int v6) return v6;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException or OutOfMemoryException or System.ComponentModel.Win32Exception)
        {
            Diag.Aviso("pid na porta " + porta + " (tabela TCP)", e);
        }
        return null;
    }

    static int? PidNaTabelaTcpWindows(int familia, int porta, int tamanhoLinha, int offsetPorta, int offsetPid)
    {
        var tamanho = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref tamanho, false, familia, 3 /* TCP_TABLE_OWNER_PID_LISTENER */, 0);
        if (tamanho <= 4) return null;
        var ptr = Marshal.AllocHGlobal(tamanho);
        try
        {
            if (GetExtendedTcpTable(ptr, ref tamanho, false, familia, 3, 0) != 0) return null;
            var total = Marshal.ReadInt32(ptr);
            var desloc = 4;
            for (var i = 0; i < total && desloc + tamanhoLinha <= tamanho; i++, desloc += tamanhoLinha)
            {
                var portaRede = (uint)Marshal.ReadInt32(ptr, desloc + offsetPorta);
                var portaLocal = (int)(((portaRede & 0xFF) << 8) | ((portaRede >> 8) & 0xFF));
                if (portaLocal == porta)
                {
                    var pid = Marshal.ReadInt32(ptr, desloc + offsetPid);
                    if (pid > 0) return pid;
                }
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return null;
    }

    static string? LinhaComandoWindows(int pid)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var necessario = 0;
            _ = NtQueryInformationProcess(handle, 60 /* ProcessCommandLineInformation */, IntPtr.Zero, 0, out necessario);
            if (necessario <= 0 || necessario > 1024 * 1024) return null;
            var ptr = Marshal.AllocHGlobal(necessario);
            try
            {
                var status = NtQueryInformationProcess(handle, 60, ptr, necessario, out _);
                if (status != 0) return null;
                var us = Marshal.PtrToStructure<UNICODE_STRING>(ptr);
                if (us.Length == 0 || us.Buffer == IntPtr.Zero) return null;
                var baseAddr = ptr.ToInt64();
                var bufAddr = us.Buffer.ToInt64();
                if (bufAddr < baseAddr || bufAddr + us.Length > baseAddr + necessario) return null;
                return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        finally { CloseHandle(handle); }
    }

    // ---------------------------------------------------------------- encerrar processo

    /// <summary>
    /// Encerra a árvore do processo. Sem <paramref name="forcar"/> pede para sair: no Windows, taskkill /T manda
    /// WM_CLOSE às janelas (o app fecha pelo caminho dele); no Linux, SIGTERM para o processo e os descendentes.
    /// Com <paramref name="forcar"/>: taskkill /T /F (com fallback em Process.Kill) ou SIGKILL na árvore.
    /// </summary>
    public static void Encerrar(int pid, bool forcar)
    {
        if (pid <= 0) return;
        if (Windows)
        {
            var descendentes = Descendentes(pid);
            if (ProcessoVivo(pid)) TaskKill(pid, forcar);
            foreach (var d in descendentes)
            {
                if (!ProcessoVivo(d)) continue;
                TaskKill(d, forcar);
                if (forcar && ProcessoVivo(d)) MatarDireto(d);
            }
            if (forcar && ProcessoVivo(pid)) MatarDireto(pid);
            return;
        }
        foreach (var p in ArvoreUnix(pid)) Sinal(p, forcar ? 9 : 15);
    }

    static void MatarDireto(int pid)
    {
        try
        {
            using var pr = Process.GetProcessById(pid);
            if (!pr.HasExited) pr.Kill(entireProcessTree: true);
            return;
        }
        catch (AggregateException)
        {
            // algum processo da árvore já saiu ou negou acesso (ex.: conhost): tenta matar apenas o pid alvo
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { return; /* já saiu ou sem permissão: o stop confere depois se ainda vive */ }

        try
        {
            using var pr = Process.GetProcessById(pid);
            if (!pr.HasExited) pr.Kill();
        }
        catch (Exception e) when (FalhaDeProcesso(e)) { /* já saiu ou sem permissão */ }
    }

    static void TaskKill(int pid, bool forcar)
    {
        var psi = new ProcessStartInfo("taskkill")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/T");
        if (forcar) psi.ArgumentList.Add("/F");
        psi.ArgumentList.Add("/PID");
        psi.ArgumentList.Add(pid.ToString());
        try
        {
            using var p = Process.Start(psi);
            p?.WaitForExit(15000);
        }
        catch { /* taskkill ausente/negado: o fallback e o timeout do stop vão tratar */ }
    }

    /// <summary>pid e descendentes, filhos primeiro (lidos de /proc/&lt;pid&gt;/stat: ppid e starttime com filtro início(filho) &gt;= início(pai) por nível).</summary>
    static List<int> ArvoreUnix(int raiz)
    {
        var filhos = new Dictionary<int, List<int>>();
        var inicios = new Dictionary<int, long>();
        try
        {
            foreach (var d in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(d), out var pid)) continue;
                try
                {
                    var stat = File.ReadAllText(Path.Combine(d, "stat"));
                    // "pid (comm) estado ppid ...": o comm pode ter espaço e parêntese, então corta no último ')'
                    var fim = stat.LastIndexOf(')');
                    if (fim < 0 || fim + 2 >= stat.Length) continue;
                    var resto = stat[(fim + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (resto.Length > 19 && int.TryParse(resto[1], out var pai) && long.TryParse(resto[19], out var ini))
                    {
                        inicios[pid] = ini;
                        (filhos.TryGetValue(pai, out var l) ? l : filhos[pai] = []).Add(pid);
                    }
                }
                catch { /* processo saiu durante a leitura */ }
            }
        }
        catch { /* sem /proc: fica só o próprio pid */ }
        var ordem = new List<int>();
        if (!inicios.TryGetValue(raiz, out var iniRaiz))
        {
            ordem.Add(raiz);
            return ordem;
        }
        var visitados = new HashSet<int>();
        void Andar(int p, long iniP)
        {
            if (!visitados.Add(p)) return;
            if (filhos.TryGetValue(p, out var l))
            {
                foreach (var f in l)
                    if (inicios.TryGetValue(f, out var iniF) && iniF >= iniP)
                        Andar(f, iniF);
            }
            ordem.Add(p);
        }
        Andar(raiz, iniRaiz);
        return ordem;
    }

    static void Sinal(int pid, int sinal)
    {
        try { _ = kill(pid, sinal); } catch { /* libc ausente: nada a fazer */ }
    }

    [DllImport("libc", SetLastError = true)]
    static extern int kill(int pid, int sig);

    [StructLayout(LayoutKind.Sequential)]
    struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr processo, int classe, IntPtr info, int tamanho, out int retorno);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr tabela, ref int tamanho, bool ordenar, int familia, int classe, uint reservado);
}
