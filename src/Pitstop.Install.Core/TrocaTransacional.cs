namespace Pitstop.Install;

/// <summary>Troca transacional das pastas do programa (app, web, third-party, docs) e dos arquivos da raiz.
/// Prepara tudo ANTES da primeira troca; em qualquer falha desfaz as trocas já efetuadas na ordem inversa e
/// restaura os arquivos da raiz. config/, .env, cache/, logs/ e bases/ nunca são tocados.</summary>
public sealed class TrocaTransacional
{
    /// <summary>Gancho só para testes de rollback: chamado com o total de pastas já ativadas, logo depois de
    /// cada ativação. Se lançar, a transação é desfeita. Código de produção não o define.</summary>
    public Action<int>? AposAtivarPasta { get; init; }

    public static void Aplicar(string origem, string destino, string trabalho) =>
        new TrocaTransacional().Executar(origem, destino, trabalho);

    public void Executar(string origem, string destino, string trabalho)
    {
        var id = Guid.NewGuid().ToString("N");
        var planos = new List<(string Alvo, string Nova, string Antiga, bool Tinha)>();
        var efetuados = new List<(string Alvo, string Nova, string Antiga, bool Tinha)>();
        var arquivos = new List<(string Alvo, string? Backup)>();
        var backupRaiz = Path.Combine(trabalho, "root-backup");
        Directory.CreateDirectory(backupRaiz);
        Directory.CreateDirectory(destino);
        var sucesso = false;
        var restaurado = false;

        try
        {
            foreach (var nome in PacoteLayout.PastasPrograma)
            {
                var fonte = Path.Combine(origem, nome);
                if (!Directory.Exists(fonte)) continue;
                var alvo = Path.Combine(destino, nome);
                var nova = alvo + ".update-new-" + id;
                var antiga = alvo + ".update-old-" + id;
                InstalacaoLog.Registrar("Preparando " + nome);
                planos.Add((alvo, nova, antiga, Directory.Exists(alvo)));
                RetryIo.CopiarDiretorio(fonte, nova);
            }

            foreach (var fonte in Directory.GetFiles(origem))
            {
                var alvo = Path.Combine(destino, Path.GetFileName(fonte));
                string? backup = null;
                if (File.Exists(alvo))
                {
                    backup = Path.Combine(backupRaiz, Path.GetFileName(fonte));
                    File.Copy(alvo, backup, true);
                }
                arquivos.Add((alvo, backup));
            }

            foreach (var plano in planos)
            {
                if (plano.Tinha)
                    RetryIo.Executar(() => Directory.Move(plano.Alvo, plano.Antiga), "Liberar " + plano.Alvo, plano.Alvo);
                efetuados.Add(plano);
                RetryIo.Executar(() => Directory.Move(plano.Nova, plano.Alvo), "Ativar " + plano.Alvo, plano.Alvo);
                InstalacaoLog.Registrar("Ativado " + plano.Alvo);
                AposAtivarPasta?.Invoke(efetuados.Count);
            }

            foreach (var fonte in Directory.GetFiles(origem))
            {
                var alvo = Path.Combine(destino, Path.GetFileName(fonte));
                RetryIo.Executar(() => File.Copy(fonte, alvo, true), "Atualizar " + alvo, alvo);
            }

            sucesso = true;
        }
        catch (Exception falha)
        {
            InstalacaoLog.Registrar("Aplicação falhou; restaurando a versão anterior: " + falha);
            var erros = new List<Exception>();
            foreach (var (alvo, backup) in arquivos.AsEnumerable().Reverse())
            {
                try
                {
                    if (backup != null) File.Copy(backup, alvo, true);
                    else if (File.Exists(alvo)) File.Delete(alvo);
                }
                catch (Exception e) { erros.Add(e); InstalacaoLog.Registrar("Rollback arquivo " + alvo + ": " + e); }
            }
            foreach (var (alvo, nova, antiga, tinha) in efetuados.AsEnumerable().Reverse())
            {
                try
                {
                    if (Directory.Exists(alvo))
                        RetryIo.Executar(() => Directory.Delete(alvo, true), "Desfazer " + alvo, alvo, 8);
                    if (tinha && Directory.Exists(antiga))
                        RetryIo.Executar(() => Directory.Move(antiga, alvo), "Restaurar " + alvo, alvo, 8);
                }
                catch (Exception e) { erros.Add(e); InstalacaoLog.Registrar("Rollback pasta " + alvo + ": " + e); }
            }
            restaurado = erros.Count == 0;
            if (!restaurado)
                throw new IOException("Falha na atualização E na restauração; os backups .update-old foram mantidos. " +
                    "Consulte o log em " + InstalacaoLog.Arquivo + ". Causa: " + falha.Message, new AggregateException(erros));
            throw;
        }
        finally
        {
            // Não apaga backups se a restauração ficou incompleta.
            if (sucesso || restaurado)
            {
                foreach (var (_, nova, antiga, _) in planos)
                {
                    try { if (Directory.Exists(nova)) Directory.Delete(nova, true); }
                    catch (Exception e) { InstalacaoLog.Registrar("Limpeza adiada " + nova + ": " + e.Message); }
                    if (sucesso)
                        try { if (Directory.Exists(antiga)) Directory.Delete(antiga, true); }
                        catch (Exception e) { InstalacaoLog.Registrar("Versão anterior retida em " + antiga + ": " + e.Message); }
                }
            }
        }
    }
}
