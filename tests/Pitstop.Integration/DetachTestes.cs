using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Pitstop;

namespace Pitstop.Integration;

/// <summary>
/// Bateria #102: melhorias pendentes da revisão do <c>--detach</c> (#81) — unificação de <c>PidArquivo.Gravar</c>,
/// rotação de logs de detach + <c>pit logs</c>, detecção de falha pós-500 ms, descendentes tardios em <c>pit.arvore</c>
/// + <c>pit.sessao</c> no Linux, <c>--detach</c> / <c>--build</c> / <c>restart -d</c> para Java e npm, e
/// <c>CREATE_BREAKAWAY_FROM_JOB</c> (+ fallback) no Windows.
/// </summary>
internal static class DetachTestes
{
    public static async Task<bool> TentarHelperAsync(string[] args)
    {
        if (Array.IndexOf(args, "--fake-java-app") is int idxFakeJava && idxFakeJava >= 0)
        {
            await HelperJavaAppAsync(args, idxFakeJava);
            return true;
        }
        if (args.Length == 0) return false;
        switch (args[0])
        {
            case "--fake-mvn":
                HelperMvn(args);
                return true;
            case "--fake-npm":
                await HelperNpmAsync(args);
                return true;
            case "--fake-neto-vivo":
                await HelperNetoVivoAsync(args);
                return true;
            case "--fake-neto-tardio":
                await HelperNetoTardioAsync(args);
                return true;
            case "--fake-falha-tardia":
                await HelperFalhaTardiaAsync(args);
                return true;
            case "--job-helper-windows":
                await HelperJobWindowsAsync(args);
                return true;
            case "--fake-rajada-log":
                await HelperRajadaLogAsync(args);
                return true;
            default:
                return false;
        }
    }

    static async Task HelperJavaAppAsync(string[] args, int idxFakeJava)
    {
        string? pidOut = null;
        string? texto = null;
        var sairMs = 0;
        var codigo = 0;
        for (var i = idxFakeJava + 1; i < args.Length; i++)
        {
            if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
            else if (args[i] == "--texto" && i + 1 < args.Length) texto = args[++i];
            else if (args[i] == "--sair-ms" && i + 1 < args.Length) int.TryParse(args[++i], out sairMs);
            else if (args[i] == "--codigo" && i + 1 < args.Length) int.TryParse(args[++i], out codigo);
        }
        if (!string.IsNullOrWhiteSpace(pidOut)) File.WriteAllText(pidOut, Environment.ProcessId.ToString());
        if (!string.IsNullOrWhiteSpace(texto)) { Console.WriteLine(texto); Console.Out.Flush(); }
        if (sairMs > 0) { await Task.Delay(sairMs); Environment.Exit(codigo); }
        await Task.Delay(TimeSpan.FromSeconds(60));
    }

    static void HelperMvn(string[] args)
    {
        string? outFile = null;
        string? pl = null;
        var ehCompile = false;
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i].Trim('"');
            if (a.StartsWith("-Dmdep.outputFile=", StringComparison.Ordinal))
                outFile = a["-Dmdep.outputFile=".Length..].Trim('"');
            else if (a == "-Dmdep.outputFile" && i + 1 < args.Length)
                outFile = args[++i].Trim('"');
            else if (a == "-pl" && i + 1 < args.Length)
                pl = args[++i].Trim('"');
            else if (a == "compile")
                ehCompile = true;
        }
        if (!string.IsNullOrWhiteSpace(outFile))
        {
            var dirOut = Path.GetDirectoryName(Path.GetFullPath(outFile));
            if (!string.IsNullOrEmpty(dirOut)) Directory.CreateDirectory(dirOut);
            File.WriteAllText(outFile, "");
        }
        if (ehCompile)
        {
            var alvoClasses = string.IsNullOrWhiteSpace(pl) || pl == "."
                ? Path.Combine(Environment.CurrentDirectory, "target", "classes")
                : Path.Combine(Environment.CurrentDirectory, pl, "target", "classes");
            Directory.CreateDirectory(alvoClasses);
            File.WriteAllText(Path.Combine(alvoClasses, "compilado.marker"), "ok");
            var marca = Environment.GetEnvironmentVariable("PIT_FAKE_MVN_MARCA");
            if (!string.IsNullOrWhiteSpace(marca)) File.WriteAllText(marca, "mvn-compile-ok");
        }
    }

    static async Task HelperNpmAsync(string[] args)
    {
        if (args.Any(a => a == "build-102"))
        {
            Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "node_modules"));
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "build-npm-102.ok"), "npm-build-ok");
            Console.WriteLine("npm-build-ok-102");
            Console.Out.Flush();
            return;
        }
        var portaArg = 0;
        string? pidOut = null;
        string? texto = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--porta" && i + 1 < args.Length) int.TryParse(args[++i], out portaArg);
            else if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
            else if (args[i] == "--texto" && i + 1 < args.Length) texto = args[++i];
        }
        TcpListener? listener = null;
        try
        {
            if (portaArg > 0)
            {
                listener = new TcpListener(IPAddress.Loopback, portaArg);
                listener.Start();
            }
            if (!string.IsNullOrWhiteSpace(pidOut)) File.WriteAllText(pidOut, Environment.ProcessId.ToString());
            if (!string.IsNullOrWhiteSpace(texto)) Console.WriteLine(texto);
            Console.WriteLine("npm-detach-log-102");
            Console.Out.Flush();
            await Task.Delay(TimeSpan.FromSeconds(60));
        }
        finally
        {
            try { listener?.Stop(); } catch { }
        }
    }

    static async Task HelperNetoVivoAsync(string[] args)
    {
        string? pidOut = null;
        var duracaoMs = 60000;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
            else if (args[i] == "--duracao-ms" && i + 1 < args.Length) int.TryParse(args[++i], out duracaoMs);
        }
        if (!string.IsNullOrWhiteSpace(pidOut)) File.WriteAllText(pidOut, Environment.ProcessId.ToString());
        await Task.Delay(Math.Max(100, duracaoMs));
    }

    static async Task HelperNetoTardioAsync(string[] args)
    {
        var atrasoMs = 900;
        var sairAposMs = 150;
        var duracaoNetoMs = 60000;
        string? pidOut = null;
        string? textoAntes = null;
        string? textoDepois = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--atraso-ms" && i + 1 < args.Length) int.TryParse(args[++i], out atrasoMs);
            else if (args[i] == "--sair-apos-ms" && i + 1 < args.Length) int.TryParse(args[++i], out sairAposMs);
            else if (args[i] == "--duracao-neto-ms" && i + 1 < args.Length) int.TryParse(args[++i], out duracaoNetoMs);
            else if (args[i] == "--pid-out" && i + 1 < args.Length) pidOut = args[++i];
            else if (args[i] == "--texto-antes" && i + 1 < args.Length) textoAntes = args[++i];
            else if (args[i] == "--texto-depois" && i + 1 < args.Length) textoDepois = args[++i];
        }
        if (!string.IsNullOrWhiteSpace(textoAntes)) { Console.WriteLine(textoAntes); Console.Out.Flush(); }
        if (atrasoMs > 0) await Task.Delay(atrasoMs);
        var psiNeto = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? throw new Exception("executável do teste não encontrado"),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psiNeto.ArgumentList.Add("--fake-neto-vivo");
        if (!string.IsNullOrWhiteSpace(pidOut)) { psiNeto.ArgumentList.Add("--pid-out"); psiNeto.ArgumentList.Add(pidOut); }
        psiNeto.ArgumentList.Add("--duracao-ms");
        psiNeto.ArgumentList.Add(duracaoNetoMs.ToString());
        using var neto = Process.Start(psiNeto) ?? throw new Exception("não iniciou neto simulado");
        if (!string.IsNullOrWhiteSpace(textoDepois)) { Console.WriteLine(textoDepois); Console.Out.Flush(); }
        if (!string.IsNullOrWhiteSpace(pidOut))
        {
            var limite = Environment.TickCount64 + 5000;
            while (!File.Exists(pidOut) && Environment.TickCount64 < limite)
                await Task.Delay(50);
        }
        if (sairAposMs > 0) await Task.Delay(sairAposMs);
    }

    static async Task HelperRajadaLogAsync(string[] args)
    {
        var marcador = "PRONTO_RAJADA_102";
        var linhasDepois = 700;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--marcador" && i + 1 < args.Length) marcador = args[++i];
            else if (args[i] == "--linhas" && i + 1 < args.Length) int.TryParse(args[++i], out linhasDepois);
        }
        Console.WriteLine(marcador);
        for (var i = 1; i <= linhasDepois; i++)
            Console.WriteLine($"rajada-ruido-{i}");
        Console.Out.Flush();
        await Task.Delay(TimeSpan.FromSeconds(60));
    }

    static async Task HelperFalhaTardiaAsync(string[] args)
    {
        var atrasoMs = 1100;
        var codigo = 9;
        var erro = "erro-tardio-102";
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--atraso-ms" && i + 1 < args.Length) int.TryParse(args[++i], out atrasoMs);
            else if (args[i] == "--codigo" && i + 1 < args.Length) int.TryParse(args[++i], out codigo);
            else if (args[i] == "--erro" && i + 1 < args.Length) erro = args[++i];
        }
        if (atrasoMs > 0) await Task.Delay(atrasoMs);
        Console.Error.WriteLine(erro);
        Console.Error.Flush();
        Environment.Exit(codigo);
    }

    static async Task HelperJobWindowsAsync(string[] args)
    {
        string? sinal = null;
        string? raizJob = null;
        string? cliDllJob = null;
        var cliArgs = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--sinal" && i + 1 < args.Length && sinal == null) sinal = args[++i];
            else if (args[i] == "--raiz" && i + 1 < args.Length && raizJob == null) raizJob = args[++i];
            else if (args[i] == "--cli-dll" && i + 1 < args.Length && cliDllJob == null) cliDllJob = args[++i];
            else cliArgs.Add(args[i]);
        }
        if (!string.IsNullOrWhiteSpace(sinal))
        {
            var limite = Environment.TickCount64 + 15000;
            while (!File.Exists(sinal) && Environment.TickCount64 < limite)
                await Task.Delay(25);
        }
        var psiCli = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psiCli.ArgumentList.Add(cliDllJob ?? throw new Exception("faltou --cli-dll"));
        foreach (var a in cliArgs) psiCli.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(raizJob)) psiCli.Environment["PIT_RAIZ"] = raizJob;
        using var pCli = Process.Start(psiCli) ?? throw new Exception("não iniciou CLI dentro do Job");
        var outTask = pCli.StandardOutput.ReadToEndAsync();
        var errTask = pCli.StandardError.ReadToEndAsync();
        await pCli.WaitForExitAsync();
        Console.Out.Write(await outTask);
        Console.Error.Write(await errTask);
        Environment.Exit(pCli.ExitCode);
    }

    static int PortaLivre()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    static void MatarSeVivo(int pid)
    {
        if (pid <= 0) return;
        try
        {
            using var pr = Process.GetProcessById(pid);
            if (!pr.HasExited) { pr.Kill(true); pr.WaitForExit(3000); }
        }
        catch { }
    }

    static JsonObject ItemStatus(string json, string nomePerfil) =>
        JsonNode.Parse(json)!.AsArray()
            .OfType<JsonObject>()
            .Single(x => x["nome"]?.ToString() == nomePerfil);

    static async Task<bool> EsperarAsync(Func<Task<bool>> condicao, int timeoutMs = 5000)
    {
        var limite = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < limite)
        {
            if (await condicao()) return true;
            await Task.Delay(50);
        }
        return await condicao();
    }

    static async Task<(int Codigo, string Stdout, string Stderr)> ExecutarCliComEnvAsync(
        string raiz,
        string cliDll,
        IReadOnlyDictionary<string, string>? envExtra,
        params string[] argumentos)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(cliDll);
        foreach (var arg in argumentos) psi.ArgumentList.Add(arg);
        psi.Environment["PIT_RAIZ"] = raiz;
        if (envExtra != null)
            foreach (var (k, v) in envExtra) psi.Environment[k] = v;
        using var proc = Process.Start(psi) ?? throw new Exception("não iniciou a CLI do Pitstop");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, (await stdoutTask).Trim(), (await stderrTask).Trim());
    }

    public static async Task ExecutarAsync(Action<bool, string> checar, string raiz, string cliDll)
    {
        async Task<(int Codigo, string Stdout, string Stderr)> Cli(IReadOnlyDictionary<string, string>? envExtra, params string[] argumentos)
        {
            var tarefa = ExecutarCliComEnvAsync(raiz, cliDll, envExtra, argumentos);
            var concluida = await Task.WhenAny(tarefa, Task.Delay(30000));
            checar(concluida == tarefa, $"#102 CLI travou em: pit {string.Join(' ', argumentos)}");
            return await tarefa;
        }

        var fx = Path.Combine(raiz, "fx102");
        Directory.CreateDirectory(fx);
        var exeTeste = Path.Combine(AppContext.BaseDirectory, So.Exe("Pitstop.Integration"));
        if (!File.Exists(exeTeste))
            exeTeste = Environment.ProcessPath ?? throw new Exception("executável do teste #102 não encontrado");

        // Fixtures autocontidas de Java, Maven, Node/npm e Tomcat.
        var javaHome = Path.Combine(fx, "java-home");
        var javaBin = Path.Combine(javaHome, "bin");
        Directory.CreateDirectory(javaBin);
        foreach (var arqBin in Directory.GetFiles(AppContext.BaseDirectory))
        {
            var nomeArq = Path.GetFileName(arqBin);
            if (nomeArq.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                nomeArq.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                File.Copy(arqBin, Path.Combine(javaBin, nomeArq), overwrite: true);
        }
        var javaExe = Path.Combine(javaBin, So.Exe("java"));
        File.Copy(exeTeste, javaExe, overwrite: true);
        So.GarantirExecutavel(javaExe);

        var mvnHome = Path.Combine(fx, "mvn-home");
        var mvnBin = Path.Combine(mvnHome, "bin");
        Directory.CreateDirectory(mvnBin);
        var mvnLancador = Path.Combine(mvnBin, So.Lancador("mvn"));
        if (So.Windows)
            File.WriteAllText(mvnLancador, $"@echo off\r\n\"{exeTeste}\" --fake-mvn %*\r\n");
        else
        {
            File.WriteAllText(mvnLancador, $"#!/bin/sh\nexec \"{exeTeste}\" --fake-mvn \"$@\"\n");
            So.GarantirExecutavel(mvnLancador);
        }

        var javaMod = Path.Combine(fx, "java-mod");
        Directory.CreateDirectory(Path.Combine(javaMod, "src", "main", "java"));
        File.WriteAllText(Path.Combine(javaMod, "pom.xml"),
            "<project><groupId>com.exemplo</groupId><artifactId>app102</artifactId><version>1.0</version></project>");
        File.WriteAllText(Path.Combine(javaMod, "src", "main", "java", "App102.java"),
            "package com.exemplo; public class App102 { public static void main(String[] a) {} }");
        var pidJavaArq = Path.Combine(fx, "java102.pid");
        var marcaBuildJava = Path.Combine(fx, "build-java-102.ok");

        var nodeHome = Path.Combine(fx, "node-home");
        Directory.CreateDirectory(nodeHome);
        File.WriteAllText(Path.Combine(nodeHome, So.Exe("node")), "fake-node");
        var npmLancador = Path.Combine(nodeHome, So.Lancador("npm"));
        if (So.Windows)
            File.WriteAllText(npmLancador, $"@echo off\r\n\"{exeTeste}\" --fake-npm %*\r\n");
        else
        {
            File.WriteAllText(npmLancador, $"#!/bin/sh\nexec \"{exeTeste}\" --fake-npm \"$@\"\n");
            So.GarantirExecutavel(npmLancador);
        }
        var npmPasta = Path.Combine(fx, "npm-app");
        Directory.CreateDirectory(npmPasta);
        File.WriteAllText(Path.Combine(npmPasta, "package.json"),
            """{"name":"app-102","scripts":{"start":"dev-102","build-102":"build"}}""");
        var portaNpm = PortaLivre();
        var pidNpmArq = Path.Combine(fx, "npm102.pid");

        var tomcatFake = Path.Combine(fx, "tomcat-102");
        Directory.CreateDirectory(Path.Combine(tomcatFake, "bin"));
        Directory.CreateDirectory(Path.Combine(tomcatFake, "conf"));
        var portaTc = PortaLivre();
        var pidTcArq = Path.Combine(fx, "tc102.pid");
        if (So.Windows)
            File.WriteAllText(Path.Combine(tomcatFake, "bin", "catalina.bat"),
                $"@echo off\r\nif \"%1\"==\"stop\" exit /b 0\r\necho Server startup in [120] milliseconds\r\necho tomcat-detach-log-102\r\n\"{exeTeste}\" --fake-tomcat-jvm \"-Dcatalina.base=%CATALINA_BASE%\" --porta {portaTc} --pid-out \"{pidTcArq}\"\r\n");
        else
        {
            File.WriteAllText(Path.Combine(tomcatFake, "bin", "catalina.sh"),
                $"#!/bin/sh\nif [ \"$1\" = \"stop\" ]; then exit 0; fi\necho 'Server startup in [120] milliseconds'\necho 'tomcat-detach-log-102'\nexec \"{exeTeste}\" --fake-tomcat-jvm \"-Dcatalina.base=$CATALINA_BASE\" --porta {portaTc} --pid-out \"{pidTcArq}\"\n");
            So.GarantirExecutavel(Path.Combine(tomcatFake, "bin", "catalina.sh"));
        }
        File.WriteAllText(Path.Combine(tomcatFake, "conf", "server.xml"),
            "<Server port=\"8005\"><Service name=\"Catalina\"><Connector port=\"8080\" protocol=\"HTTP/1.1\" /></Service></Server>");

        var pastaCmd = Path.Combine(fx, "cmd");
        Directory.CreateDirectory(pastaCmd);
        var pidNeto1Arq = Path.Combine(fx, "neto1.pid");
        var pidNeto2Arq = Path.Combine(fx, "neto2.pid");

        var cfg = new JsonObject
        {
            ["tomcatHome"] = tomcatFake,
            ["javaHome"] = javaHome,
            ["mavenHome"] = mvnHome,
            ["basesDir"] = Path.Combine(fx, "bases"),
            ["perfis"] = new JsonObject
            {
                ["java-102"] = new JsonObject
                {
                    ["tipo"] = "java",
                    ["mainClass"] = "com.exemplo.App102",
                    ["modulo"] = javaMod,
                    ["trabalho"] = javaMod,
                    ["javaHome"] = javaHome,
                    ["mavenHome"] = mvnHome,
                    ["prontoLog"] = "JAVA_PRONTO_102",
                    ["args"] = $"--fake-java-app --pid-out \"{pidJavaArq}\" --texto JAVA_PRONTO_102",
                },
                ["java-semlog-102"] = new JsonObject
                {
                    ["tipo"] = "java",
                    ["mainClass"] = "com.exemplo.App102",
                    ["modulo"] = javaMod,
                    ["trabalho"] = javaMod,
                    ["javaHome"] = javaHome,
                },
                ["npm-102"] = new JsonObject
                {
                    ["tipo"] = "npm",
                    ["pasta"] = npmPasta,
                    ["nodeHome"] = nodeHome,
                    ["script"] = "start",
                    ["build"] = "npm run build-102",
                    ["porta"] = portaNpm,
                    ["prontoLog"] = "NPM_PRONTO_102",
                    ["args"] = $"--porta {portaNpm} --pid-out \"{pidNpmArq}\" --texto NPM_PRONTO_102",
                },
                ["tc-102"] = new JsonObject
                {
                    ["tipo"] = "tomcat",
                    ["porta"] = portaTc,
                    ["portaShutdown"] = PortaLivre(),
                    ["artefatos"] = new JsonArray(),
                },
                ["falha-criterio-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "APP_PRONTO_102",
                    ["comando"] = $"\"{exeTeste}\" --fake-falha-tardia --atraso-ms 1200 --codigo 9 --erro erro-tardio-criterio-102",
                },
                ["falha-sem-criterio-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["comando"] = $"\"{exeTeste}\" --fake-falha-tardia --atraso-ms 1000 --codigo 11 --erro erro-tardio-sem-criterio-102",
                },
                ["pronto-rapido-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "APP_PRONTO_RAPIDO_102",
                    ["comando"] = So.Windows ? "echo APP_PRONTO_RAPIDO_102\nping 127.0.0.1 -t >nul" : "echo APP_PRONTO_RAPIDO_102\nsleep 60",
                },
                ["timeout-sem-pronto-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "NUNCA_APARECE_102",
                    ["comando"] = So.Windows ? "echo SEM_PRONTO_102\nping 127.0.0.1 -t >nul" : "echo SEM_PRONTO_102\nsleep 60",
                },
                ["neto-tardio-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["comando"] = $"\"{exeTeste}\" --fake-neto-tardio --atraso-ms 900 --sair-apos-ms 150 --pid-out \"{pidNeto1Arq}\"",
                },
                ["neto-pos-cli-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "WRAPPER_PRONTO_102",
                    ["comando"] = $"\"{exeTeste}\" --fake-neto-tardio --atraso-ms 1200 --sair-apos-ms 100 --texto-antes WRAPPER_PRONTO_102 --pid-out \"{pidNeto2Arq}\"",
                },
                ["job-ok-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "JOB_OK_102",
                    ["comando"] = So.Windows ? "echo JOB_OK_102\nping 127.0.0.1 -t >nul" : "echo JOB_OK_102\nsleep 60",
                },
                ["job-restrito-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "JOB_OK_102",
                    ["comando"] = So.Windows ? "echo JOB_OK_102\nping 127.0.0.1 -t >nul" : "echo JOB_OK_102\nsleep 60",
                },
                ["rajada-102"] = new JsonObject
                {
                    ["tipo"] = "comando",
                    ["pasta"] = pastaCmd,
                    ["shell"] = "auto",
                    ["prontoLog"] = "PRONTO_RAJADA_102",
                    ["comando"] = $"\"{exeTeste}\" --fake-rajada-log --marcador PRONTO_RAJADA_102 --linhas 700",
                },
            },
        };
        File.WriteAllText(Config.Arquivo, cfg.ToJsonString(JsonAux.Indentado) + "\n");
        var envAnterior = File.Exists(Env.Arquivo) ? File.ReadAllText(Env.Arquivo) : null;
        File.WriteAllText(Env.Arquivo, "STOP_TIMEOUT_SEG=2\n");

        var pids = new List<int>();
        try
        {
            var cfgLida = Config.Ler();
            var pJava = Config.LerPerfil(cfgLida, "java-102");
            var pNpm = Config.LerPerfil(cfgLida, "npm-102");
            var pTc = Config.LerPerfil(cfgLida, "tc-102");

            var catalinaPreservado = TestarPidUnificadoERotacao(checar, pJava, pNpm, pTc);

            var logsSemJava = await Cli(null, "logs", "java-semlog-102");
            checar(logsSemJava.Codigo != 0, "#102 pit logs em Java sem nenhum log persistido deve retornar erro");

            await TestarFalhaPos500MsAsync(checar, Cli, cfgLida, pids);
            await TestarCancelamentoERajadaDetachAsync(checar, Cli, cfgLida, cliDll, raiz, pids);
            await TestarDescendentesTardiosAsync(checar, Cli, cfgLida, pidNeto1Arq, pidNeto2Arq, pids);
            if (OperatingSystem.IsLinux())
                await TestarSessaoObsoletaLinuxAsync(checar, Cli, cfgLida, exeTeste, fx, pids);
            await ArvoreProcessosTestes.ExecutarAsync(checar, fx, exeTeste, pids);
            await TestarJavaENpmETomcatAsync(checar, Cli, marcaBuildJava, pidJavaArq, npmPasta, portaNpm, pidNpmArq, catalinaPreservado, pidTcArq, pids);

            if (OperatingSystem.IsWindows())
            {
                await JobWindowsTestes.ExecutarAsync(
                    checar, exeTeste, cliDll, raiz, fx,
                    cliArgs => Cli(null, cliArgs),
                    pids);
            }

            Console.WriteLine("OK #102 detach: PidArquivo.Gravar unificado, rotação de logs + pit logs, falha pós-500 ms, cancelamento/leitor incremental >=500 ms, árvore contra reúso de PID, SIGTERM único, descendentes tardios/sessão, Java/npm --detach --build e restart -d" +
                (OperatingSystem.IsWindows() ? " e CREATE_BREAKAWAY_FROM_JOB (+ fallback)" : ""));
        }
        finally
        {
            foreach (var pid in pids) MatarSeVivo(pid);
            if (envAnterior != null) File.WriteAllText(Env.Arquivo, envAnterior);
            else try { File.Delete(Env.Arquivo); } catch { }
        }
    }

    static string TestarPidUnificadoERotacao(Action<bool, string> checar, Perfil pJava, Perfil pNpm, Perfil pTc)
    {
        // 1) Unificação de PidArquivo.Gravar(Perfil, int, long?, string).
        PidArquivo.Gravar(pJava, 424242, 987654321L, "java");
        var regUni = PidArquivo.Ler(pJava);
        var arvUni = PidArquivo.LerArvore(pJava);
        checar(regUni is { Pid: 424242, Inicio: 987654321L } &&
            arvUni.Count == 1 && arvUni[0].Pid == 424242 && arvUni[0].Inicio == 987654321L && arvUni[0].Nome == "java",
            "#102 PidArquivo.Gravar(perfil, pid, inicio, nome) deve gravar pit.pid e pit.arvore consistentes");
        PidArquivo.Gravar(pJava, 424243, null, "java");
        checar(PidArquivo.Ler(pJava) is { Pid: 424243, Inicio: null },
            "#102 PidArquivo.Gravar com inicio nulo deve gravar pid| legível");
        PidArquivo.Limpar(pJava);

        // 2) Rotação de logs de detach (>10 arquivos) para Java, npm e Tomcat preservando catalina*.log.
        var dirLogJava = LogArquivoComando.Diretorio(pJava);
        Directory.CreateDirectory(dirLogJava);
        File.WriteAllText(Path.Combine(dirLogJava, "detach.log"), "legado-java");
        File.SetLastWriteTimeUtc(Path.Combine(dirLogJava, "detach.log"), DateTime.UtcNow.AddMinutes(-20));
        for (var i = 1; i <= 12; i++)
        {
            var arq = LogArquivoComando.ReservarArquivo(pJava, "detach-");
            File.WriteAllText(arq, "java-rot-" + i);
            File.SetLastWriteTimeUtc(arq, DateTime.UtcNow.AddSeconds(i - 15));
        }
        checar(LogArquivoComando.Arquivos(pJava).Length == LogArquivoComando.MaxArquivos &&
            LogArquivoComando.LerUltimo(pJava).Any(l => l.Contains("java-rot-12", StringComparison.Ordinal)),
            $"#102 rotação Java deve manter {LogArquivoComando.MaxArquivos} arquivos e ler o mais recente");

        for (var i = 1; i <= 12; i++)
        {
            var arq = LogArquivoComando.ReservarArquivo(pNpm, "detach-");
            File.WriteAllText(arq, "npm-rot-" + i);
            File.SetLastWriteTimeUtc(arq, DateTime.UtcNow.AddSeconds(i - 15));
        }
        checar(LogArquivoComando.Arquivos(pNpm).Length == LogArquivoComando.MaxArquivos &&
            LogArquivoComando.LerUltimo(pNpm).Any(l => l.Contains("npm-rot-12", StringComparison.Ordinal)),
            $"#102 rotação npm deve manter {LogArquivoComando.MaxArquivos} arquivos e ler o mais recente");

        var dirLogTc = Path.Combine(pTc.Base, "logs");
        Directory.CreateDirectory(dirLogTc);
        var catalinaPreservado = Path.Combine(dirLogTc, "catalina.2026-01-01.log");
        File.WriteAllText(catalinaPreservado, "catalina-preservado-102");
        File.SetLastWriteTimeUtc(catalinaPreservado, DateTime.UtcNow.AddMinutes(-30));
        File.WriteAllText(Path.Combine(dirLogTc, "pit-detach.log"), "legado-tc");
        File.SetLastWriteTimeUtc(Path.Combine(dirLogTc, "pit-detach.log"), DateTime.UtcNow.AddMinutes(-25));
        for (var i = 1; i <= 12; i++)
        {
            var arq = LogArquivoComando.ReservarArquivoEm(dirLogTc, "pit-detach*.log", "pit-detach-");
            File.WriteAllText(arq, "tc-rot-" + i);
            File.SetLastWriteTimeUtc(arq, DateTime.UtcNow.AddSeconds(i - 15));
        }
        checar(Directory.GetFiles(dirLogTc, "pit-detach*.log").Length == LogArquivoComando.MaxArquivos &&
            File.Exists(catalinaPreservado) &&
            Tomcat.LerUltimoLog(pTc).Any(l => l.Contains("tc-rot-12", StringComparison.Ordinal)),
            "#102 rotação Tomcat deve manter 10 pit-detach*.log, preservar catalina*.log e ler o mais recente");
        File.SetLastWriteTimeUtc(catalinaPreservado, DateTime.UtcNow.AddMinutes(5));
        checar(Tomcat.LerUltimoLog(pTc).Any(l => l.Contains("catalina-preservado-102", StringComparison.Ordinal)),
            "#102 Tomcat.LerUltimoLog deve escolher catalina*.log quando ele for mais recente que pit-detach*.log");
        File.SetLastWriteTimeUtc(catalinaPreservado, DateTime.UtcNow.AddMinutes(-30));
        return catalinaPreservado;
    }

    static async Task TestarFalhaPos500MsAsync(
        Action<bool, string> checar,
        Func<IReadOnlyDictionary<string, string>?, string[], Task<(int Codigo, string Stdout, string Stderr)>> cli,
        JsonObject cfgLida,
        List<int> pids)
    {
        var falhaCrit = await cli(null, ["up", "falha-criterio-102", "--detach"]);
        var pFalhaCrit = Config.LerPerfil(cfgLida, "falha-criterio-102");
        checar(falhaCrit.Codigo != 0 &&
            falhaCrit.Stderr.Contains("falhou logo ao iniciar", StringComparison.Ordinal) &&
            falhaCrit.Stderr.Contains("erro-tardio-criterio-102", StringComparison.Ordinal) &&
            PidArquivo.Ler(pFalhaCrit) == null &&
            PidArquivo.LerArvore(pFalhaCrit).Count == 0 &&
            PidArquivo.LerSessao(pFalhaCrit) == null &&
            PidArquivo.ResolverAtivos(pFalhaCrit).Count == 0 &&
            (!Directory.Exists(Path.Combine(pFalhaCrit.Cache, "comando")) || Directory.GetFiles(Path.Combine(pFalhaCrit.Cache, "comando"), "exec-*").Length == 0),
            $"#102 falha após 1,2 s com critério deve retornar erro com resumo e limpeza total (code={falhaCrit.Codigo}, err='{falhaCrit.Stderr}')");

        var falhaSem = await cli(null, ["up", "falha-sem-criterio-102", "--detach"]);
        var pFalhaSem = Config.LerPerfil(cfgLida, "falha-sem-criterio-102");
        checar(falhaSem.Codigo != 0 &&
            falhaSem.Stderr.Contains("falhou logo ao iniciar", StringComparison.Ordinal) &&
            falhaSem.Stderr.Contains("erro-tardio-sem-criterio-102", StringComparison.Ordinal) &&
            PidArquivo.Ler(pFalhaSem) == null &&
            PidArquivo.LerArvore(pFalhaSem).Count == 0 &&
            PidArquivo.LerSessao(pFalhaSem) == null &&
            PidArquivo.ResolverAtivos(pFalhaSem).Count == 0,
            $"#102 falha após 1,0 s sem critério deve retornar erro e limpar registros (code={falhaSem.Codigo}, err='{falhaSem.Stderr}')");

        var swRapido = Stopwatch.StartNew();
        var prontoRap = await cli(null, ["up", "pronto-rapido-102", "--detach"]);
        swRapido.Stop();
        var pRapido = Config.LerPerfil(cfgLida, "pronto-rapido-102");
        var regRap = PidArquivo.Ler(pRapido);
        if (regRap is { Pid: > 0 }) pids.Add(regRap.Value.Pid);
        checar(prontoRap.Codigo == 0 && swRapido.ElapsedMilliseconds < 9500 &&
            !prontoRap.Stdout.Contains("prontidão ainda não confirmada", StringComparison.Ordinal) &&
            regRap is { Pid: > 0 } && So.ProcessoVivo(regRap.Value.Pid),
            $"#102 perfil com prontoLog rápido deve confirmar prontidão antes do timeout de 10 s (code={prontoRap.Codigo}, ms={swRapido.ElapsedMilliseconds}, out='{prontoRap.Stdout}', err='{prontoRap.Stderr}')");
        var downRap = await cli(null, ["down", "pronto-rapido-102"]);
        checar(downRap.Codigo == 0 && !So.ProcessoVivo(regRap!.Value.Pid), "#102 pit down deve parar perfil rápido");

        // P2 #1 (pit.script gravado antes do fim da espera), P2 #2 (escrita atômica sem .tmp residual) e P2 #4 (aviso de timeout sem prontidão).
        var pTimeout = Config.LerPerfil(cfgLida, "timeout-sem-pronto-102");
        var arqScriptTimeout = Path.Combine(pTimeout.Base, "pit.script");
        var upTimeoutTask = cli(null, ["up", "timeout-sem-pronto-102", "--detach"]);
        var scriptCedo = await EsperarAsync(() => Task.FromResult(File.Exists(arqScriptTimeout)), 15000);
        var cliAindaEsperando = !upTimeoutTask.IsCompleted;
        checar(scriptCedo && cliAindaEsperando,
            $"#102 pit.script deve ser gravado logo no início da espera (existe={scriptCedo}, cliEsperando={cliAindaEsperando})");
        var upTimeout = await upTimeoutTask;
        var regTimeout = PidArquivo.Ler(pTimeout);
        if (regTimeout is { Pid: > 0 }) pids.Add(regTimeout.Value.Pid);
        var tmpsRestantes = Directory.Exists(pTimeout.Base)
            ? Directory.GetFiles(pTimeout.Base, "*.tmp.*").Length
            : 0;
        checar(upTimeout.Codigo == 0 &&
            upTimeout.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal) &&
            upTimeout.Stdout.Contains("prontidão ainda não confirmada", StringComparison.Ordinal) &&
            tmpsRestantes == 0 &&
            regTimeout is { Pid: > 0 } && So.ProcessoVivo(regTimeout.Value.Pid),
            $"#102 timeout de 10 s com critério deve manter 'iniciado em segundo plano', avisar prontidão não confirmada e não deixar .tmp (code={upTimeout.Codigo}, tmps={tmpsRestantes}, out='{upTimeout.Stdout}', err='{upTimeout.Stderr}')");
        var downTimeout = await cli(null, ["down", "timeout-sem-pronto-102"]);
        checar(downTimeout.Codigo == 0 && !So.ProcessoVivo(regTimeout!.Value.Pid) && !File.Exists(arqScriptTimeout),
            $"#102 pit down deve parar perfil que atingiu timeout de prontidão e limpar pit.script (code={downTimeout.Codigo})");
    }

    static async Task TestarCancelamentoERajadaDetachAsync(
        Action<bool, string> checar,
        Func<IReadOnlyDictionary<string, string>?, string[], Task<(int Codigo, string Stdout, string Stderr)>> cli,
        JsonObject cfgLida,
        string cliDll,
        string raiz,
        List<int> pids)
    {
        // 1) CancellationToken na espera do --detach (Linux e Windows): interrompe bem antes de 10 s sem matar o filho nem apagar pit.pid/pit.script.
        var pCanc = Config.LerPerfil(cfgLida, "timeout-sem-pronto-102");
        var arqScript = Path.Combine(pCanc.Base, "pit.script");
        var runnerCanc = new Runner(stopTimeoutSeg: 2);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var saidaOriginal = Console.Out;
        var captura = new StringWriter();
        var swCanc = Stopwatch.StartNew();
        int codigoCanc;
        try
        {
            Console.SetOut(captura);
            codigoCanc = await runnerCanc.IniciarNoConsole(
                "timeout-sem-pronto-102",
                new OpcoesConsole(Debug: false, Build: false, SemCompilar: false, Desacoplar: true),
                cts.Token);
        }
        finally
        {
            swCanc.Stop();
            Console.SetOut(saidaOriginal);
        }

        var textoCanc = captura.ToString();
        var regCanc = PidArquivo.Ler(pCanc);
        if (regCanc is { Pid: > 0 }) pids.Add(regCanc.Value.Pid);
        checar(codigoCanc == 0 &&
            swCanc.ElapsedMilliseconds < 7000 &&
            textoCanc.Contains("iniciado em segundo plano", StringComparison.Ordinal) &&
            textoCanc.Contains("prontidão não confirmada", StringComparison.Ordinal) &&
            regCanc is { Pid: > 0 } && So.ProcessoVivo(regCanc.Value.Pid) &&
            File.Exists(arqScript),
            $"#102 cancelamento na espera do --detach deve retornar 0 antes dos 10 s mantendo processo vivo e pit.pid/pit.script (code={codigoCanc}, ms={swCanc.ElapsedMilliseconds}, vivo={regCanc is { Pid: > 0 } r && So.ProcessoVivo(r.Pid)}, script={File.Exists(arqScript)}, out='{textoCanc}')");
        var downCanc = await cli(null, ["down", "timeout-sem-pronto-102"]);
        checar(downCanc.Codigo == 0 && !So.ProcessoVivo(regCanc!.Value.Pid) && !File.Exists(arqScript),
            $"#102 pit down após cancelamento no --detach deve encerrar o processo e limpar pit.script (code={downCanc.Codigo})");

        // 1b) Linux: SIGINT real no processo filho da CLI `pit up ... --detach` também interrompe a espera sem matar o serviço.
        if (OperatingSystem.IsLinux())
        {
            var psiSig = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psiSig.ArgumentList.Add(cliDll);
            psiSig.ArgumentList.Add("up");
            psiSig.ArgumentList.Add("timeout-sem-pronto-102");
            psiSig.ArgumentList.Add("--detach");
            psiSig.Environment["PIT_RAIZ"] = raiz;
            using var cliProc = Process.Start(psiSig) ?? throw new Exception("não iniciou CLI para teste de SIGINT");
            var outTask = cliProc.StandardOutput.ReadToEndAsync();
            var errTask = cliProc.StandardError.ReadToEndAsync();
            var subiuAntesSig = await EsperarAsync(() => Task.FromResult(File.Exists(arqScript) && PidArquivo.Ler(pCanc) != null), 15000);
            checar(subiuAntesSig, "#102 Linux SIGINT: pit.script/pit.pid deveria existir antes do sinal");
            var swSig = Stopwatch.StartNew();
            using (var killProc = Process.Start(new ProcessStartInfo("kill", $"-INT {cliProc.Id}") { UseShellExecute = false }))
                killProc?.WaitForExit(5000);
            var saiuSig = cliProc.WaitForExit(6000);
            swSig.Stop();
            var outSig = saiuSig ? await outTask : "";
            var errSig = saiuSig ? await errTask : "";
            var regSig = PidArquivo.Ler(pCanc);
            if (regSig is { Pid: > 0 }) pids.Add(regSig.Value.Pid);
            checar(saiuSig && cliProc.ExitCode == 0 && swSig.ElapsedMilliseconds < 5000 &&
                outSig.Contains("prontidão não confirmada", StringComparison.Ordinal) &&
                regSig is { Pid: > 0 } && So.ProcessoVivo(regSig.Value.Pid) && File.Exists(arqScript),
                $"#102 Linux SIGINT na CLI --detach deve liberar terminal com 0 sem matar filho (saiu={saiuSig}, code={(saiuSig ? cliProc.ExitCode : -1)}, ms={swSig.ElapsedMilliseconds}, vivo={regSig is { Pid: > 0 } rs && So.ProcessoVivo(rs.Pid)}, out='{outSig}', err='{errSig}')");
            var downSig = await cli(null, ["down", "timeout-sem-pronto-102"]);
            checar(downSig.Codigo == 0 && !So.ProcessoVivo(regSig!.Value.Pid),
                "#102 Linux SIGINT: pit down deve encerrar processo sobrevivente");
        }

        // 2) Rajada >500 linhas no log de --detach: leitor incremental encontra o marcador no início da rajada.
        var swRaj = Stopwatch.StartNew();
        var upRaj = await cli(null, ["up", "rajada-102", "--detach"]);
        swRaj.Stop();
        var pRaj = Config.LerPerfil(cfgLida, "rajada-102");
        var regRaj = PidArquivo.Ler(pRaj);
        if (regRaj is { Pid: > 0 }) pids.Add(regRaj.Value.Pid);
        checar(upRaj.Codigo == 0 && swRaj.ElapsedMilliseconds < 9500 &&
            !upRaj.Stdout.Contains("prontidão ainda não confirmada", StringComparison.Ordinal) &&
            regRaj is { Pid: > 0 } && So.ProcessoVivo(regRaj.Value.Pid),
            $"#102 --detach com rajada >500 linhas deve confirmar prontidão via leitor incremental (code={upRaj.Codigo}, ms={swRaj.ElapsedMilliseconds}, out='{upRaj.Stdout}', err='{upRaj.Stderr}')");
        var downRaj = await cli(null, ["down", "rajada-102"]);
        checar(downRaj.Codigo == 0 && !So.ProcessoVivo(regRaj!.Value.Pid), "#102 pit down deve encerrar perfil da rajada");
    }

    static async Task TestarDescendentesTardiosAsync(
        Action<bool, string> checar,
        Func<IReadOnlyDictionary<string, string>?, string[], Task<(int Codigo, string Stdout, string Stderr)>> cli,
        JsonObject cfgLida,
        string pidNeto1Arq,
        string pidNeto2Arq,
        List<int> pids)
    {
        var upNeto1 = await cli(null, ["up", "neto-tardio-102", "--detach"]);
        checar(upNeto1.Codigo == 0 && upNeto1.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal),
            $"#102 wrapper que cria neto após 900 ms e sai com 0 deve concluir como iniciado em segundo plano (code={upNeto1.Codigo}, out='{upNeto1.Stdout}', err='{upNeto1.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidNeto1Arq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidNeto1Arq))), 15000),
            "#102 neto tardio deve gravar seu PID");
        var pidNeto1 = int.Parse(File.ReadAllText(pidNeto1Arq).Trim());
        pids.Add(pidNeto1);
        checar(So.ProcessoVivo(pidNeto1), $"#102 neto tardio (pid {pidNeto1}) deve continuar vivo");
        var stNeto1 = await cli(null, ["status", "--json"]);
        checar(ItemStatus(stNeto1.Stdout, "neto-tardio-102")["emUso"]?.GetValue<bool>() == true,
            "#102 pit status deve enxergar neto tardio emUso");
        var downNeto1 = await cli(null, ["down", "neto-tardio-102"]);
        var pNeto1 = Config.LerPerfil(cfgLida, "neto-tardio-102");
        checar(downNeto1.Codigo == 0 && !So.ProcessoVivo(pidNeto1) &&
            PidArquivo.Ler(pNeto1) == null && PidArquivo.LerArvore(pNeto1).Count == 0 && PidArquivo.LerSessao(pNeto1) == null,
            $"#102 pit down deve encerrar neto tardio sem órfãos e limpar registros (code={downNeto1.Codigo}, vivo={So.ProcessoVivo(pidNeto1)})");

        if (OperatingSystem.IsLinux())
        {
            var upNeto2 = await cli(null, ["up", "neto-pos-cli-102", "--detach"]);
            var pNeto2 = Config.LerPerfil(cfgLida, "neto-pos-cli-102");
            var pidWrapper2 = PidArquivo.Ler(pNeto2)?.Pid ?? 0;
            if (pidWrapper2 > 0) pids.Add(pidWrapper2);
            var sessaoNeto2 = PidArquivo.LerSessao(pNeto2);
            checar(upNeto2.Codigo == 0 &&
                sessaoNeto2 is { Sid: > 0, InicioLider: >= 0 } &&
                string.Equals(sessaoNeto2.Value.BootId, So.BootIdLinux(), StringComparison.Ordinal),
                $"#102 Linux: pit.sessao deve ser gravado com sid|inicioLider|bootId em --detach (code={upNeto2.Codigo}, sessao={sessaoNeto2}, err='{upNeto2.Stderr}')");
            checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidNeto2Arq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidNeto2Arq))), 15000),
                "#102 Linux: neto nascido após retorno da CLI deve gravar seu PID");
            var pidNeto2 = int.Parse(File.ReadAllText(pidNeto2Arq).Trim());
            pids.Add(pidNeto2);
            if (pidWrapper2 > 0)
                checar(await EsperarAsync(() => Task.FromResult(!So.ProcessoVivo(pidWrapper2)), 15000),
                    "#102 Linux: wrapper intermediário deveria encerrar deixando apenas o neto na sessão");
            checar(So.ProcessoVivo(pidNeto2), "#102 Linux: neto pós-CLI deve estar vivo");
            var stNeto2 = await cli(null, ["status", "--json"]);
            checar(ItemStatus(stNeto2.Stdout, "neto-pos-cli-102")["emUso"]?.GetValue<bool>() == true,
                "#102 Linux: pit status deve descobrir neto pós-CLI via pit.sessao (SID)");
            var downNeto2 = await cli(null, ["down", "neto-pos-cli-102"]);
            checar(downNeto2.Codigo == 0 && !So.ProcessoVivo(pidNeto2) &&
                PidArquivo.Ler(pNeto2) == null && PidArquivo.LerArvore(pNeto2).Count == 0 && PidArquivo.LerSessao(pNeto2) == null,
                $"#102 Linux: pit down deve encerrar neto pós-CLI via SID e limpar pit.sessao (code={downNeto2.Codigo}, vivo={So.ProcessoVivo(pidNeto2)})");
        }
    }

    static async Task TestarSessaoObsoletaLinuxAsync(
        Action<bool, string> checar,
        Func<IReadOnlyDictionary<string, string>?, string[], Task<(int Codigo, string Stdout, string Stderr)>> cli,
        JsonObject cfgLida,
        string exeTeste,
        string fx,
        List<int> pids)
    {
        var pObs = Config.LerPerfil(cfgLida, "neto-pos-cli-102");
        PidArquivo.Limpar(pObs);
        Directory.CreateDirectory(pObs.Base);
        var arqSessao = Path.Combine(pObs.Base, "pit.sessao");
        var bootAtual = So.BootIdLinux();
        checar(!string.IsNullOrWhiteSpace(bootAtual), "#102 Linux: So.BootIdLinux() deve retornar o boot_id atual");

        async Task<int> IniciarSessaoAuxiliarAsync(string pidArq, int duracaoMs)
        {
            if (File.Exists(pidArq)) File.Delete(pidArq);
            var psi = new ProcessStartInfo
            {
                FileName = "setsid",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(exeTeste);
            psi.ArgumentList.Add("--fake-neto-vivo");
            psi.ArgumentList.Add("--pid-out");
            psi.ArgumentList.Add(pidArq);
            psi.ArgumentList.Add("--duracao-ms");
            psi.ArgumentList.Add(duracaoMs.ToString());
            using var pr = Process.Start(psi) ?? throw new Exception("não iniciou sessão auxiliar com setsid");
            checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidArq))), 15000),
                "#102 Linux: sessão auxiliar deve gravar seu PID");
            var pid = int.Parse(File.ReadAllText(pidArq).Trim());
            pids.Add(pid);
            return pid;
        }

        // Sessão auxiliar independente (simula outro processo do sistema que compartilha ou reciclou um SID).
        var pidAux = await IniciarSessaoAuxiliarAsync(Path.Combine(fx, "sessao-aux-102.pid"), 60000);
        try
        {
            var sidAux = So.SessaoProcesso(pidAux);
            var inicioAux = So.InicioStatLinux(pidAux);
            checar(sidAux is int s && s == pidAux && s != So.SessaoAtual() && inicioAux is long,
                $"#102 Linux: processo auxiliar deve ser líder de sessão isolada (pid={pidAux}, sid={sidAux}, atual={So.SessaoAtual()}, inicio={inicioAux})");
            var sid = sidAux!.Value;
            var inicio = inicioAux!.Value;

            // (a) boot_id diferente: não pode adotar e deve apagar pit.sessao.
            File.WriteAllText(arqSessao, $"{sid}|{inicio}|00000000-0000-0000-0000-000000000000");
            var ativosBoot = PidArquivo.ResolverAtivos(pObs);
            checar(ativosBoot.Count == 0 && !File.Exists(arqSessao) && PidArquivo.LerSessao(pObs) == null && So.ProcessoVivo(pidAux),
                $"#102 Linux: pit.sessao com boot_id diferente deve ser descartado e apagado sem adotar sessão auxiliar (ativos={ativosBoot.Count}, existe={File.Exists(arqSessao)})");

            // (a2) formato legado/incompleto (sem boot_id): não pode adotar e deve apagar pit.sessao.
            File.WriteAllText(arqSessao, $"{sid}|{inicio}");
            var ativosLegado = PidArquivo.ResolverAtivos(pObs);
            checar(ativosLegado.Count == 0 && !File.Exists(arqSessao) && PidArquivo.LerSessao(pObs) == null && So.ProcessoVivo(pidAux),
                $"#102 Linux: pit.sessao em formato legado/incompleto deve ser descartado e apagado sem adotar sessão auxiliar (ativos={ativosLegado.Count}, existe={File.Exists(arqSessao)})");

            // (b) SID reciclado no mesmo boot (starttime diferente do líder vivo): ResolverAtivos não adota e pit down não mata.
            var inicioAntigo = inicio > 10 ? inicio - 10 : inicio + 10;
            File.WriteAllText(arqSessao, $"{sid}|{inicioAntigo}|{bootAtual}");
            var ativosReciclado = PidArquivo.ResolverAtivos(pObs);
            checar(ativosReciclado.Count == 0 && !File.Exists(arqSessao) && PidArquivo.LerSessao(pObs) == null,
                $"#102 Linux: pit.sessao com SID reciclado (starttime diferente) não deve adotar sessão auxiliar e deve ser apagado (ativos={ativosReciclado.Count}, existe={File.Exists(arqSessao)})");

            // Também comprovar via `pit down` direto com pit.sessao reciclado gravado em disco.
            File.WriteAllText(arqSessao, $"{sid}|{inicioAntigo}|{bootAtual}");
            _ = await cli(null, ["down", "neto-pos-cli-102"]);
            checar(So.ProcessoVivo(pidAux) && !File.Exists(arqSessao),
                $"#102 Linux: pit down com pit.sessao de SID reciclado não pode matar sessão auxiliar (vivo={So.ProcessoVivo(pidAux)}, existe={File.Exists(arqSessao)})");

            // (c1) remoção automática de pit.sessao quando a sessão esvazia.
            var pidCurto = await IniciarSessaoAuxiliarAsync(Path.Combine(fx, "sessao-curta-102.pid"), 300);
            var sidCurto = So.SessaoProcesso(pidCurto) ?? pidCurto;
            var inicioCurto = So.TentarInicio(pidCurto) ?? 1L;
            File.WriteAllText(arqSessao, $"{sidCurto}|{inicioCurto}|{bootAtual}");
            checar(await EsperarAsync(() => Task.FromResult(!So.ProcessoVivo(pidCurto)), 15000),
                "#102 Linux: sessão curta deveria encerrar antes da checagem de limpeza");
            checar(File.Exists(arqSessao), "#102 Linux: pit.sessao deve existir antes de ResolverAtivos limpar sessão vazia");
            var ativosVazio = PidArquivo.ResolverAtivos(pObs);
            checar(ativosVazio.Count == 0 && !File.Exists(arqSessao) && PidArquivo.LerSessao(pObs) == null,
                $"#102 Linux: ResolverAtivos deve apagar pit.sessao quando a sessão esvaziar (ativos={ativosVazio.Count}, existe={File.Exists(arqSessao)})");

            // (c2) remoção automática de pit.sessao ao chamar PidArquivo.Gravar (nova execução sem sessão).
            File.WriteAllText(arqSessao, $"{sid}|{inicio}|{bootAtual}");
            checar(File.Exists(arqSessao), "#102 Linux: pit.sessao deve existir antes de PidArquivo.Gravar");
            PidArquivo.Gravar(pObs, 424244, 123456L, "sh");
            checar(!File.Exists(arqSessao) && PidArquivo.LerSessao(pObs) == null,
                $"#102 Linux: PidArquivo.Gravar deve apagar pit.sessao antigo ao iniciar nova execução (existe={File.Exists(arqSessao)})");
            PidArquivo.Limpar(pObs);
        }
        finally
        {
            MatarSeVivo(pidAux);
            PidArquivo.Limpar(pObs);
        }
    }

    static async Task TestarJavaENpmETomcatAsync(
        Action<bool, string> checar,
        Func<IReadOnlyDictionary<string, string>?, string[], Task<(int Codigo, string Stdout, string Stderr)>> cli,
        string marcaBuildJava,
        string pidJavaArq,
        string npmPasta,
        int portaNpm,
        string pidNpmArq,
        string catalinaPreservado,
        string pidTcArq,
        List<int> pids)
    {
        // Java: --detach --build + status + logs + restart -d + down.
        var envJava = new Dictionary<string, string> { ["PIT_FAKE_MVN_MARCA"] = marcaBuildJava };
        var upJava = await cli(envJava, ["up", "java-102", "--detach", "--build"]);
        checar(upJava.Codigo == 0 && upJava.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal) && File.Exists(marcaBuildJava),
            $"#102 Java --detach --build deve rodar build Maven simulado e subir em segundo plano (code={upJava.Codigo}, marca={File.Exists(marcaBuildJava)}, out='{upJava.Stdout}', err='{upJava.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidJavaArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidJavaArq))), 15000),
            "#102 Java --detach deve gravar PID real");
        var pidJava1 = int.Parse(File.ReadAllText(pidJavaArq).Trim());
        pids.Add(pidJava1);
        var stJava = await cli(null, ["status", "--json"]);
        checar(ItemStatus(stJava.Stdout, "java-102")["emUso"]?.GetValue<bool>() == true, "#102 pit status deve mostrar java-102 emUso");
        var logsJava = await cli(null, ["logs", "java-102"]);
        checar(logsJava.Codigo == 0 && logsJava.Stdout.Contains("JAVA_PRONTO_102", StringComparison.Ordinal),
            $"#102 pit logs java-102 deve devolver saída do log rotacionado (code={logsJava.Codigo}, out='{logsJava.Stdout}', err='{logsJava.Stderr}')");

        File.Delete(pidJavaArq);
        var restJava = await cli(null, ["restart", "java-102", "-d"]);
        checar(restJava.Codigo == 0, $"#102 pit restart java-102 -d deve reiniciar em segundo plano (code={restJava.Codigo}, err='{restJava.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidJavaArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidJavaArq))), 15000),
            "#102 Java restart -d deve gravar novo PID");
        var pidJava2 = int.Parse(File.ReadAllText(pidJavaArq).Trim());
        pids.Add(pidJava2);
        checar(pidJava2 != pidJava1 && !So.ProcessoVivo(pidJava1) && So.ProcessoVivo(pidJava2),
            $"#102 Java restart -d deve encerrar pid antigo ({pidJava1}) e manter novo ({pidJava2}) vivo");
        var downJava = await cli(null, ["down", "java-102"]);
        checar(downJava.Codigo == 0 && !So.ProcessoVivo(pidJava2),
            $"#102 pit down java-102 deve encerrar processo Java (code={downJava.Codigo}, vivo={So.ProcessoVivo(pidJava2)})");

        // npm: --detach --build + status + logs + restart -d + down.
        checar(!Directory.Exists(Path.Combine(npmPasta, "node_modules")), "#102 npm-102 deve começar sem node_modules para provar --build");
        var upNpm = await cli(null, ["up", "npm-102", "--detach", "--build"]);
        checar(upNpm.Codigo == 0 &&
            upNpm.Stdout.Contains("iniciado em segundo plano", StringComparison.Ordinal) &&
            Directory.Exists(Path.Combine(npmPasta, "node_modules")) &&
            File.Exists(Path.Combine(npmPasta, "build-npm-102.ok")),
            $"#102 npm --detach --build deve rodar build antes e subir dev server (code={upNpm.Codigo}, out='{upNpm.Stdout}', err='{upNpm.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidNpmArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidNpmArq))), 15000),
            "#102 npm --detach deve iniciar processo");
        var pidNpm1 = int.Parse(File.ReadAllText(pidNpmArq).Trim());
        pids.Add(pidNpm1);
        var stNpm = await cli(null, ["status", "--json"]);
        checar(ItemStatus(stNpm.Stdout, "npm-102")["emUso"]?.GetValue<bool>() == true, "#102 pit status deve mostrar npm-102 emUso");
        var logsNpm = await cli(null, ["logs", "npm-102"]);
        checar(logsNpm.Codigo == 0 && logsNpm.Stdout.Contains("npm-detach-log-102", StringComparison.Ordinal),
            $"#102 pit logs npm-102 deve devolver log persistido (code={logsNpm.Codigo}, out='{logsNpm.Stdout}', err='{logsNpm.Stderr}')");

        File.Delete(pidNpmArq);
        var restNpm = await cli(null, ["restart", "npm-102", "-d"]);
        checar(restNpm.Codigo == 0, $"#102 pit restart npm-102 -d deve reiniciar (code={restNpm.Codigo}, err='{restNpm.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidNpmArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidNpmArq))), 15000),
            "#102 npm restart -d deve iniciar novo PID");
        var pidNpm2 = int.Parse(File.ReadAllText(pidNpmArq).Trim());
        pids.Add(pidNpm2);
        checar(pidNpm2 != pidNpm1 && !So.ProcessoVivo(pidNpm1) && So.ProcessoVivo(pidNpm2),
            $"#102 npm restart -d deve encerrar pid antigo ({pidNpm1}) e manter novo ({pidNpm2}) vivo");
        var downNpm = await cli(null, ["down", "npm-102"]);
        checar(downNpm.Codigo == 0 && !So.ProcessoVivo(pidNpm2) && !await Proc.PortaOcupada(portaNpm),
            $"#102 pit down npm-102 deve encerrar processo e liberar porta (code={downNpm.Codigo}, vivo={So.ProcessoVivo(pidNpm2)})");

        // Tomcat: --detach + pit logs lendo pit-detach-*.log preservando catalina*.log.
        var upTc = await cli(null, ["up", "tc-102", "--detach"]);
        checar(upTc.Codigo == 0 && File.Exists(catalinaPreservado),
            $"#102 Tomcat --detach deve subir preservando catalina*.log (code={upTc.Codigo}, err='{upTc.Stderr}')");
        checar(await EsperarAsync(() => Task.FromResult(File.Exists(pidTcArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidTcArq))), 15000),
            "#102 Tomcat --detach deve gravar PID");
        var pidTc = int.Parse(File.ReadAllText(pidTcArq).Trim());
        pids.Add(pidTc);
        var logsTc = await cli(null, ["logs", "tc-102"]);
        checar(logsTc.Codigo == 0 && logsTc.Stdout.Contains("tomcat-detach-log-102", StringComparison.Ordinal),
            $"#102 pit logs tc-102 deve ler o pit-detach-*.log mais recente (code={logsTc.Codigo}, out='{logsTc.Stdout}', err='{logsTc.Stderr}')");
        var downTc = await cli(null, ["down", "tc-102"]);
        checar(downTc.Codigo == 0 && !So.ProcessoVivo(pidTc), "#102 pit down tc-102 deve encerrar Tomcat");
    }
}
