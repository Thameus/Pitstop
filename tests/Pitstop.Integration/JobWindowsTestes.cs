using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Pitstop;

namespace Pitstop.Integration;

/// <summary>
/// Validação direta (somente Windows) de <c>CREATE_BREAKAWAY_FROM_JOB</c> em <c>pit up --detach</c>:
/// verifica via Win32 Job Objects que o processo desacoplado sai do Job quando permitido (e sobrevive a
/// <c>TerminateJobObject</c>) e faz fallback sem erro quando o Job proíbe breakaway.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class JobWindowsTestes
{
    const uint JobObjectLimitBreakawayOk = 0x0800;
    const uint JobObjectLimitKillOnJobClose = 0x2000;
    const uint ProcessQueryLimitedInformation = 0x1000;

    public static async Task ExecutarAsync(
        Action<bool, string> checar,
        string exeTeste,
        string cliDll,
        string raiz,
        string pastaTrabalho,
        Func<string[], Task<(int Codigo, string Stdout, string Stderr)>> executarCli,
        List<int> pidsLimpeza)
    {
        var pOk = Config.LerPerfil(Config.Ler(), "job-ok-102");
        var pRestrito = Config.LerPerfil(Config.Ler(), "job-restrito-102");

        // 1) Job com BREAKAWAY_OK: processo desacoplado fica fora do Job e sobrevive ao TerminateJobObject.
        var hJobOk = CriarJob(permitirBreakaway: true);
        var fechouJobOk = false;
        try
        {
            var sinalOk = Path.Combine(pastaTrabalho, "job-ok-sinal.txt");
            var resOk = await ExecutarNoJobAsync(hJobOk, exeTeste, sinalOk, raiz, cliDll, "up", "job-ok-102", "--detach");
            checar(resOk.Codigo == 0,
                $"#102 Windows Job com BREAKAWAY_OK: pit up --detach deveria retornar 0 (code={resOk.Codigo}, out='{resOk.Stdout}', err='{resOk.Stderr}')");

            var regOk = PidArquivo.Ler(pOk);
            checar(regOk is { Pid: > 0 } && So.ProcessoVivo(regOk.Value.Pid),
                "#102 Windows Job com BREAKAWAY_OK: processo desacoplado deve estar vivo após helper sair");
            var pidOk = regOk!.Value.Pid;
            pidsLimpeza.Add(pidOk);

            var emJob = EstaNoJob(pidOk, hJobOk);
            checar(!emJob,
                $"#102 Windows Job com BREAKAWAY_OK: IsProcessInJob deveria ser false para pid {pidOk}");

            EncerrarEFecharJob(hJobOk);
            fechouJobOk = true;
            await Task.Delay(500);

            checar(So.ProcessoVivo(pidOk),
                $"#102 Windows Job com BREAKAWAY_OK: pid {pidOk} deveria sobreviver após TerminateJobObject");

            var downOk = await executarCli(["down", "job-ok-102"]);
            checar(downOk.Codigo == 0 && !So.ProcessoVivo(pidOk),
                $"#102 Windows Job com BREAKAWAY_OK: pit down deve encerrar pid {pidOk} (code={downOk.Codigo}, err='{downOk.Stderr}')");
        }
        finally
        {
            if (!fechouJobOk) EncerrarEFecharJob(hJobOk);
        }

        // 2) Job SEM BREAKAWAY_OK: fallback automático sem CREATE_BREAKAWAY_FROM_JOB (não pode falhar com Access Denied).
        var hJobRestrito = CriarJob(permitirBreakaway: false);
        try
        {
            var sinalRestrito = Path.Combine(pastaTrabalho, "job-restrito-sinal.txt");
            var resRestrito = await ExecutarNoJobAsync(hJobRestrito, exeTeste, sinalRestrito, raiz, cliDll, "up", "job-restrito-102", "--detach");
            checar(resRestrito.Codigo == 0 &&
                resRestrito.Stdout.Contains("permaneceu no Job do terminal (sem breakaway)", StringComparison.Ordinal),
                $"#102 Windows Job sem BREAKAWAY_OK: fallback deveria iniciar sem ERROR_ACCESS_DENIED e avisar no terminal (code={resRestrito.Codigo}, out='{resRestrito.Stdout}', err='{resRestrito.Stderr}')");

            var regRestrito = PidArquivo.Ler(pRestrito);
            checar(regRestrito is { Pid: > 0 } && So.ProcessoVivo(regRestrito.Value.Pid),
                "#102 Windows Job sem BREAKAWAY_OK: processo deveria subir via fallback");
            var pidRestrito = regRestrito!.Value.Pid;
            pidsLimpeza.Add(pidRestrito);

            var downRestrito = await executarCli(["down", "job-restrito-102"]);
            checar(downRestrito.Codigo == 0 && !So.ProcessoVivo(pidRestrito),
                $"#102 Windows Job sem BREAKAWAY_OK: pit down deve encerrar pid {pidRestrito} (code={downRestrito.Codigo}, err='{downRestrito.Stderr}')");
        }
        finally
        {
            EncerrarEFecharJob(hJobRestrito);
        }
    }

    static async Task<(int Codigo, string Stdout, string Stderr)> ExecutarNoJobAsync(
        IntPtr hJob, string exeTeste, string sinalArquivo, string raiz, string cliDll, params string[] cliArgs)
    {
        if (File.Exists(sinalArquivo)) File.Delete(sinalArquivo);
        var psi = new ProcessStartInfo
        {
            FileName = exeTeste,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--job-helper-windows");
        psi.ArgumentList.Add("--sinal");
        psi.ArgumentList.Add(sinalArquivo);
        psi.ArgumentList.Add("--raiz");
        psi.ArgumentList.Add(raiz);
        psi.ArgumentList.Add("--cli-dll");
        psi.ArgumentList.Add(cliDll);
        foreach (var a in cliArgs) psi.ArgumentList.Add(a);

        using var helper = Process.Start(psi) ?? throw new Exception("não iniciou --job-helper-windows");
        try
        {
            if (!AssignProcessToJobObject(hJob, helper.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject falhou no teste #102");
            File.WriteAllText(sinalArquivo, "go");

            var stdoutTask = helper.StandardOutput.ReadToEndAsync();
            var stderrTask = helper.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await helper.WaitForExitAsync(cts.Token);
            return (helper.ExitCode, (await stdoutTask).Trim(), (await stderrTask).Trim());
        }
        catch
        {
            try { if (!helper.HasExited) helper.Kill(true); } catch { }
            throw;
        }
    }

    static IntPtr CriarJob(bool permitirBreakaway)
    {
        var h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject falhou no teste #102");

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = permitirBreakaway
            ? (JobObjectLimitKillOnJobClose | JobObjectLimitBreakawayOk)
            : JobObjectLimitKillOnJobClose;

        var tam = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(tam);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)tam))
            {
                var err = Marshal.GetLastWin32Error();
                CloseHandle(h);
                throw new Win32Exception(err, "SetInformationJobObject falhou no teste #102");
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return h;
    }

    static bool EstaNoJob(int pid, IntPtr hJob)
    {
        var hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProc == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"OpenProcess falhou para pid {pid}");
        try
        {
            if (!IsProcessInJob(hProc, hJob, out var emJob))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"IsProcessInJob falhou para pid {pid}");
            return emJob;
        }
        finally { CloseHandle(hProc); }
    }

    static void EncerrarEFecharJob(IntPtr hJob)
    {
        if (hJob == IntPtr.Zero) return;
        _ = TerminateJobObject(hJob, 1);
        _ = CloseHandle(hJob);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr atributos, string? nome);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetInformationJobObject(IntPtr job, int classe, IntPtr info, uint tamanho);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr processo);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsProcessInJob(IntPtr processo, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint acesso, [MarshalAs(UnmanagedType.Bool)] bool herdar, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);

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
