using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Pitstop;

/// <summary>Disparo de processos filhos, kill, sonda de porta e abertura de URL.</summary>
public static class Proc
{
    /// <summary>
    /// redirecionar = modo janela/tela: saída vai para o log do perfil, sem console (no Windows, CREATE_NO_WINDOW, que
    /// não esconde janela gráfica: um app Swing abre normal). Sem redirecionar = modo CLI: herda o console.
    /// </summary>
    public static ProcessStartInfo Psi(string exe, string cwd, bool redirecionar, Encoding? codificacao = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = redirecionar,
            RedirectStandardOutput = redirecionar,
            RedirectStandardError = redirecionar,
        };
        if (redirecionar)
        {
            psi.StandardOutputEncoding = codificacao ?? Encoding.UTF8;
            psi.StandardErrorEncoding = codificacao ?? Encoding.UTF8;
        }
        return psi;
    }

    /// <summary>
    /// Inicia e, no Windows, põe no Job Object do runner: se o runner morrer, os filhos morrem junto (sem órfãos). No
    /// Linux quem derruba os filhos é a saída do runner (Parar e Sair, Ctrl+C, SIGTERM).
    /// </summary>
    public static Process Disparar(ProcessStartInfo psi)
    {
        Process p;
        try { p = Process.Start(psi) ?? throw new ErroRunner("não consegui iniciar " + psi.FileName); }
        catch (Win32Exception e) { throw new ErroRunner("não consegui iniciar " + psi.FileName + ": " + e.Message); }
        Job.Adicionar(p);
        return p;
    }

    public static async Task<bool> PortaOcupada(int porta, int ms = 700)
    {
        if (porta <= 0) return false;
        using var c = new TcpClient();
        try
        {
            using var cts = new CancellationTokenSource(ms);
            await c.ConnectAsync(IPAddress.Loopback, porta, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; /* recusou ou não respondeu: porta livre */ }
    }

    /// <summary>Navegador padrão (ShellExecute no Windows, xdg-open no Linux): não fecha junto com o runner.</summary>
    public static void AbrirUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Diag.Aviso("abrir o navegador em " + url, e); }
    }

    /// <summary>Abre um terminal normal na pasta, separado do processo gerenciado pelo Pitstop.</summary>
    public static void AbrirTerminal(string cwd)
    {
        if (!Directory.Exists(cwd)) throw new ErroRunner("pasta não existe: " + cwd);
        if (So.Windows)
        {
            try
            {
                var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = false, WorkingDirectory = cwd };
                wt.ArgumentList.Add("-d");
                wt.ArgumentList.Add(cwd);
                Process.Start(wt)?.Dispose();
                return;
            }
            catch (Win32Exception) { /* sem Windows Terminal (wt.exe): cai no cmd.exe logo abaixo */ }
            Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true, WorkingDirectory = cwd })?.Dispose();
            return;
        }

        var terminal = Environment.GetEnvironmentVariable("TERMINAL");
        foreach (var exe in new[] { terminal, "x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal" }.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe!) { UseShellExecute = false, WorkingDirectory = cwd })?.Dispose();
                return;
            }
            catch (Win32Exception) { /* este emulador não existe aqui: tenta o próximo da lista */ }
        }
        throw new ErroRunner("nenhum terminal gráfico conhecido foi encontrado");
    }
}

/// <summary>
/// pit.pid na base do perfil: janela, tela web e terminal conseguem parar o que o outro subiu. Grava "pid|início":
/// o sistema recicla pid, então só vale se o processo vivo tiver a mesma hora de início (e, no Windows, o mesmo
/// executável; no Linux o shell faz exec e o nome muda para java/node, então vale só a hora).
/// Também acompanha descendentes em pit.arvore para preservar o rastreamento da JVM caso o wrapper termine antes.
/// </summary>
public static class PidArquivo
{
    public readonly record struct Registro(int Pid, long? Inicio);
    public readonly record struct EntradaArvore(int Pid, long? Inicio, string Nome);

    static string Caminho(Perfil p) => Path.Combine(p.Base, "pit.pid");
    static string CaminhoArvore(Perfil p) => Path.Combine(p.Base, "pit.arvore");

    public static string NomeProcessoSeguro(Process p)
    {
        try { return p.ProcessName; }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { return ""; /* saiu: sem nome */ }
    }

    public static string[] NomesAceitos(Perfil p) =>
        p.EhJava ? ["java", "javaw"]
        : p.EhComando ? [ComandoApp.NomeProcessoShell(p)]
        : p.EhTomcat ? [So.Shell, "java", "javaw"]
        : [So.Shell, "node"];

    public static void Gravar(Perfil p, Process child)
    {
        var pidPai = child.Id;
        long? inicio = null;
        var nomePai = NomeProcessoSeguro(child);
        try
        {
            inicio = So.Inicio(child);
            Directory.CreateDirectory(p.Base);
            File.WriteAllText(Caminho(p), pidPai + "|" + inicio);
            GravarArvore(p, [new EntradaArvore(pidPai, inicio, nomePai)]);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { /* sem arquivo só perde o stop de outra instância */ }

        var rastreamento = new List<EntradaArvore>();
        if (inicio is long ini) rastreamento.Add(new EntradaArvore(pidPai, ini, nomePai));
        var travaLocal = new object();

        void CapturarDescendentes()
        {
            var arvore = ArvoreProcessos.Capturar();
            var encontrados = DescendentesVivos(pidPai, arvore);
            foreach (var jvm in JvmsTomcat(p))
                if (encontrados.All(x => x.Pid != jvm.Pid))
                    encontrados.Add(jvm);
            lock (travaLocal)
            {
                var mudou = false;
                foreach (var item in encontrados)
                {
                    if (rastreamento.All(x => x.Pid != item.Pid || x.Inicio != item.Inicio))
                    {
                        rastreamento.Add(item);
                        mudou = true;
                    }
                }
                if (mudou)
                {
                    var vivos = rastreamento.Where(EntradaViva).ToList();
                    if (vivos.Count > 0 && (Ler(p)?.Pid == pidPai || !File.Exists(Caminho(p))))
                        GravarArvore(p, vivos);
                }
            }
        }

        _ = Task.Run(async () =>
        {
            foreach (var atraso in new[] { 20, 50, 100, 250, 500, 1000, 2000, 3000 })
            {
                await Task.Delay(atraso).ConfigureAwait(false);
                try { CapturarDescendentes(); }
                catch (Exception e) { Diag.Aviso("rastrear descendentes de " + p.Nome, e); }   // laço em segundo plano: falha não derruba, tenta na próxima volta
                try { if (child.HasExited) break; } catch (Exception e) when (So.FalhaDeProcesso(e)) { break; /* sem acesso ao processo: para de rastrear */ }
            }
        });

        child.EnableRaisingEvents = true;
        child.Exited += (_, _) =>
        {
            try
            {
                CapturarDescendentes();
                var atual = Ler(p);
                if (atual is { } regAtual && regAtual.Pid != pidPai && Vivo(regAtual, NomesAceitos(p)))
                    return; // outra execução mais nova já assumiu o pit.pid

                var sobreviventes = new List<EntradaArvore>();
                lock (travaLocal)
                {
                    foreach (var item in rastreamento)
                        if (item.Pid != pidPai && EntradaViva(item) && sobreviventes.All(x => x.Pid != item.Pid))
                            sobreviventes.Add(item);
                }
                foreach (var disco in LerArvore(p))
                {
                    if (disco.Pid != pidPai && EntradaViva(disco) && sobreviventes.All(x => x.Pid != disco.Pid))
                        sobreviventes.Add(disco);
                }
                foreach (var jvm in JvmsTomcat(p))
                    if (jvm.Pid != pidPai && EntradaViva(jvm) && sobreviventes.All(x => x.Pid != jvm.Pid))
                        sobreviventes.Add(jvm);

                if (sobreviventes.Count > 0)
                {
                    AtualizarPrincipal(p, sobreviventes);
                    return;
                }

                if (atual?.Pid == pidPai) Limpar(p);
            }
            catch (Exception e) { Diag.Aviso("fim do processo de " + p.Nome, e); }   // evento do Process: exceção solta derrubaria o runner
        };
    }

    /// <summary>
    /// A regra "Tomcat: somar as JVMs com -Dcatalina.base apontando para a base do perfil" num lugar só
    /// (a JVM pode ter se desligado do wrapper cmd/sh). Perfil que não é Tomcat não tem nenhuma.
    /// </summary>
    static IEnumerable<EntradaArvore> JvmsTomcat(Perfil p, IReadOnlyList<So.ProcessoTomcat>? tomcats = null, IReadOnlySet<int>? ignorar = null) =>
        p.EhTomcat
            ? So.EncontrarProcessosTomcat(p.Base, tomcats, ignorar).Select(j => new EntradaArvore(j.Pid, j.Inicio, j.Nome))
            : [];

    public static Registro? Ler(Perfil p)
    {
        try
        {
            var t = File.ReadAllText(Caminho(p)).Trim().Split('|');
            if (int.TryParse(t[0], out var pid) && pid > 0)
                return new Registro(pid, t.Length > 1 && long.TryParse(t[1], out var i) ? i : null);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { /* sem pit.pid: perfil sem execução registrada */ }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("ler " + Caminho(p), e); }
        return null;
    }

    public static List<EntradaArvore> LerArvore(Perfil p)
    {
        var lista = new List<EntradaArvore>();
        try
        {
            var arq = CaminhoArvore(p);
            if (!File.Exists(arq)) return lista;
            foreach (var linha in File.ReadLines(arq))
            {
                var partes = linha.Trim().Split('|');
                if (partes.Length < 1 || !int.TryParse(partes[0], out var pid) || pid <= 0) continue;
                long? inicio = partes.Length > 1 && long.TryParse(partes[1], out var i) ? i : null;
                var nome = partes.Length > 2 ? partes[2] : "";
                lista.Add(new EntradaArvore(pid, inicio, nome));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("ler " + CaminhoArvore(p), e); }
        return lista;
    }

    static void GravarArvore(Perfil p, IEnumerable<EntradaArvore> entradas)
    {
        try
        {
            Directory.CreateDirectory(p.Base);
            var linhas = entradas.GroupBy(x => x.Pid).Select(g => g.First())
                .Select(x => $"{x.Pid}|{x.Inicio?.ToString() ?? ""}|{x.Nome}");
            File.WriteAllLines(CaminhoArvore(p), linhas);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("gravar " + CaminhoArvore(p), e); }
    }

    /// <summary>Atualiza pit.pid (no formato compatível pid|inicio) e pit.arvore para processos sobreviventes.</summary>
    public static void AtualizarPrincipal(Perfil p, IReadOnlyList<EntradaArvore> ativos)
    {
        if (ativos.Count == 0) return;
        try
        {
            var principal = EscolherPrincipal(ativos, Ler(p)?.Pid);
            Directory.CreateDirectory(p.Base);
            File.WriteAllText(Caminho(p), principal.Pid + "|" + (principal.Inicio?.ToString() ?? ""));
            GravarArvore(p, ativos);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("atualizar " + Caminho(p), e); }
    }

    public static void Limpar(Perfil p)
    {
        ApagarRegistro(Caminho(p));
        ApagarRegistro(CaminhoArvore(p));
    }

    static void ApagarRegistro(string arquivo)
    {
        try { File.Delete(arquivo); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("apagar " + arquivo, e); }
    }

    /// <summary><paramref name="nomes"/> = nomes aceitos do processo, sem extensão (cmd, sh, java).</summary>
    public static bool Vivo(Registro r, IReadOnlyList<string> nomes)
    {
        if (!So.ProcessoVivo(r.Pid)) return false;
        try
        {
            using var pr = Process.GetProcessById(r.Pid);
            if (pr.HasExited) return false;
            if (So.Windows && nomes.Count > 0 && !nomes.Any(n => string.Equals(pr.ProcessName, n, StringComparison.OrdinalIgnoreCase)))
                return false;
            if (!So.Windows && r.Inicio == null && nomes.Count > 0 && !nomes.Any(n => pr.ProcessName == n))
                return false;
            if (r.Inicio is long t)
            {
                try { return So.Inicio(pr) == t; }
                catch (Exception e) when (So.FalhaDeProcesso(e)) { /* sem acesso à hora de início: fica só o nome */ }
            }
            return true;
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { return false; /* saiu ou sem acesso: não vale como vivo */ }
    }

    public static bool EntradaViva(EntradaArvore e)
    {
        if (!So.ProcessoVivo(e.Pid)) return false;
        try
        {
            using var pr = Process.GetProcessById(e.Pid);
            if (pr.HasExited) return false;
            if (So.Windows && !string.IsNullOrEmpty(e.Nome) && !string.Equals(pr.ProcessName, e.Nome, StringComparison.OrdinalIgnoreCase))
                return false;
            if (e.Inicio is long t)
            {
                try { return So.Inicio(pr) == t; }
                catch (Exception ex) when (So.FalhaDeProcesso(ex)) { /* sem acesso à hora de início: vale o nome */ }
            }
            return true;
        }
        catch (Exception ex) when (So.FalhaDeProcesso(ex)) { return false; /* saiu ou sem acesso: não vale como vivo */ }
    }

    public static List<EntradaArvore> DescendentesVivos(int pidRaiz, ArvoreProcessos? arvore = null)
    {
        var lista = new List<EntradaArvore>();
        foreach (var d in So.Descendentes(pidRaiz, arvore))
        {
            if (!So.ProcessoVivo(d)) continue;
            lista.Add(new EntradaArvore(d, So.TentarInicio(d), So.NomeProcesso(d) ?? ""));
        }
        return lista;
    }

    /// <summary>
    /// Resolve todos os processos vivos com ownership confirmado para o perfil (pit.pid, pit.arvore,
    /// descendentes e, para Tomcat, JVMs com -Dcatalina.base apontando para a base do perfil).
    /// </summary>
    public static List<EntradaArvore> ResolverAtivos(
        Perfil p,
        ArvoreProcessos? arvore = null,
        IReadOnlyList<So.ProcessoTomcat>? tomcats = null,
        IReadOnlySet<int>? ignorar = null)
    {
        var encontrados = new Dictionary<int, EntradaArvore>();
        void AdicionarComDescendentes(EntradaArvore item)
        {
            if (ignorar != null && ignorar.Contains(item.Pid)) return;
            if (!EntradaViva(item)) return;
            encontrados[item.Pid] = item;
            foreach (var d in DescendentesVivos(item.Pid, arvore))
            {
                if (ignorar != null && ignorar.Contains(d.Pid)) continue;
                encontrados.TryAdd(d.Pid, d);
            }
        }

        var arvoreDisco = LerArvore(p);
        if (Ler(p) is { } r && (ignorar == null || !ignorar.Contains(r.Pid)))
        {
            var naArvore = arvoreDisco.FirstOrDefault(x => x.Pid == r.Pid && x.Inicio == r.Inicio);
            if (naArvore.Pid > 0 && EntradaViva(naArvore))
                AdicionarComDescendentes(naArvore);
            else if (Vivo(r, NomesAceitos(p)))
                AdicionarComDescendentes(new EntradaArvore(r.Pid, r.Inicio, So.NomeProcesso(r.Pid) ?? ""));
        }

        foreach (var item in arvoreDisco)
            AdicionarComDescendentes(item);

        foreach (var jvm in JvmsTomcat(p, tomcats, ignorar))
            AdicionarComDescendentes(jvm);

        return encontrados.Values.ToList();
    }

    public static EntradaArvore? ResolverPrincipal(
        Perfil p,
        ArvoreProcessos? arvore = null,
        IReadOnlyList<So.ProcessoTomcat>? tomcats = null,
        IReadOnlySet<int>? ignorar = null)
    {
        var ativos = ResolverAtivos(p, arvore, tomcats, ignorar);
        if (ativos.Count == 0) return null;
        return EscolherPrincipal(ativos, Ler(p)?.Pid);
    }

    public static EntradaArvore EscolherPrincipal(IReadOnlyList<EntradaArvore> ativos, int? pidPreferido = null)
    {
        foreach (var item in ativos)
            if (item.Nome.Equals("java", StringComparison.OrdinalIgnoreCase) ||
                item.Nome.Equals("javaw", StringComparison.OrdinalIgnoreCase))
                return item;
        if (pidPreferido is int pref)
        {
            foreach (var item in ativos)
                if (item.Pid == pref) return item;
        }
        return ativos[0];
    }
}

/// <summary>
/// Job Object com KILL_ON_JOB_CLOSE. O handle só fecha quando o processo do runner termina (de qualquer jeito,
/// inclusive kill pelo Gerenciador de Tarefas): aí o Windows derruba os Tomcats/Maven/java filhos. Só Windows.
/// </summary>
static class Job
{
    static readonly IntPtr Handle = Criar();

    public static void Adicionar(Process p)
    {
        if (!So.Windows || Handle == IntPtr.Zero) return;
        try { AssignProcessToJobObject(Handle, p.Handle); }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { /* o filho já saiu: nada a prender no job */ }
    }

    static IntPtr Criar()
    {
        if (!So.Windows) return IntPtr.Zero;
        var h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero) return h;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        var tam = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(tam);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)tam))
            {
                CloseHandle(h);
                return IntPtr.Zero;
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return h;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr atributos, string? nome);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int classe, IntPtr info, uint tamanho);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr processo);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
