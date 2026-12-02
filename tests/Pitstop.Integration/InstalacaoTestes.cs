using System.IO.Compression;
using Pitstop.Install;

/// <summary>Testes do Pitstop.Install.Core (troca transacional, layout do pacote, regras de caminho).
/// Usam pastas temporárias; nunca tocam em uma instalação real.</summary>
static class InstalacaoTestes
{
    public static void Executar(Action<bool, string> checar)
    {
        var raiz = Path.Combine(Path.GetTempPath(), "pitstop-install-core-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(raiz);
            Layout(checar);
            Caminhos_(checar, raiz);
            ZipSlip(checar, raiz);
            TrocaCompleta(checar, raiz);
            Rollback(checar, raiz);
            Console.WriteLine("OK Install.Core: layout único do pacote, regra de destino, zip seguro, troca transacional (docs incluído) e rollback");
        }
        finally
        {
            try { Directory.Delete(raiz, true); } catch (IOException) { }
        }
    }

    static void Layout(Action<bool, string> checar)
    {
        var pastas = PacoteLayout.PastasPrograma;
        checar(pastas.SequenceEqual(["app", "web", "third-party", "docs"]),
            "layout: pastas do programa devem ser app, web, third-party e docs");
        checar(PacoteLayout.ObrigatoriosWindows.Contains("app/updater/Pitstop.Updater.exe") &&
               PacoteLayout.ObrigatoriosWindows.Contains("ferramentas.ps1") &&
               PacoteLayout.ObrigatoriosWindows.Contains("docs/IA-MCP.md"),
            "layout: obrigatórios do Windows incompletos");
    }

    static void Caminhos_(Action<bool, string> checar, string raiz)
    {
        var generico = Path.Combine(raiz, "Apps");
        checar(Caminhos.NormalizarDestino(generico) == Path.Combine(generico, "Pitstop"),
            "caminhos: destino sem Pitstop deve ganhar a subpasta Pitstop");
        var pitstop = Path.Combine(raiz, "Apps", "Pitstop");
        checar(Caminhos.NormalizarDestino(pitstop) == pitstop,
            "caminhos: destino já chamado Pitstop deve ser usado como está");
        var existente = Path.Combine(raiz, "Existente");
        Directory.CreateDirectory(Path.Combine(existente, "app"));
        File.WriteAllText(Path.Combine(existente, "app", "Pitstop.exe"), "x");
        checar(Caminhos.NormalizarDestino(existente) == existente,
            "caminhos: pasta que já tem app\\Pitstop.exe não pode ganhar subpasta");
        checar(Caminhos.Dentro(Path.Combine(pitstop, "app", "x.exe"), pitstop) &&
               !Caminhos.Dentro(pitstop + "-outro", pitstop),
            "caminhos: Dentro deve aceitar descendentes e recusar irmãos com prefixo igual");
    }

    static void ZipSlip(Action<bool, string> checar, string raiz)
    {
        var zipPath = Path.Combine(raiz, "ruim.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("../fuga.txt").Open());
            w.Write("x");
        }
        var recusou = false;
        try { ZipSeguro.Extrair(zipPath, Path.Combine(raiz, "extraido")); }
        catch (InvalidDataException) { recusou = true; }
        checar(recusou && !File.Exists(Path.Combine(raiz, "fuga.txt")), "zip: entrada com ../ deve ser recusada");
    }

    static string NovoPayload(string raiz, string nome)
    {
        var origem = Path.Combine(raiz, nome);
        foreach (var pasta in PacoteLayout.PastasPrograma)
            Directory.CreateDirectory(Path.Combine(origem, pasta));
        File.WriteAllText(Path.Combine(origem, "app", "Pitstop.exe"), "novo");
        File.WriteAllText(Path.Combine(origem, "web", "novo.html"), "novo web");
        File.WriteAllText(Path.Combine(origem, "docs", "novo.md"), "novo doc");
        File.WriteAllText(Path.Combine(origem, "third-party", "n.txt"), "n");
        File.WriteAllText(Path.Combine(origem, "LICENSE"), "licenca nova");
        return origem;
    }

    static string NovaInstalacao(string raiz, string nome)
    {
        var destino = Path.Combine(raiz, nome);
        foreach (var pasta in PacoteLayout.PastasPrograma)
            Directory.CreateDirectory(Path.Combine(destino, pasta));
        Directory.CreateDirectory(Path.Combine(destino, "config"));
        File.WriteAllText(Path.Combine(destino, "app", "old.txt"), "old app");
        File.WriteAllText(Path.Combine(destino, "web", "old.html"), "old web");
        File.WriteAllText(Path.Combine(destino, "docs", "old.md"), "old doc");
        File.WriteAllText(Path.Combine(destino, "config", "perfis.json"), "{}");
        File.WriteAllText(Path.Combine(destino, ".env"), "MANTER=1");
        File.WriteAllText(Path.Combine(destino, "LICENSE"), "licenca antiga");
        return destino;
    }

    static void TrocaCompleta(Action<bool, string> checar, string raiz)
    {
        var origem = NovoPayload(raiz, "payload-ok");
        var destino = NovaInstalacao(raiz, "inst-ok");
        var trabalho = Path.Combine(raiz, "trab-ok");
        Directory.CreateDirectory(trabalho);
        TrocaTransacional.Aplicar(origem, destino, trabalho);

        checar(File.Exists(Path.Combine(destino, "app", "Pitstop.exe")) && !File.Exists(Path.Combine(destino, "app", "old.txt")),
            "troca: app deve ser substituída por inteiro");
        checar(File.Exists(Path.Combine(destino, "docs", "novo.md")) && !File.Exists(Path.Combine(destino, "docs", "old.md")),
            "troca: docs deve ser atualizada junto (era o buraco do Setup --update)");
        checar(File.Exists(Path.Combine(destino, "web", "novo.html")) && !File.Exists(Path.Combine(destino, "web", "old.html")),
            "troca: web deve ser substituída por inteiro");
        checar(File.ReadAllText(Path.Combine(destino, "LICENSE")) == "licenca nova", "troca: arquivos da raiz devem ser atualizados");
        checar(File.ReadAllText(Path.Combine(destino, ".env")) == "MANTER=1" &&
               File.Exists(Path.Combine(destino, "config", "perfis.json")), "troca: .env e config/ devem ser preservados");
        checar(Directory.GetDirectories(destino, "*.update-*").Length == 0, "troca: sem sobras .update-new/.update-old");
    }

    static void Rollback(Action<bool, string> checar, string raiz)
    {
        var origem = NovoPayload(raiz, "payload-falha");
        var destino = NovaInstalacao(raiz, "inst-falha");
        var trabalho = Path.Combine(raiz, "trab-falha");
        Directory.CreateDirectory(trabalho);
        var falhou = false;
        try
        {
            new TrocaTransacional
            {
                AposAtivarPasta = n => { if (n == 2) throw new IOException("falha simulada"); }
            }.Executar(origem, destino, trabalho);
        }
        catch (IOException) { falhou = true; }

        checar(falhou, "rollback: a falha injetada deveria propagar");
        checar(File.Exists(Path.Combine(destino, "app", "old.txt")) && !File.Exists(Path.Combine(destino, "app", "Pitstop.exe")),
            "rollback: app deve voltar à versão anterior");
        checar(File.Exists(Path.Combine(destino, "web", "old.html")) && File.Exists(Path.Combine(destino, "docs", "old.md")),
            "rollback: web e docs devem voltar à versão anterior");
        checar(File.ReadAllText(Path.Combine(destino, "LICENSE")) == "licenca antiga", "rollback: arquivos da raiz devem ser restaurados");
        checar(File.ReadAllText(Path.Combine(destino, ".env")) == "MANTER=1", "rollback: .env intacto");
        checar(Directory.GetDirectories(destino, "*.update-*").Length == 0, "rollback: sem sobras .update-new/.update-old");
    }
}
