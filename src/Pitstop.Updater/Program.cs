using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Pitstop.Install;

namespace Pitstop.Updater;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Any(a => a.Equals("--smoke-blocker", StringComparison.OrdinalIgnoreCase)))
                return SmokeBlocker();
            if (args.Any(a => a.Equals("--smoke-update", StringComparison.OrdinalIgnoreCase)))
                return SmokeUpdate(args);
            if (args.Any(a => a.Equals("--smoke-rollback", StringComparison.OrdinalIgnoreCase)))
                return SmokeRollback(args);

            Aplicar(args);
            return 0;
        }
        catch (Exception ex)
        {
            InstalacaoLog.Registrar("ERRO: " + ex);
            MostrarErro("A atualização do Pitstop falhou.\n\n" + ex.Message +
                        "\n\nConsulte o log: " + InstalacaoLog.Arquivo +
                        "\n\nA instalação anterior foi preservada sempre que possível.");
            return 20;
        }
    }

    static void Aplicar(string[] args)
    {
        var pacote = Caminhos.Argumento(args, "--package") ?? throw new ArgumentException("Falta --package.");
        var destino = Caminhos.Expandir(Caminhos.Argumento(args, "--destination") ?? throw new ArgumentException("Falta --destination."));
        var sha256 = Caminhos.Argumento(args, "--sha256") ?? throw new ArgumentException("Falta --sha256.");
        var pidTxt = Caminhos.Argumento(args, "--parent-pid");
        var reiniciar = args.Any(a => a.Equals("--restart", StringComparison.OrdinalIgnoreCase));
        var limpar = Caminhos.Argumento(args, "--cleanup");

        Environment.CurrentDirectory = Path.GetTempPath();
        InstalacaoLog.Registrar($"Iniciando atualização em {destino}.");

        if (!File.Exists(pacote)) throw new FileNotFoundException("Pacote de atualização não encontrado.", pacote);

        VerificarSha256(pacote, sha256);

        // Mutex, extração, espera, troca transacional e registro ficam em Pitstop.Install.Core
        // (o mesmo código do Pitstop-Setup.exe --update).
        Atualizacao.Executar(destino, trabalho => ZipSeguro.Extrair(pacote, trabalho), pidTxt, reiniciar);

        if (!string.IsNullOrWhiteSpace(limpar)) AgendarLimpeza(limpar!);
        InstalacaoLog.Registrar("Atualização concluída.");
    }

    static void VerificarSha256(string arquivo, string esperado)
    {
        esperado = esperado.Trim().ToLowerInvariant();
        if (esperado.Length != 64 || esperado.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException("SHA-256 esperado é inválido.");

        using var stream = File.OpenRead(arquivo);
        var atual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!string.Equals(atual, esperado, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O SHA-256 do pacote mudou depois do download.");
    }

    static void AgendarLimpeza(string caminho)
    {
        try
        {
            var full = Path.GetFullPath(caminho);
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!Caminhos.Dentro(full, temp)) return;

            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = temp,
                Arguments = $"/d /c timeout /t 3 /nobreak >nul & rmdir /s /q \"{full}\""
            };
            Process.Start(psi)?.Dispose();
        }
        catch { }
    }

    static void MostrarErro(string texto)
    {
        try { MessageBoxW(IntPtr.Zero, texto, "Pitstop - atualização", 0x10); } catch { }
    }

    static int SmokeBlocker()
    {
        var destino = Path.Combine(Path.GetTempPath(), "pitstop-updater-blocker-" + Guid.NewGuid().ToString("N"));
        Process? bloqueador = null;
        try
        {
            var app = Path.Combine(destino, "app");
            Directory.CreateDirectory(app);
            var pit = Path.Combine(app, "pit.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), pit, true);
            bloqueador = Process.Start(new ProcessStartInfo(pit)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = app,
                Arguments = "/d /c ping 127.0.0.1 -n 20 >nul"
            });
            if (bloqueador == null) return 31;
            Thread.Sleep(300);

            try
            {
                Bloqueadores.Aguardar(destino);
                return 32;
            }
            catch (IOException ex)
            {
                return ex.Message.Contains("PID " + bloqueador.Id, StringComparison.Ordinal) ? 0 : 33;
            }
        }
        catch { return 34; }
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

    static int SmokeUpdate(string[] args)
    {
        var pacote = Caminhos.Argumento(args, "--package");
        var sha = Caminhos.Argumento(args, "--sha256");
        if (string.IsNullOrWhiteSpace(pacote) || string.IsNullOrWhiteSpace(sha)) return 41;

        var destino = Path.Combine(Path.GetTempPath(), "pitstop-updater-smoke-" + Guid.NewGuid().ToString("N"));
        var cwd = Environment.CurrentDirectory;
        try
        {
            Directory.CreateDirectory(Path.Combine(destino, "app"));
            Directory.CreateDirectory(Path.Combine(destino, "config"));
            File.WriteAllText(Path.Combine(destino, "app", "old.txt"), "old");
            File.WriteAllText(Path.Combine(destino, ".env"), "PRESERVAR=1");
            File.WriteAllText(Path.Combine(destino, "config", "perfis.json"), "{\"perfis\":{\"ok\":{\"tipo\":\"comando\",\"comando\":\"echo ok\"}}}");

            Environment.CurrentDirectory = Path.Combine(destino, "app");
            Aplicar(["--package", pacote, "--sha256", sha, "--destination", destino]);

            if (!File.Exists(Path.Combine(destino, "app", "Pitstop.exe"))) return 42;
            if (File.Exists(Path.Combine(destino, "app", "old.txt"))) return 43;
            if (File.ReadAllText(Path.Combine(destino, ".env")) != "PRESERVAR=1") return 44;
            if (!File.ReadAllText(Path.Combine(destino, "config", "perfis.json")).Contains("\"ok\"")) return 45;
            return 0;
        }
        catch { return 46; }
        finally
        {
            Environment.CurrentDirectory = cwd;
            try { if (Directory.Exists(destino)) Directory.Delete(destino, true); } catch { }
        }
    }

    static int SmokeRollback(string[] args)
    {
        var pacote = Caminhos.Argumento(args, "--package");
        var sha = Caminhos.Argumento(args, "--sha256");
        if (string.IsNullOrWhiteSpace(pacote) || string.IsNullOrWhiteSpace(sha)) return 51;
        var raiz = Path.Combine(Path.GetTempPath(), "pitstop-rollback-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            VerificarSha256(pacote, sha);
            var origem = Path.Combine(raiz, "payload");
            var destino = Path.Combine(raiz, "instalado");
            Directory.CreateDirectory(Path.Combine(destino, "app"));
            Directory.CreateDirectory(Path.Combine(destino, "web"));
            Directory.CreateDirectory(Path.Combine(destino, "config"));
            File.WriteAllText(Path.Combine(destino, "app", "old.txt"), "old app");
            File.WriteAllText(Path.Combine(destino, "web", "old.html"), "old web");
            File.WriteAllText(Path.Combine(destino, "config", "perfis.json"), "{\"perfis\":{\"ok\":{}}}");
            File.WriteAllText(Path.Combine(destino, ".env"), "MANTER=1");
            ZipSeguro.Extrair(pacote, origem);
            var fonte = PacoteLayout.EncontrarRaizPayload(origem);
            var provocouFalha = false;
            try { new TrocaTransacional { AposAtivarPasta = n => { if (n == 1) throw new IOException("Falha simulada após a primeira troca (teste de rollback)."); } }.Executar(fonte, destino, raiz); }
            catch (IOException) { provocouFalha = true; }

            if (!provocouFalha) return 52;
            if (!File.Exists(Path.Combine(destino, "app", "old.txt")) ||
                File.Exists(Path.Combine(destino, "app", "Pitstop.exe"))) return 53;
            if (!File.Exists(Path.Combine(destino, "web", "old.html"))) return 54;
            if (!File.ReadAllText(Path.Combine(destino, "config", "perfis.json")).Contains("ok") ||
                File.ReadAllText(Path.Combine(destino, ".env")) != "MANTER=1") return 55;
            if (Directory.GetDirectories(destino, "*.update-old-*").Length != 0) return 56;
            return 0;
        }
        catch (Exception e) { InstalacaoLog.Registrar("Smoke rollback: " + e); return 57; }
        finally
        {
            try { if (Directory.Exists(raiz)) Directory.Delete(raiz, true); } catch { }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
