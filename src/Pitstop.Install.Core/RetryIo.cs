namespace Pitstop.Install;

public static class RetryIo
{
    /// <summary>Repete a operação enquanto o Windows ainda segura algum arquivo; ao esgotar, lista os
    /// processos que provavelmente bloqueiam <paramref name="caminho"/>.</summary>
    public static void Executar(Action acao, string descricao, string caminho, int tentativas = 20)
    {
        Exception? ultima = null;
        for (var tentativa = 1; tentativa <= tentativas; tentativa++)
        {
            try { acao(); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ultima = e; }
            if (tentativa < tentativas) Thread.Sleep(250);
        }

        var bloqueadores = WindowsBlockers.Listar(caminho);
        if (bloqueadores.Length == 0 && Directory.Exists(Path.GetDirectoryName(caminho)))
            bloqueadores = WindowsBlockers.Listar(Path.GetDirectoryName(caminho)!);
        var detalhes = bloqueadores.Length == 0
            ? "Nenhum processo identificado automaticamente (verifique terminais abertos nessa pasta, antivirus ou sincronizadores)."
            : "Processos que podem estar bloqueando: " + string.Join(", ", bloqueadores);
        var mensagem = descricao + " falhou. " + detalhes + " Log: " + InstalacaoLog.Arquivo;
        InstalacaoLog.Registrar(mensagem + Environment.NewLine + ultima);
        throw new IOException(mensagem, ultima);
    }

    public static void CopiarDiretorio(string origem, string destino)
    {
        Directory.CreateDirectory(destino);
        foreach (var arquivo in Directory.GetFiles(origem))
        {
            var alvo = Path.Combine(destino, Path.GetFileName(arquivo));
            Executar(() => File.Copy(arquivo, alvo, true), "Copiar " + Path.GetFileName(arquivo), alvo);
        }
        foreach (var dir in Directory.GetDirectories(origem))
            CopiarDiretorio(dir, Path.Combine(destino, Path.GetFileName(dir)));
    }
}
