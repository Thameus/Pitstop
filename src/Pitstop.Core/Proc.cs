using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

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

    /// <summary>
    /// Inicia o processo de forma desacoplada do terminal/processo chamador (usado em <c>pit up --detach</c>):
    /// no Windows cria o processo via CreateProcessW com STARTUPINFOEX/PROC_THREAD_ATTRIBUTE_HANDLE_LIST (fora do Job
    /// Object e sem herdar pipes do chamador); no Linux cria nova sessão via setsid com SIGHUP ignorado e redireciona
    /// stdin/stdout/stderr antes do exec, preservando o PID real.
    /// </summary>
    public static ProcessoDesacoplado DispararDesacoplado(ProcessStartInfo psi, string? arquivoLog = null)
    {
        if (!string.IsNullOrWhiteSpace(arquivoLog))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(arquivoLog));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        if (So.Windows) return DesacopladoWindows.Iniciar(psi, arquivoLog);
        return DispararDesacopladoUnix(psi, arquivoLog);
    }

    static ProcessoDesacoplado DispararDesacopladoUnix(ProcessStartInfo psi, string? arquivoLog)
    {
        var log = string.IsNullOrWhiteSpace(arquivoLog) ? "/dev/null" : Path.GetFullPath(arquivoLog);
        var setsid = File.Exists("/usr/bin/setsid") ? "/usr/bin/setsid"
            : File.Exists("/bin/setsid") ? "/bin/setsid"
            : null;
        var wrapper = new ProcessStartInfo(setsid ?? "/bin/sh")
        {
            WorkingDirectory = psi.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        if (setsid != null)
        {
            wrapper.ArgumentList.Add("--");
            wrapper.ArgumentList.Add("/bin/sh");
        }
        wrapper.ArgumentList.Add("-c");
        wrapper.ArgumentList.Add("log=\"$1\"; shift; trap '' HUP; exec \"$@\" </dev/null >>\"$log\" 2>&1");
        wrapper.ArgumentList.Add("pit-detach");
        wrapper.ArgumentList.Add(log);
        wrapper.ArgumentList.Add(psi.FileName);
        // no Linux todo psi do Pitstop usa ArgumentList (Arguments só existe no cmd /c do Windows)
        foreach (var a in psi.ArgumentList) wrapper.ArgumentList.Add(a);

        wrapper.Environment.Clear();
        foreach (var kv in psi.Environment)
        {
            if (kv.Value != null) wrapper.Environment[kv.Key] = kv.Value;
        }

        try
        {
            var proc = Process.Start(wrapper) ?? throw new ErroRunner("não consegui iniciar " + psi.FileName);
            return ProcessoDesacoplado.DeUnix(proc);
        }
        catch (Win32Exception e) { throw new ErroRunner("não consegui iniciar " + psi.FileName + ": " + e.Message); }
    }

    static async Task<bool> TestarConexao(IPAddress endereco, int porta, CancellationToken ct)
    {
        using var c = new TcpClient(endereco.AddressFamily);
        try
        {
            await c.ConnectAsync(endereco, porta, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            return false; /* recusou, sem suporte ou não respondeu: porta livre neste endereço */
        }
    }

    /// <summary>
    /// Sonda a porta em loopback IPv4 (127.0.0.1) e IPv6 (::1, quando suportado pelo SO) em paralelo com o mesmo
    /// timeout, cancelando a outra sonda assim que qualquer uma confirmar porta ocupada.
    /// </summary>
    public static async Task<bool> PortaOcupada(int porta, int ms = 700)
    {
        if (porta <= 0) return false;
        using var cts = new CancellationTokenSource(ms);
        if (!Socket.OSSupportsIPv6)
            return await TestarConexao(IPAddress.Loopback, porta, cts.Token).ConfigureAwait(false);

        var t4 = TestarConexao(IPAddress.Loopback, porta, cts.Token);
        var t6 = TestarConexao(IPAddress.IPv6Loopback, porta, cts.Token);
        var primeira = await Task.WhenAny(t4, t6).ConfigureAwait(false);
        var outra = primeira == t4 ? t6 : t4;
        if (await primeira.ConfigureAwait(false))
        {
            await cts.CancelAsync().ConfigureAwait(false);
            await outra.ConfigureAwait(false);
            return true;
        }
        return await outra.ConfigureAwait(false);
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
    public readonly record struct RegistroSessao(int Sid, long InicioLider, string BootId);

    static string Caminho(Perfil p) => Path.Combine(p.Base, "pit.pid");
    static string CaminhoArvore(Perfil p) => Path.Combine(p.Base, "pit.arvore");
    static string CaminhoSessao(Perfil p) => Path.Combine(p.Base, "pit.sessao");
    static string CaminhoScript(Perfil p) => Path.Combine(p.Base, "pit.script");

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

    /// <summary>Grava pit.pid e pit.arvore inicial para o processo informado, descartando eventual pit.sessao de execução anterior.</summary>
    public static void Gravar(Perfil p, int pid, long? inicio, string nome)
    {
        try
        {
            Directory.CreateDirectory(p.Base);
            ApagarRegistro(CaminhoSessao(p));
            File.WriteAllText(Caminho(p), pid + "|" + (inicio?.ToString() ?? ""));
            GravarArvore(p, [new EntradaArvore(pid, inicio, nome)]);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { /* sem arquivo só perde o stop de outra instância */ }
    }

    public static void Gravar(Perfil p, Process child)
    {
        var pidPai = child.Id;
        long? inicio = null;
        var nomePai = NomeProcessoSeguro(child);
        try
        {
            inicio = So.Inicio(child);
            Gravar(p, pidPai, inicio, nomePai);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { /* sem arquivo só perde o stop de outra instância */ }

        var rastreamento = new List<EntradaArvore>();
        if (inicio is long ini) rastreamento.Add(new EntradaArvore(pidPai, ini, nomePai));
        var travaLocal = new object();

        void CapturarDescendentes()
        {
            var arvore = ArvoreProcessos.Capturar();
            var encontrados = DescendentesVivos(pidPai, arvore, inicio);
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

    /// <summary>Grava pit.pid, pit.arvore inicial e (no Linux, quando isolada) pit.sessao para um processo lançado no modo --detach.</summary>
    public static void Gravar(Perfil p, ProcessoDesacoplado proc)
    {
        try
        {
            var inicio = proc.Inicio();
            var nomePai = proc.NomeProcesso();
            Gravar(p, proc.Pid, inicio, nomePai);
            TentarRegistrarSessao(p, proc.Pid);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { /* sem arquivo só perde o stop de outra instância */ }
    }

    /// <summary>
    /// Captura sincronamente os descendentes de <paramref name="pidPai"/> (acumulando com entradas vivas já presentes
    /// em pit.arvore, JVMs Tomcat da base e processos da sessão Linux isolada) e persiste em pit.arvore apenas quando houver mudança.
    /// </summary>
    public static void CapturarDescendentesAgora(Perfil p, int pidPai, string? nomeFallback = null, long? inicioMinimoSessao = null)
    {
        try
        {
            var anteriores = LerArvore(p);
            var atual = Ler(p);
            if (atual != null && atual.Value.Pid != pidPai && !anteriores.Any(x => x.Pid == atual.Value.Pid))
                return;

            var arvore = ArvoreProcessos.Capturar();
            var mapa = new Dictionary<int, EntradaArvore>();

            void AdicionarComDescendentes(EntradaArvore item)
            {
                if (!EntradaViva(item)) return;
                mapa.TryAdd(item.Pid, item);
                foreach (var d in DescendentesVivos(item.Pid, arvore, item.Inicio))
                    mapa.TryAdd(d.Pid, d);
            }

            foreach (var ant in anteriores)
            {
                if (EntradaViva(ant))
                {
                    AdicionarComDescendentes(ant);
                }
                else if (ant.Inicio != null)
                {
                    foreach (var d in DescendentesVivos(ant.Pid, arvore, ant.Inicio))
                        mapa.TryAdd(d.Pid, d);
                }
            }

            var entradaPai = new EntradaArvore(pidPai, inicioMinimoSessao ?? So.TentarInicio(pidPai), So.NomeProcesso(pidPai) ?? nomeFallback ?? "");
            if (EntradaViva(entradaPai))
            {
                AdicionarComDescendentes(entradaPai);
            }
            else if (inicioMinimoSessao != null)
            {
                foreach (var d in DescendentesVivos(pidPai, arvore, inicioMinimoSessao))
                    mapa.TryAdd(d.Pid, d);
            }

            foreach (var jvm in JvmsTomcat(p))
                AdicionarComDescendentes(jvm);

            if (OperatingSystem.IsLinux())
            {
                if (LerSessao(p) == null)
                {
                    if (!TentarRegistrarSessao(p, pidPai))
                    {
                        foreach (var item in mapa.Values)
                            if (TentarRegistrarSessao(p, item.Pid))
                                break;
                    }
                }
                foreach (var item in ProcessosSessaoVivos(p))
                    AdicionarComDescendentes(item);
            }

            if (mapa.Count == 0) return;

            var mudou = mapa.Count != anteriores.Count ||
                mapa.Values.Any(novo => !anteriores.Any(ant => ant.Pid == novo.Pid && ant.Inicio == novo.Inicio && ant.Nome == novo.Nome));
            if (mudou)
                GravarArvore(p, mapa.Values);
        }
        catch (Exception e) when (So.FalhaDeProcesso(e)) { Diag.Aviso("capturar descendentes de " + p.Nome, e); }
    }

    public static RegistroSessao? LerSessao(Perfil p) => LerSessaoValidada(p)?.Registro;

    static (RegistroSessao Registro, string Bruto)? LerSessaoValidada(Perfil p)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            var arq = CaminhoSessao(p);
            if (!File.Exists(arq)) return null;
            var bruto = File.ReadAllText(arq).Trim();
            var t = bruto.Split('|');
            if (t.Length != 3 ||
                !int.TryParse(t[0], out var sid) || sid <= 0 ||
                !long.TryParse(t[1], out var inicioLider) || inicioLider < 0 ||
                string.IsNullOrWhiteSpace(t[2]))
            {
                ApagarSessaoSeIgual(p, bruto);
                return null;
            }
            var bootAtual = So.BootIdLinux();
            if (string.IsNullOrEmpty(bootAtual) || !string.Equals(t[2], bootAtual, StringComparison.Ordinal))
            {
                ApagarSessaoSeIgual(p, bruto);
                return null;
            }
            // Se o PID do líder ainda (ou novamente) existe em /proc com outro starttime, o SID foi reciclado.
            if (So.InicioStatLinux(sid) is long inicioAtual && inicioAtual != inicioLider)
            {
                ApagarSessaoSeIgual(p, bruto);
                return null;
            }
            return (new RegistroSessao(sid, inicioLider, t[2]), bruto);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("ler " + CaminhoSessao(p), e); }
        return null;
    }

    static bool TentarRegistrarSessao(Perfil p, int pid)
    {
        if (!OperatingSystem.IsLinux() || pid <= 0) return false;
        var sid = So.SessaoProcesso(pid);
        var atual = So.SessaoAtual();
        if (sid is not int s || s <= 0 || atual is not int a || s == a) return false;
        var bootId = So.BootIdLinux();
        var inicioLider = So.InicioStatLinux(s);
        if (string.IsNullOrEmpty(bootId) || inicioLider is not long iniLider || iniLider < 0) return false;
        if (pid != s && So.InicioStatLinux(pid) is long iniPid && iniLider > iniPid) return false;
        try
        {
            Directory.CreateDirectory(p.Base);
            EscreverAtomico(CaminhoSessao(p), $"{s}|{iniLider}|{bootId}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("gravar " + CaminhoSessao(p), e); return false; }
    }

    static List<EntradaArvore> ProcessosSessaoVivos(Perfil p, IReadOnlySet<int>? ignorar = null)
    {
        if (!OperatingSystem.IsLinux()) return [];
        if (LerSessaoValidada(p) is not var (sessao, bruto) || sessao.Sid <= 0) return [];
        if (So.SessaoAtual() is int minha && sessao.Sid == minha) return [];
        var encontrados = So.ProcessosDaSessao(sessao.Sid, sessao.InicioLider, ignorar)
            .Select(x => new EntradaArvore(x.Pid, x.Inicio, x.Nome))
            .ToList();
        if (encontrados.Count == 0 && ignorar == null)
            ApagarSessaoSeIgual(p, bruto);
        return encontrados;
    }

    static void ApagarSessaoSeIgual(Perfil p, string esperado)
    {
        var arq = CaminhoSessao(p);
        try
        {
            if (!File.Exists(arq)) return;
            if (string.Equals(File.ReadAllText(arq).Trim(), esperado, StringComparison.Ordinal))
                File.Delete(arq);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("apagar " + arq, e); }
    }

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
        var destino = CaminhoArvore(p);
        try
        {
            Directory.CreateDirectory(p.Base);
            var linhas = entradas.GroupBy(x => x.Pid).Select(g => g.First())
                .Select(x => $"{x.Pid}|{x.Inicio?.ToString() ?? ""}|{x.Nome}");
            var conteudo = string.Join(Environment.NewLine, linhas);
            if (conteudo.Length > 0) conteudo += Environment.NewLine;
            EscreverAtomico(destino, conteudo);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("gravar " + destino, e); }
    }

    static void EscreverAtomico(string destino, string conteudo)
    {
        var tmp = destino + ".tmp." + Guid.NewGuid().ToString("N")[..6];
        try
        {
            File.WriteAllText(tmp, conteudo);
            File.Move(tmp, destino, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* melhor esforço ao limpar temporário */ }
            throw;
        }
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
        ApagarRegistro(CaminhoSessao(p));
        ApagarScriptRegistrado(p);
    }

    /// <summary>Anota o script temporário que o processo desacoplado ainda usa, para apagá-lo quando o perfil parar.</summary>
    public static void GravarScript(Perfil p, string script)
    {
        try
        {
            Directory.CreateDirectory(p.Base);
            File.WriteAllText(CaminhoScript(p), script);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diag.Aviso("gravar " + CaminhoScript(p), e); }
    }

    /// <summary>Remove apenas o ponteiro pit.script (usado quando o script temporário já foi descartado antes de concluir).</summary>
    public static void LimparScript(Perfil p) => ApagarRegistro(CaminhoScript(p));

    // só apaga um exec-* dentro da pasta de scripts do próprio perfil: o caminho vem de um arquivo e não é confiável
    static void ApagarScriptRegistrado(Perfil p)
    {
        var arquivo = CaminhoScript(p);
        try
        {
            if (!File.Exists(arquivo)) return;
            var script = Path.GetFullPath(File.ReadAllText(arquivo).Trim());
            var pasta = Path.GetFullPath(Path.Combine(p.Cache, "comando"));
            if (string.Equals(Path.GetDirectoryName(script), pasta.TrimEnd(Path.DirectorySeparatorChar), So.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && Path.GetFileName(script).StartsWith("exec-", StringComparison.Ordinal))
                ComandoApp.ApagarScript(script);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Diag.Aviso("apagar script de " + arquivo, e); }
        ApagarRegistro(arquivo);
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

    public static List<EntradaArvore> DescendentesVivos(int pidRaiz, ArvoreProcessos? arvore = null, long? inicioRaiz = null)
    {
        var lista = new List<EntradaArvore>();
        foreach (var d in So.Descendentes(pidRaiz, arvore, inicioRaiz))
        {
            if (!So.ProcessoVivo(d)) continue;
            var nome = So.NomeProcesso(d) ?? "";
            // conhost.exe é criado pelo subsistema de console do Windows e não representa um processo do perfil
            if (So.Windows && nome.Equals("conhost", StringComparison.OrdinalIgnoreCase)) continue;
            lista.Add(new EntradaArvore(d, So.TentarInicio(d), nome));
        }
        return lista;
    }

    /// <summary>
    /// Filtra entradas ainda vivas e remove PIDs que já são descendentes de outro alvo vivo no mesmo conjunto,
    /// garantindo que <see cref="So.Encerrar"/> sinalize cada processo da árvore uma única vez.
    /// </summary>
    public static List<int> SelecionarRaizesParaEncerrar(
        int pidPrincipal,
        long? inicioPrincipal,
        bool principalVivo,
        IReadOnlyList<EntradaArvore> ativos,
        ArvoreProcessos? arvore = null,
        Func<int, long?>? obterInicio = null,
        Func<EntradaArvore, bool>? verificarViva = null)
    {
        var viva = verificarViva ?? EntradaViva;
        var alvos = new Dictionary<int, long?>();
        if (principalVivo && pidPrincipal > 0)
            alvos[pidPrincipal] = inicioPrincipal;
        foreach (var item in ativos)
        {
            if (item.Pid <= 0 || !viva(item)) continue;
            if (!alvos.TryGetValue(item.Pid, out var ini) || ini == null)
                alvos[item.Pid] = item.Inicio;
        }
        if (alvos.Count <= 1) return alvos.Keys.ToList();

        var snapshot = arvore ?? ArvoreProcessos.Capturar();
        var cobertos = new HashSet<int>();
        foreach (var (alvoPid, alvoInicio) in alvos)
        {
            foreach (var d in So.Descendentes(alvoPid, snapshot, alvoInicio, obterInicio))
                if (alvos.ContainsKey(d)) cobertos.Add(d);
        }

        var raizes = new List<int>();
        if (principalVivo && pidPrincipal > 0 && alvos.ContainsKey(pidPrincipal) && !cobertos.Contains(pidPrincipal))
            raizes.Add(pidPrincipal);
        foreach (var alvoPid in alvos.Keys)
            if (alvoPid != pidPrincipal && !cobertos.Contains(alvoPid))
                raizes.Add(alvoPid);
        return raizes;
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
            foreach (var d in DescendentesVivos(item.Pid, arvore, item.Inicio))
            {
                if (ignorar != null && ignorar.Contains(d.Pid)) continue;
                encontrados.TryAdd(d.Pid, d);
            }
        }

        var arvoreDisco = LerArvore(p);
        var regPid = Ler(p);
        if (regPid is { } r && (ignorar == null || !ignorar.Contains(r.Pid)))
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

        if (OperatingSystem.IsLinux())
        {
            foreach (var item in ProcessosSessaoVivos(p, ignorar))
                AdicionarComDescendentes(item);
        }

        var lista = encontrados.Values.ToList();
        if (arvoreDisco.Count > 0 && lista.Count > 0 && regPid != null && ignorar == null)
        {
            var temNovo = lista.Any(novo => !arvoreDisco.Any(ant => ant.Pid == novo.Pid && ant.Inicio == novo.Inicio));
            if (temNovo && Ler(p) == regPid)
            {
                var mesclados = new Dictionary<int, EntradaArvore>();
                foreach (var ant in arvoreDisco)
                    if (EntradaViva(ant)) mesclados.TryAdd(ant.Pid, ant);
                foreach (var item in lista)
                    mesclados[item.Pid] = item;
                GravarArvore(p, mesclados.Values);
            }
        }

        return lista;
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
/// Job Object com KILL_ON_JOB_CLOSE. O handle só fecha quando o processo do runner termina
/// (de qualquer jeito, inclusive kill pelo Gerenciador de Tarefas): aí o Windows derruba todos os filhos
/// gerenciados pelo runner (Tomcats/Maven/java) sem permitir que escapem do Job e virem órfãos.
/// O modo <c>--detach</c> da CLI (<c>pit</c>) não é anexado a este Job; ele usa <c>CREATE_BREAKAWAY_FROM_JOB</c>
/// (com fallback) apenas para escapar de um Job externo do terminal/CI. Só Windows.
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

    /// <summary>
    /// Cria o Job interno do runner apenas com KILL_ON_JOB_CLOSE para garantir que filhos gerenciados
    /// sejam encerrados quando o runner fechar.
    /// </summary>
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

/// <summary>
/// Representa um processo lançado em modo desacoplado (<c>pit up --detach</c>).
/// No Windows guarda o handle nativo de CreateProcessW (SafeProcessHandle) para consultar saída, ExitCode e
/// hora de início sem depender de Process.GetProcessById (que não expõe ExitCode no .NET).
/// </summary>
public sealed class ProcessoDesacoplado : IDisposable
{
    readonly Process? processoUnix;
    readonly SafeProcessHandle? handleWindows;
    readonly string nomePadrao;

    public int Pid { get; }
    /// <summary>Indica que no Windows <c>CREATE_BREAKAWAY_FROM_JOB</c> foi negado e o processo ficou no Job do chamador.</summary>
    public bool FallbackSemBreakaway { get; }

    ProcessoDesacoplado(int pid, Process? processoUnix, SafeProcessHandle? handleWindows, string nomePadrao, bool fallbackSemBreakaway = false)
    {
        Pid = pid;
        this.processoUnix = processoUnix;
        this.handleWindows = handleWindows;
        this.nomePadrao = nomePadrao;
        FallbackSemBreakaway = fallbackSemBreakaway;
    }

    internal static ProcessoDesacoplado DeUnix(Process proc) =>
        new(proc.Id, proc, null, PidArquivo.NomeProcessoSeguro(proc));

    internal static ProcessoDesacoplado DeWindows(int pid, SafeProcessHandle handle, string nomeExe, bool fallbackSemBreakaway = false) =>
        new(pid, null, handle, nomeExe, fallbackSemBreakaway);

    public long? Inicio()
    {
        try
        {
            if (handleWindows != null && !handleWindows.IsInvalid)
                return DesacopladoWindows.Inicio(handleWindows);
            if (processoUnix != null)
                return So.Inicio(processoUnix);
        }
        catch { }
        return So.TentarInicio(Pid);
    }

    public string NomeProcesso() => So.NomeProcesso(Pid) ?? nomePadrao;

    public bool AguardarSaida(int timeoutMs, out int codigoSaida)
    {
        if (handleWindows != null && !handleWindows.IsInvalid)
            return DesacopladoWindows.AguardarSaida(handleWindows, timeoutMs, out codigoSaida);
        if (processoUnix != null && processoUnix.WaitForExit(timeoutMs))
        {
            codigoSaida = processoUnix.ExitCode;
            return true;
        }
        codigoSaida = 0;
        return false;
    }

    public void Dispose()
    {
        processoUnix?.Dispose();
        handleWindows?.Dispose();
    }
}

/// <summary>
/// Lançamento desacoplado no Windows via CreateProcessW + STARTUPINFOEX/PROC_THREAD_ATTRIBUTE_HANDLE_LIST:
/// herda apenas NUL (stdin) e o arquivo de log (stdout/stderr), sem herdar pipes do processo chamador e sem
/// anexar ao Job Object do Pitstop.
/// </summary>
static class DesacopladoWindows
{
    static readonly IntPtr InvalidHandleValue = new(-1);
    const uint GenericRead = 0x80000000;
    const uint GenericWrite = 0x40000000;
    const uint FileAppendData = 0x00000004;
    const uint FileReadAttributes = 0x00000080;
    const uint Synchronize = 0x00100000;
    const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004; // READ | WRITE | DELETE
    const uint OpenExisting = 3;
    const uint OpenAlways = 4;
    const uint FileAttributeNormal = 0x00000080;
    const int StartfUseStdHandles = 0x00000100;
    const uint CreateNoWindow = 0x08000000;
    const uint CreateBreakawayFromJob = 0x01000000;
    const uint CreateNewProcessGroup = 0x00000200;
    const uint CreateUnicodeEnvironment = 0x00000400;
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const int ErrorAccessDenied = 5;
    const uint WaitObject0 = 0;
    static readonly IntPtr ProcThreadAttributeHandleList = new(0x00020002);

    public static ProcessoDesacoplado Iniciar(ProcessStartInfo psi, string? arquivoLog)
    {
        var sa = new SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
            lpSecurityDescriptor = IntPtr.Zero,
            bInheritHandle = true,
        };

        var hIn = InvalidHandleValue;
        var hOut = InvalidHandleValue;
        var attrList = IntPtr.Zero;
        var attrInicializada = false;
        var handlesPtr = IntPtr.Zero;
        var envPtr = IntPtr.Zero;
        var pi = new PROCESS_INFORMATION();
        var transferiuHandle = false;

        try
        {
            hIn = CreateFileW("NUL", GenericRead, FileShareAll, ref sa, OpenExisting, FileAttributeNormal, IntPtr.Zero);
            if (hIn == InvalidHandleValue)
                throw ErroWin32("abrir NUL para entrada", Marshal.GetLastWin32Error());

            if (string.IsNullOrWhiteSpace(arquivoLog))
            {
                hOut = CreateFileW("NUL", GenericWrite, FileShareAll, ref sa, OpenExisting, FileAttributeNormal, IntPtr.Zero);
                if (hOut == InvalidHandleValue)
                    throw ErroWin32("abrir NUL para saída", Marshal.GetLastWin32Error());
            }
            else
            {
                hOut = CreateFileW(Path.GetFullPath(arquivoLog), FileAppendData | Synchronize | FileReadAttributes,
                    FileShareAll, ref sa, OpenAlways, FileAttributeNormal, IntPtr.Zero);
                if (hOut == InvalidHandleValue)
                    throw ErroWin32("abrir arquivo de log " + arquivoLog, Marshal.GetLastWin32Error());
            }

            var handles = hIn == hOut ? new[] { hIn } : new[] { hIn, hOut };
            handlesPtr = Marshal.AllocHGlobal(IntPtr.Size * handles.Length);
            for (var i = 0; i < handles.Length; i++)
                Marshal.WriteIntPtr(handlesPtr, i * IntPtr.Size, handles[i]);

            var tamAttr = IntPtr.Zero;
            _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref tamAttr);
            if (tamAttr == IntPtr.Zero)
                throw ErroWin32("calcular atributos do processo", Marshal.GetLastWin32Error());
            attrList = Marshal.AllocHGlobal(tamAttr);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref tamAttr))
                throw ErroWin32("inicializar atributos do processo", Marshal.GetLastWin32Error());
            attrInicializada = true;

            if (!UpdateProcThreadAttribute(attrList, 0, ProcThreadAttributeHandleList,
                    handlesPtr, (IntPtr)(IntPtr.Size * handles.Length), IntPtr.Zero, IntPtr.Zero))
                throw ErroWin32("configurar handles herdados", Marshal.GetLastWin32Error());

            envPtr = AlocarBlocoAmbiente(psi.Environment);
            var cmdLineTexto = MontarLinhaComando(psi);
            var cmdLine = new StringBuilder(cmdLineTexto);
            var cwd = string.IsNullOrWhiteSpace(psi.WorkingDirectory) ? null : psi.WorkingDirectory;

            var siEx = new STARTUPINFOEX
            {
                StartupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf<STARTUPINFOEX>(),
                    dwFlags = StartfUseStdHandles,
                    hStdInput = hIn,
                    hStdOutput = hOut,
                    hStdError = hOut,
                },
                lpAttributeList = attrList,
            };

            const uint flags = CreateNoWindow | CreateNewProcessGroup | CreateUnicodeEnvironment | ExtendedStartupInfoPresent;
            var fallbackSemBreakaway = false;
            if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, true, flags | CreateBreakawayFromJob, envPtr, cwd, ref siEx, out pi))
            {
                var erro = Marshal.GetLastWin32Error();
                if (erro == ErrorAccessDenied)
                {
                    Diag.Registrar("[aviso] CREATE_BREAKAWAY_FROM_JOB negado pelo Job Object atual ao iniciar " + psi.FileName + "; tentando sem a flag");
                    fallbackSemBreakaway = true;
                    cmdLine = new StringBuilder(cmdLineTexto);
                    if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, true, flags, envPtr, cwd, ref siEx, out pi))
                        throw ErroWin32("iniciar " + psi.FileName, Marshal.GetLastWin32Error());
                }
                else
                {
                    throw ErroWin32("iniciar " + psi.FileName, erro);
                }
            }

            var nomeExe = Path.GetFileNameWithoutExtension(psi.FileName.Trim().Trim('"'));
            var safeHandle = new SafeProcessHandle(pi.hProcess, ownsHandle: true);
            transferiuHandle = true;
            return ProcessoDesacoplado.DeWindows((int)pi.dwProcessId, safeHandle, nomeExe, fallbackSemBreakaway);
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (!transferiuHandle && pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (attrInicializada) DeleteProcThreadAttributeList(attrList);
            if (attrList != IntPtr.Zero) Marshal.FreeHGlobal(attrList);
            if (handlesPtr != IntPtr.Zero) Marshal.FreeHGlobal(handlesPtr);
            if (envPtr != IntPtr.Zero) Marshal.FreeHGlobal(envPtr);
            if (hOut != InvalidHandleValue && hOut != IntPtr.Zero) CloseHandle(hOut);
            if (hIn != InvalidHandleValue && hIn != IntPtr.Zero) CloseHandle(hIn);
        }
    }

    public static long? Inicio(SafeProcessHandle handle)
    {
        var adquirido = false;
        try
        {
            handle.DangerousAddRef(ref adquirido);
            if (GetProcessTimes(handle.DangerousGetHandle(), out var criacao, out _, out _, out _))
                return DateTime.FromFileTime(criacao).ToUniversalTime().Ticks;
        }
        catch { }
        finally
        {
            if (adquirido) handle.DangerousRelease();
        }
        return null;
    }

    public static bool AguardarSaida(SafeProcessHandle handle, int timeoutMs, out int codigoSaida)
    {
        var adquirido = false;
        try
        {
            handle.DangerousAddRef(ref adquirido);
            var raw = handle.DangerousGetHandle();
            if (WaitForSingleObject(raw, (uint)Math.Max(0, timeoutMs)) == WaitObject0)
            {
                codigoSaida = GetExitCodeProcess(raw, out var code) ? unchecked((int)code) : 1;
                return true;
            }
        }
        finally
        {
            if (adquirido) handle.DangerousRelease();
        }
        codigoSaida = 0;
        return false;
    }

    static ErroRunner ErroWin32(string acao, int codigo) =>
        new("não consegui " + acao + ": " + new Win32Exception(codigo).Message);

    static IntPtr AlocarBlocoAmbiente(IDictionary<string, string?> env)
    {
        var sb = new StringBuilder();
        foreach (var kv in env
                     .Where(kv => !string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                     .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        if (sb.Length == 0) sb.Append('\0');
        sb.Append('\0');
        var bytes = Encoding.Unicode.GetBytes(sb.ToString());
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    static string MontarLinhaComando(ProcessStartInfo psi)
    {
        var exe = psi.FileName.Trim();
        if (exe.Length >= 2 && exe[0] == '"' && exe[^1] == '"') exe = exe[1..^1];
        var sb = new StringBuilder();
        sb.Append(EscaparArg(exe));
        if (psi.ArgumentList.Count > 0)
        {
            foreach (var arg in psi.ArgumentList)
            {
                sb.Append(' ');
                sb.Append(EscaparArg(arg));
            }
        }
        else if (!string.IsNullOrEmpty(psi.Arguments))
        {
            sb.Append(' ');
            sb.Append(psi.Arguments);
        }
        return sb.ToString();
    }

    static string EscaparArg(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return arg;
        var sb = new StringBuilder(arg.Length + 2);
        sb.Append('"');
        var i = 0;
        while (i < arg.Length)
        {
            var barras = 0;
            while (i < arg.Length && arg[i] == '\\')
            {
                barras++;
                i++;
            }
            if (i == arg.Length)
            {
                sb.Append('\\', barras * 2);
            }
            else if (arg[i] == '"')
            {
                sb.Append('\\', barras * 2 + 1);
                sb.Append('"');
                i++;
            }
            else
            {
                sb.Append('\\', barras);
                sb.Append(arg[i]);
                i++;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        ref SECURITY_ATTRIBUTES lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetProcessTimes(
        IntPtr hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr hObject);
}
