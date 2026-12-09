using System.Security;
using System.Text;
using System.Text.Json;

namespace Pitstop;

/// <summary>
/// Registro persistente do último build ou sync concluído com sucesso por perfil (cache/&lt;perfil&gt;/servido.json),
/// incluindo hora e commit HEAD do(s) repositório(s) Git sem depender de subprocesso git.
/// </summary>
public static class Servido
{
    const string NomeArquivo = "servido.json";

    /// <summary>Caminho do arquivo de metadados servidos do perfil.</summary>
    public static string Arquivo(Perfil p) => Path.Combine(p.Cache, NomeArquivo);

    /// <summary>
    /// Resolve o commit HEAD do repositório Git que contém <paramref name="pasta"/>, suportando diretório .git comum,
    /// arquivo .git (worktree/submódulo com gitdir/commondir), detached HEAD e packed-refs. Em pasta sem Git,
    /// repositório sem commits (unborn HEAD) ou qualquer erro de IO/formato, devolve null sem lançar.
    /// </summary>
    public static (string Curto, string Completo)? LerCommitGit(string? pasta)
    {
        if (string.IsNullOrWhiteSpace(pasta)) return null;
        try
        {
            var inicio = Path.GetFullPath(pasta);
            if (!Directory.Exists(inicio)) return null;

            var gitDir = EncontrarGitDir(inicio);
            if (gitDir == null) return null;

            var commonDir = ResolverCommonDir(gitDir);
            var head = LerPrimeiraLinha(Path.Combine(gitDir, "HEAD"));
            if (string.IsNullOrEmpty(head)) return null;

            string? sha;
            if (head.StartsWith("ref:", StringComparison.OrdinalIgnoreCase))
            {
                var refNome = head["ref:".Length..].Trim();
                sha = ResolverRef(gitDir, commonDir, refNome);
            }
            else
            {
                sha = NormalizarSha(head);
            }

            return sha == null ? null : (sha[..7], sha);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static string? EncontrarGitDir(string pasta)
    {
        for (var atual = new DirectoryInfo(pasta); atual != null; atual = atual.Parent)
        {
            var caminhoGit = Path.Combine(atual.FullName, ".git");
            if (Directory.Exists(caminhoGit)) return Path.GetFullPath(caminhoGit);
            if (File.Exists(caminhoGit))
            {
                var linha = LerPrimeiraLinha(caminhoGit);
                if (linha == null || !linha.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase)) return null;
                var alvo = linha["gitdir:".Length..].Trim();
                if (string.IsNullOrEmpty(alvo)) return null;
                var resolvido = Path.IsPathRooted(alvo)
                    ? Path.GetFullPath(alvo)
                    : Path.GetFullPath(alvo, atual.FullName);
                return Directory.Exists(resolvido) ? resolvido : null;
            }
        }
        return null;
    }

    static string ResolverCommonDir(string gitDir)
    {
        var arq = Path.Combine(gitDir, "commondir");
        if (!File.Exists(arq)) return gitDir;
        var linha = LerPrimeiraLinha(arq);
        if (string.IsNullOrEmpty(linha)) return gitDir;
        var resolvido = Path.IsPathRooted(linha)
            ? Path.GetFullPath(linha)
            : Path.GetFullPath(linha, gitDir);
        return Directory.Exists(resolvido) ? resolvido : gitDir;
    }

    static string? ResolverRef(string gitDir, string commonDir, string refNome)
    {
        if (!RefValida(refNome)) return null;
        var segmentos = refNome.Split('/');

        if (LerShaDeRefSolta(gitDir, segmentos) is { } shaLocal) return shaLocal;

        var cmp = So.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(commonDir, gitDir, cmp) && LerShaDeRefSolta(commonDir, segmentos) is { } shaComum)
            return shaComum;

        return LerShaDePackedRefs(Path.Combine(commonDir, "packed-refs"), refNome);
    }

    static bool RefValida(string refNome)
    {
        if (string.IsNullOrWhiteSpace(refNome)) return false;
        if (refNome.Contains('\\') || refNome.Contains(':') || Path.IsPathRooted(refNome)) return false;
        foreach (var ch in refNome)
            if (char.IsControl(ch)) return false;
        var partes = refNome.Split('/');
        foreach (var p in partes)
            if (p.Length == 0 || p is "." or "..") return false;
        return true;
    }

    static string? LerShaDeRefSolta(string baseDir, string[] segmentos)
    {
        var baseNorm = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var caminho = Path.GetFullPath(Path.Combine([baseNorm, .. segmentos]));
        var cmp = So.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!caminho.StartsWith(baseNorm + Path.DirectorySeparatorChar, cmp)) return null;
        if (!File.Exists(caminho)) return null;
        return NormalizarSha(LerPrimeiraLinha(caminho));
    }

    static string? LerShaDePackedRefs(string arquivo, string refNome)
    {
        if (!File.Exists(arquivo)) return null;
        foreach (var linha in File.ReadLines(arquivo, Encoding.UTF8))
        {
            var l = linha.Trim();
            if (l.Length == 0 || l[0] is '#' or '^') continue;
            var sep = l.IndexOfAny([' ', '\t']);
            if (sep <= 0) continue;
            var nome = l[(sep + 1)..].Trim();
            if (!string.Equals(nome, refNome, StringComparison.Ordinal)) continue;
            if (NormalizarSha(l[..sep]) is { } sha) return sha;
        }
        return null;
    }

    static string? LerPrimeiraLinha(string arquivo)
    {
        if (!File.Exists(arquivo)) return null;
        foreach (var linha in File.ReadLines(arquivo, Encoding.UTF8))
        {
            var l = linha.Trim();
            if (l.Length > 0) return l;
        }
        return null;
    }

    static string? NormalizarSha(string? valor)
    {
        if (string.IsNullOrWhiteSpace(valor)) return null;
        var s = valor.Trim();
        if (s.Length is not (40 or 64)) return null;
        foreach (var c in s)
            if (!char.IsAsciiHexDigit(c)) return null;
        return s.ToLowerInvariant();
    }

    /// <summary>Pastas de repositórios associadas ao perfil (normalizadas e sem duplicatas).</summary>
    public static List<string> Repositorios(Perfil p)
    {
        var cmp = So.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var lista = new List<string>();
        var vistos = new HashSet<string>(cmp);

        void Adicionar(string? caminho)
        {
            if (string.IsNullOrWhiteSpace(caminho)) return;
            try
            {
                var norm = Path.GetFullPath(caminho).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (norm.Length > 0 && vistos.Add(norm)) lista.Add(norm);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // caminho inválido no perfil: ignora na leitura de Git sem derrubar build/sync
            }
        }

        switch (p.Tipo)
        {
            case TipoPerfil.Tomcat:
                foreach (var a in p.Artefatos) Adicionar(a.Repo);
                break;
            case TipoPerfil.Java:
                Adicionar(p.Modulo);
                break;
            case TipoPerfil.Npm:
                Adicionar(p.Pasta);
                break;
        }
        return lista;
    }

    static string NomeCurtoRepo(string caminho)
    {
        var nome = Path.GetFileName(Path.TrimEndingDirectorySeparator(caminho));
        return string.IsNullOrWhiteSpace(nome) ? "repo" : nome;
    }

    /// <summary>
    /// Registra o último build ou sync bem-sucedido em cache/&lt;perfil&gt;/servido.json (gravação atômica).
    /// Nunca expõe caminhos absolutos pessoais e nunca lança por erro de IO.
    /// </summary>
    public static UltimoServido? Registrar(Perfil p, string operacao)
    {
        if (operacao is not ("build" or "sync"))
            throw new ArgumentException("operação inválida para servido.json: " + operacao, nameof(operacao));
        if (string.IsNullOrWhiteSpace(p.Cache)) return null;

        var repos = Repositorios(p);
        string? commit = null;
        string? commitCompleto = null;
        List<ServidoRepo>? listaRepos = null;

        if (repos.Count == 1)
        {
            var git = LerCommitGit(repos[0]);
            commit = git?.Curto;
            commitCompleto = git?.Completo;
        }
        else if (repos.Count >= 2)
        {
            var resolvidos = repos.Select(r => (Nome: NomeCurtoRepo(r), Git: LerCommitGit(r))).ToList();
            var commitsValidos = resolvidos.Where(x => x.Git != null).Select(x => x.Git!.Value.Completo).Distinct(StringComparer.Ordinal).ToList();
            if (commitsValidos.Count == 1 && resolvidos.All(x => x.Git != null))
            {
                var unico = resolvidos[0].Git!.Value;
                commit = unico.Curto;
                commitCompleto = unico.Completo;
            }
            else if (commitsValidos.Count > 0)
            {
                listaRepos = resolvidos.Select(x => new ServidoRepo(x.Nome, x.Git?.Curto, x.Git?.Completo)).ToList();
            }
        }

        var registro = new UltimoServido
        {
            Operacao = operacao,
            Em = Agora.Ms,
            Commit = commit,
            CommitCompleto = commitCompleto,
            Repos = listaRepos,
        };

        try
        {
            Config.GravarAtomico(Arquivo(p), JsonAux.Serializar(registro) + "\n", backup: false);
            return registro;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diag.Aviso("gravar servido.json de " + p.Nome, ex);
            return null;
        }
    }

    /// <summary>Lê cache/&lt;perfil&gt;/servido.json; ausente ou corrompido devolve null sem derrubar Status().</summary>
    public static UltimoServido? Ler(Perfil p)
    {
        if (string.IsNullOrWhiteSpace(p.Cache)) return null;
        var arq = Arquivo(p);
        if (!File.Exists(arq)) return null;
        try
        {
            var lido = JsonSerializer.Deserialize<UltimoServido>(File.ReadAllText(arq, Encoding.UTF8), JsonAux.Opcoes);
            if (lido == null || lido.Operacao is not ("build" or "sync") || lido.Em <= 0)
            {
                Diag.Aviso("ler servido.json de " + p.Nome, new InvalidDataException("formato inválido em " + arq));
                return null;
            }
            return lido;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Diag.Aviso("ler servido.json de " + p.Nome, ex);
            return null;
        }
    }

    /// <summary>Remove apenas servido.json do perfil (sem apagar a pasta cache/ nem outros arquivos).</summary>
    public static void Limpar(Perfil p)
    {
        if (string.IsNullOrWhiteSpace(p.Cache)) return;
        var arq = Arquivo(p);
        try
        {
            if (File.Exists(arq)) File.Delete(arq);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diag.Aviso("limpar servido.json de " + p.Nome, ex);
        }
    }
}
