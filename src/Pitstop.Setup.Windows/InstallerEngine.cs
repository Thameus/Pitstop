using System.Diagnostics;
using System.Reflection;
using Pitstop.Install;

namespace Pitstop.Setup;

sealed class InstallOptions
{
    public string Destination { get; set; } = "";
    public bool DesktopShortcut { get; set; }
    public bool AddToPath { get; set; } = true;
    public bool LaunchAfterInstall { get; set; } = true;
    public bool DownloadJdk { get; set; }
    public bool DownloadMaven { get; set; }
    public bool DownloadNode { get; set; }
    public string DownloadTomcat { get; set; } = "";
    public string JdkHome { get; set; } = "";
    public string MavenHome { get; set; } = "";
    public string TomcatHome { get; set; } = "";
    public string NodeHome { get; set; } = "";
    public string ProjectsDir { get; set; } = "";
    public bool TestIsolation { get; set; }
}


static class InstallerEngine
{
    public static string NormalizeDestination(string raw) => Caminhos.NormalizarDestino(raw);


    public static int SmokeRootPath()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(root)) return 8;
            var expected = Path.Combine(root, "Pitstop");
            var actual = NormalizeDestination(root);
            if (!string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                return 9;

            var existing = Path.Combine(root, "Apps", "Pitstop");
            if (!string.Equals(NormalizeDestination(existing), Path.GetFullPath(existing), StringComparison.OrdinalIgnoreCase))
                return 10;

            var parent = Path.Combine(root, "Apps");
            var expectedParent = Path.Combine(parent, "Pitstop");
            if (!string.Equals(NormalizeDestination(parent), Path.GetFullPath(expectedParent), StringComparison.OrdinalIgnoreCase))
                return 12;

            return 0;
        }
        catch { return 11; }
    }

    public static int SmokePayload()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "pitstop-setup-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            ExtractPayload(tmp);
            // Mesma lista usada pelo empacotar.ps1 e pelo smoke-package.ps1 (scripts/release/pacote-layout.json).
            if (PacoteLayout.PrimeiroObrigatorioWindowsAusente(tmp) != null)
                return 2;

            var pit = PacoteLayout.Caminho(tmp, "app/pit.exe");
            var psi = new ProcessStartInfo(pit, "status") { UseShellExecute = false, CreateNoWindow = true };
            psi.Environment["PIT_RAIZ"] = tmp;
            psi.Environment["PIT_SEM_AUTOSTART"] = "1";
            using var p = Process.Start(psi);
            if (p == null) return 3;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch { return 4; }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static int SmokeInstall()
    {
        var destino = Path.Combine(Path.GetTempPath(), "pitstop-setup-install-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var o = new InstallOptions
            {
                Destination = destino,
                DesktopShortcut = false,
                AddToPath = false,
                LaunchAfterInstall = false,
                TestIsolation = true
            };
            InstallAsync(o, _ => { }).GetAwaiter().GetResult();

            var final = NormalizeDestination(destino);
            if (PacoteLayout.PrimeiroObrigatorioWindowsAusente(final) != null)
                return 5;

            return 0;
        }
        catch { return 7; }
        finally
        {
            try { if (Directory.Exists(destino)) Directory.Delete(destino, true); } catch { }
        }
    }

    public static int SmokeUpdate()
    {
        var destino = Path.Combine(Path.GetTempPath(), "pitstop-setup-update-smoke-" + Guid.NewGuid().ToString("N"));
        var cwdAnterior = Environment.CurrentDirectory;
        try
        {
            var final = NormalizeDestination(destino);
            Directory.CreateDirectory(Path.Combine(final, "app"));
            Directory.CreateDirectory(Path.Combine(final, "config"));
            File.WriteAllText(Path.Combine(final, "app", "versao-antiga.txt"), "antiga");
            File.WriteAllText(Path.Combine(final, ".env"), "JDK_HOME=C:\\jdk-teste");
            File.WriteAllText(Path.Combine(final, "config", "perfis.json"), "{\"perfis\":{\"teste\":{\"tipo\":\"comando\",\"comando\":\"echo ok\"}}}");

            // Regressão do updater V1: o Setup herdava <raiz>\app como diretório atual
            // e o próprio Windows impedia Directory.Move(app, app.update-old).
            Environment.CurrentDirectory = Path.Combine(final, "app");
            UpdateExisting(["--update", "--destination", destino]);

            if (!File.Exists(Path.Combine(final, "app", "Pitstop.exe"))) return 12;
            if (File.Exists(Path.Combine(final, "app", "versao-antiga.txt"))) return 13;
            if (File.ReadAllText(Path.Combine(final, ".env")) != "JDK_HOME=C:\\jdk-teste") return 14;
            if (!File.ReadAllText(Path.Combine(final, "config", "perfis.json")).Contains("\"teste\"")) return 15;
            if (Caminhos.Dentro(Environment.CurrentDirectory, Path.Combine(final, "app"))) return 17;
            return 0;
        }
        catch { return 16; }
        finally
        {
            Environment.CurrentDirectory = cwdAnterior;
            try { if (Directory.Exists(destino)) Directory.Delete(destino, true); } catch { }
        }
    }

    public static int SmokeUpdateBlocker()
    {
        var destino = Path.Combine(Path.GetTempPath(), "pitstop-setup-blocker-smoke-" + Guid.NewGuid().ToString("N"));
        Process? bloqueador = null;
        try
        {
            var final = NormalizeDestination(destino);
            var app = Path.Combine(final, "app");
            Directory.CreateDirectory(app);
            var pit = Path.Combine(app, "pit.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), pit, true);

            var psi = new ProcessStartInfo(pit)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = app,
                Arguments = "/d /c ping 127.0.0.1 -n 20 >nul"
            };
            bloqueador = Process.Start(psi);
            if (bloqueador == null) return 18;
            Thread.Sleep(300);

            try
            {
                Bloqueadores.Aguardar(final);
                return 19;
            }
            catch (IOException ex)
            {
                return ex.Message.Contains("PID " + bloqueador.Id, StringComparison.Ordinal) ? 0 : 20;
            }
        }
        catch { return 21; }
        finally
        {
            try
            {
                if (bloqueador is { HasExited: false }) bloqueador.Kill(true);
                bloqueador?.WaitForExit(3000);
            }
            catch { }
            bloqueador?.Dispose();
            try { if (Directory.Exists(destino)) Directory.Delete(destino, true); } catch { }
        }
    }

    /// <summary>--update: usa a mesma atualização transacional do Pitstop.Updater (Pitstop.Install.Core),
    /// incluindo a pasta docs, com rollback conjunto em caso de falha.</summary>
    public static void UpdateExisting(string[] args)
    {
        var destinoArg = Caminhos.Argumento(args, "--destination")
            ?? throw new ArgumentException("Falta --destination.");
        var destino = NormalizeDestination(destinoArg);
        var pidTxt = Caminhos.Argumento(args, "--parent-pid");
        var reiniciar = args.Any(a => a.Equals("--restart", StringComparison.OrdinalIgnoreCase));

        Atualizacao.Executar(destino, ExtractPayload, pidTxt, reiniciar);
    }

    public static async Task InstallAsync(InstallOptions o, Action<string> log, CancellationToken ct = default)
    {
        if (!Environment.Is64BitOperatingSystem)
            throw new InvalidOperationException("O Pitstop precisa do Windows 64 bits.");

        var tmp = Path.Combine(Path.GetTempPath(), "pitstop-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            log("Extraindo os arquivos do Pitstop...");
            ExtractPayload(tmp);

            var installScript = Path.Combine(tmp, "instalar.ps1");
            var toolsScript = Path.Combine(tmp, "ferramentas.ps1");
            if (!File.Exists(installScript)) throw new FileNotFoundException("instalar.ps1 não está no payload.");
            if (!File.Exists(toolsScript)) throw new FileNotFoundException("ferramentas.ps1 não está no payload.");

            var destino = NormalizeDestination(o.Destination);
            var installArgs = new List<string>
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", installScript,
                "-Destino", destino, "-Silencioso", "-NaoAbrir"
            };
            if (o.DesktopShortcut) installArgs.Add("-Desktop");
            if (!o.AddToPath) installArgs.Add("-SemPath");
            if (o.TestIsolation)
            {
                installArgs.Add("-SemMenu");
                installArgs.Add("-SemRegistro");
            }

            log("Instalando o Pitstop...");
            await RunAsync("powershell.exe", installArgs, log, ct);

            // Só as opções escolhidas; o comando base (-File ferramentas.ps1 -Destino ...) é montado depois.
            var toolArgs = new List<string>();
            AddSwitch(toolArgs, "-BaixarJdk", o.DownloadJdk);
            AddSwitch(toolArgs, "-BaixarMaven", o.DownloadMaven);
            AddSwitch(toolArgs, "-BaixarNode", o.DownloadNode);
            AddValue(toolArgs, "-BaixarTomcat", o.DownloadTomcat);
            if (!o.DownloadJdk) AddValue(toolArgs, "-JdkHome", o.JdkHome);
            if (!o.DownloadMaven) AddValue(toolArgs, "-MavenHome", o.MavenHome);
            if (string.IsNullOrWhiteSpace(o.DownloadTomcat)) AddValue(toolArgs, "-TomcatHome", o.TomcatHome);
            if (!o.DownloadNode) AddValue(toolArgs, "-NodeHome", o.NodeHome);
            AddValue(toolArgs, "-ProjetosDir", o.ProjectsDir);

            if (toolArgs.Count > 0)
            {
                log("Configurando ferramentas opcionais...");
                var toolCommand = new List<string>
                {
                    "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", toolsScript,
                    "-Destino", destino
                };
                toolCommand.AddRange(toolArgs);
                await RunAsync("powershell.exe", toolCommand, log, ct);
            }

            if (o.LaunchAfterInstall)
            {
                var exe = Path.Combine(destino, "app", "Pitstop.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException("Pitstop.exe não foi instalado.", exe);
                log("Abrindo o Pitstop...");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static void AddSwitch(List<string> a, string name, bool enabled)
    {
        if (enabled) a.Add(name);
    }

    static void AddValue(List<string> a, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        a.Add(name);
        a.Add(value.Trim());
    }

    static void ExtractPayload(string destination)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pitstop.Payload.zip")
            ?? throw new InvalidOperationException("Este executável não contém o payload do Pitstop.");
        ZipSeguro.Extrair(stream, destination);
    }

    static async Task RunAsync(string file, IEnumerable<string> args, Action<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        if (!p.Start()) throw new InvalidOperationException("Não foi possível iniciar " + file);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(file)} terminou com código {p.ExitCode}.");
    }
}
