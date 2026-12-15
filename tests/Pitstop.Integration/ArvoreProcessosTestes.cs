using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Pitstop;

namespace Pitstop.Integration;

/// <summary>
/// Testes determinísticos e integrados da Rodada 3 (#102 / PR #113):
/// 1) Proteção da árvore de processos contra reúso de PID (<see cref="So.Descendentes"/>).
/// 2) Leitura incremental de log por offset (<see cref="LeitorIncrementalLog"/>) e intervalo de sondagem >= 500 ms.
/// 3) Sinalização única (<c>SIGTERM</c> sem duplicação) em <see cref="PidArquivo.SelecionarRaizesParaEncerrar"/> e <c>PlanoComando</c>.
/// </summary>
internal static class ArvoreProcessosTestes
{
    public static async Task ExecutarAsync(
        Action<bool, string> checar,
        string fx,
        string exeTeste,
        List<int> pidsLimpeza)
    {
        TestarDescendentesContraReusoPid(checar);
        TestarLeitorIncrementalLog(checar, fx);
        await TestarSinalizacaoUnicaComandoAsync(checar, fx, exeTeste, pidsLimpeza);
    }

    static void TestarDescendentesContraReusoPid(Action<bool, string> checar)
    {
        // (1) Filho mais velho que o pai: rejeitado.
        var arvoreVelho = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200],
        });
        var iniciosVelho = new Dictionary<int, long> { [100] = 500, [200] = 100 };
        var resVelho = So.Descendentes(100, arvoreVelho, 500, pid => iniciosVelho.TryGetValue(pid, out var t) ? t : null);
        checar(resVelho.Count == 0,
            $"#102 árvore: filho mais velho que o pai deve ser rejeitado (obtido: [{string.Join(",", resVelho)}])");

        // (2) Neto de falso filho: mesmo com t(neto) > t(pai), o falso filho é cortado no nível 1 e o neto nunca é adotado.
        var arvoreNeto = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200],
            [200] = [300],
        });
        var iniciosNeto = new Dictionary<int, long> { [100] = 500, [200] = 100, [300] = 600 };
        var resNeto = So.Descendentes(100, arvoreNeto, 500, pid => iniciosNeto.TryGetValue(pid, out var t) ? t : null);
        checar(resNeto.Count == 0,
            $"#102 árvore: neto de falso filho não pode ser adotado (obtido: [{string.Join(",", resNeto)}])");

        // (3) PID de pai morto já reutilizado por outro dono (atual != inicioRaiz): retorna vazio sem adotar filhos do novo dono.
        var arvoreReuso = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200],
            [200] = [300],
        });
        var iniciosReuso = new Dictionary<int, long> { [100] = 900, [200] = 950, [300] = 960 };
        var resReuso = So.Descendentes(100, arvoreReuso, inicioRaiz: 500, pid => iniciosReuso.TryGetValue(pid, out var t) ? t : null);
        checar(resReuso.Count == 0,
            $"#102 árvore: PID de pai morto reutilizado por outro dono deve retornar vazio (obtido: [{string.Join(",", resReuso)}])");

        // (4a) Árvore legítima com pai vivo: filhos primeiro (pós-ordem), sem incluir a raiz.
        var arvoreLegitima = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200],
            [200] = [300],
        });
        var iniciosLegitima = new Dictionary<int, long> { [100] = 500, [200] = 510, [300] = 520 };
        var resLegitima = So.Descendentes(100, arvoreLegitima, 500, pid => iniciosLegitima.TryGetValue(pid, out var t) ? t : null);
        checar(resLegitima.SequenceEqual([300, 200]),
            $"#102 árvore: árvore legítima com pai vivo deve retornar [300,200] (obtido: [{string.Join(",", resLegitima)}])");

        // (4b) Pai morto sem reúso (obterInicio(100) == null) + falso filho velho com neto novo: aceita só linhagem legítima.
        var arvoreMorto = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200, 400],
            [200] = [300],
            [400] = [500],
        });
        var iniciosMorto = new Dictionary<int, long> { [200] = 510, [300] = 520, [400] = 100, [500] = 600 };
        var resMorto = So.Descendentes(100, arvoreMorto, inicioRaiz: 500, pid => iniciosMorto.TryGetValue(pid, out var t) ? t : null);
        checar(resMorto.SequenceEqual([300, 200]),
            $"#102 árvore: pai morto sem reúso deve retornar apenas [300,200] (obtido: [{string.Join(",", resMorto)}])");

        // (4c) Filho sem início legível (null) é cortado junto com seus filhos; raiz sem início conhecido nem legível retorna vazio.
        var iniciosSemFilho = new Dictionary<int, long> { [100] = 500, [300] = 520 };
        var resSemFilho = So.Descendentes(100, arvoreLegitima, 500, pid => iniciosSemFilho.TryGetValue(pid, out var t) ? t : null);
        checar(resSemFilho.Count == 0,
            $"#102 árvore: filho sem início legível deve cortar a subárvore (obtido: [{string.Join(",", resSemFilho)}])");
        var resRaizNula = So.Descendentes(100, arvoreMorto, inicioRaiz: null, pid => iniciosMorto.TryGetValue(pid, out var t) ? t : null);
        checar(resRaizNula.Count == 0,
            $"#102 árvore: raiz morta sem inicioRaiz conhecido deve retornar vazio (obtido: [{string.Join(",", resRaizNula)}])");
    }

    static void TestarLeitorIncrementalLog(Action<bool, string> checar, string fx)
    {
        checar(Tempos.SondaConcluirDesacoplado >= TimeSpan.FromMilliseconds(500) &&
            Tempos.TimeoutConcluirDesacoplado == TimeSpan.FromSeconds(10),
            $"#102 tempos detach: SondaConcluirDesacoplado deve ser >= 500 ms (atual={Tempos.SondaConcluirDesacoplado.TotalMilliseconds} ms) e Timeout=10 s");

        var arq = Path.Combine(fx, "incremental-102.log");
        var leitor = new LeitorIncrementalLog(arq);
        checar(leitor.LerNovasLinhas().Count == 0 && leitor.Offset == 0,
            "#102 leitor incremental: arquivo inexistente deve retornar vazio com offset 0");

        // 1) Leitura incremental sem reler o início.
        File.WriteAllText(arq, "linha-1\nlinha-2\n", Encoding.UTF8);
        var l1 = leitor.LerNovasLinhas();
        var off1 = leitor.Offset;
        checar(l1.SequenceEqual(["linha-1", "linha-2"]) && off1 > 0,
            $"#102 leitor incremental: primeira leitura deve trazer 2 linhas (obtido: [{string.Join("|", l1)}], off={off1})");
        checar(leitor.LerNovasLinhas().Count == 0 && leitor.Offset == off1,
            "#102 leitor incremental: segunda leitura sem dados novos deve retornar vazio sem mover offset");

        // 2) UTF-8 multi-byte dividido entre duas escritas ('ã' = 0xC3 0xA3) + linha parcial sem '\n'.
        var parteA = Encoding.UTF8.GetBytes("prontid");
        var acento = Encoding.UTF8.GetBytes("ã"); // 2 bytes
        var parteB = Encoding.UTF8.GetBytes("o_ok\r\n");
        using (var fs = new FileStream(arq, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            fs.Write(parteA);
            fs.Write(acento, 0, 1); // apenas 1º byte do 'ã'
        }
        var lParcial = leitor.LerNovasLinhas();
        checar(lParcial.Count == 1 && lParcial[0] == "prontid",
            $"#102 leitor incremental: trecho parcial UTF-8 deve aguardar 2º byte sem corromper (obtido: [{string.Join("|", lParcial)}])");

        using (var fs = new FileStream(arq, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            fs.Write(acento, 1, 1); // 2º byte do 'ã'
            fs.Write(parteB);
        }
        var lCompleto = leitor.LerNovasLinhas();
        checar(lCompleto.SequenceEqual(["prontidão_ok"]),
            $"#102 leitor incremental: continuação UTF-8 deve reconstruir 'prontidão_ok' sem '\\r' (obtido: [{string.Join("|", lCompleto)}])");

        // 3) Rajada >500 linhas (1200 linhas) com marcador no meio (linha 120): nunca perde marcador.
        var sbRajada = new StringBuilder();
        for (var i = 1; i <= 1200; i++)
            sbRajada.Append(i == 120 ? "PRONTO_RAJADA_102\n" : $"ruido-{i}\n");
        File.AppendAllText(arq, sbRajada.ToString(), Encoding.UTF8);
        var lRajada = leitor.LerNovasLinhas();
        checar(lRajada.Count == 1200 && lRajada.Contains("PRONTO_RAJADA_102"),
            $"#102 leitor incremental: rajada de 1200 linhas deve ler todas sem perder marcador (qtd={lRajada.Count})");

        // 4) Truncamento do arquivo: reseta offset para 0 e lê o novo conteúdo.
        File.WriteAllText(arq, "pos-truncamento\n", Encoding.UTF8);
        var lTrunc = leitor.LerNovasLinhas();
        checar(lTrunc.SequenceEqual(["pos-truncamento"]),
            $"#102 leitor incremental: truncamento deve resetar offset e ler do início (obtido: [{string.Join("|", lTrunc)}])");
    }

    static async Task TestarSinalizacaoUnicaComandoAsync(
        Action<bool, string> checar,
        string fx,
        string exeTeste,
        List<int> pidsLimpeza)
    {
        // (1) Determinístico: árvore 100 -> 200 -> 300 + irmão independente 400 -> 401 + morto 500.
        var arvore = new ArvoreProcessos(new Dictionary<int, List<int>>
        {
            [100] = [200],
            [200] = [300],
            [400] = [401],
        });
        var inicios = new Dictionary<int, long>
        {
            [100] = 500, [200] = 510, [300] = 520,
            [400] = 530, [401] = 540,
        };
        var ativos = new List<PidArquivo.EntradaArvore>
        {
            new(100, 500, "sh"),
            new(200, 510, "app"),
            new(300, 520, "worker"),
            new(400, 530, "aux"),
            new(401, 540, "aux-child"),
            new(500, 100, "morto"),
        };
        var raizes = PidArquivo.SelecionarRaizesParaEncerrar(
            pidPrincipal: 100,
            inicioPrincipal: 500,
            principalVivo: true,
            ativos: ativos,
            arvore: arvore,
            obterInicio: pid => inicios.TryGetValue(pid, out var t) ? t : null,
            verificarViva: e => inicios.ContainsKey(e.Pid));
        checar(raizes.SequenceEqual([100, 400]),
            $"#102 sinalização única: deve retornar apenas raízes independentes [100,400] pulando filhos/netos e mortos (obtido: [{string.Join(",", raizes)}])");

        // Cenário externo (pit down, e == null -> principalVivo == false) com pidPrincipal vivo em ativos: deve retornar [100,400], nunca vazio.
        var raizesExterno = PidArquivo.SelecionarRaizesParaEncerrar(
            pidPrincipal: 100,
            inicioPrincipal: 500,
            principalVivo: false,
            ativos: ativos,
            arvore: arvore,
            obterInicio: pid => inicios.TryGetValue(pid, out var t) ? t : null,
            verificarViva: e => inicios.ContainsKey(e.Pid));
        checar(raizesExterno.SequenceEqual([100, 400]),
            $"#102 sinalização única (externo/pit down): pidPrincipal vivo em ativos deve ser retornado [100,400] (obtido: [{string.Join(",", raizesExterno)}])");

        // Pai principal morto (100 fora): 200 vira a única raiz da subárvore [200,300].
        var iniciosSem100 = new Dictionary<int, long> { [200] = 510, [300] = 520 };
        var raizesSemPai = PidArquivo.SelecionarRaizesParaEncerrar(
            pidPrincipal: 100,
            inicioPrincipal: 500,
            principalVivo: false,
            ativos: [new(100, 500, "sh"), new(200, 510, "app"), new(300, 520, "worker")],
            arvore: arvore,
            obterInicio: pid => iniciosSem100.TryGetValue(pid, out var t) ? t : null,
            verificarViva: e => iniciosSem100.ContainsKey(e.Pid));
        checar(raizesSemPai.SequenceEqual([200]),
            $"#102 sinalização única: sem pai vivo deve sinalizar apenas [200] (obtido: [{string.Join(",", raizesSemPai)}])");

        // (2) Integração real com Runner.Parar em perfil Comando com pai + filho vivo: encerra apenas a raiz na fase graciosa.
        var pastaCmd = Path.Combine(fx, "cmd-sinal-unico-102");
        Directory.CreateDirectory(pastaCmd);
        var pidFilhoArq = Path.Combine(fx, "filho-sinal-unico-102.pid");
        if (File.Exists(pidFilhoArq)) File.Delete(pidFilhoArq);
        var cmdArvore = So.Windows
            ? $"\"{exeTeste}\" --fake-neto-vivo --pid-out \"{pidFilhoArq}\" --duracao-ms 60000"
            : $"\"{exeTeste}\" --fake-neto-vivo --pid-out \"{pidFilhoArq}\" --duracao-ms 60000";

        var cfgAntes = File.ReadAllText(Config.Arquivo);
        var sinalizados = new List<(int Pid, bool Forcar)>();
        var runner = new Runner(
            encerrar: (pid, forcar) =>
            {
                lock (sinalizados) sinalizados.Add((pid, forcar));
                So.Encerrar(pid, forcar);
            },
            stopTimeoutSeg: 3);

        try
        {
            var cfgObj = JsonNode.Parse(cfgAntes) as JsonObject ?? new JsonObject();
            var perfisObj = cfgObj["perfis"] as JsonObject ?? new JsonObject();
            perfisObj["cmd-sinal-unico-102"] = new JsonObject
            {
                ["tipo"] = "comando",
                ["pasta"] = pastaCmd,
                ["comando"] = cmdArvore,
                ["shell"] = "auto",
            };
            cfgObj["perfis"] = perfisObj;
            File.WriteAllText(Config.Arquivo, cfgObj.ToJsonString());

            var pCmd = Config.LerPerfil(Config.Ler(), "cmd-sinal-unico-102");
            await runner.Acao("cmd-sinal-unico-102", "start");

            var filhoGravou = await EsperarAsync(() => Task.FromResult(File.Exists(pidFilhoArq) && !string.IsNullOrWhiteSpace(File.ReadAllText(pidFilhoArq))), 15000);
            checar(filhoGravou, "#102 sinalização única: filho do perfil Comando deveria gravar seu PID");
            var pidFilho = int.Parse(File.ReadAllText(pidFilhoArq).Trim());
            pidsLimpeza.Add(pidFilho);

            var pidPai = PidArquivo.Ler(pCmd)?.Pid ?? 0;
            if (pidPai > 0) pidsLimpeza.Add(pidPai);
            // Aguarda pit.arvore registrar pai e filho (ou ResolverAtivos enxergar >= 2 processos).
            var viuArvore = await EsperarAsync(() => Task.FromResult(PidArquivo.ResolverAtivos(pCmd).Count >= 2), 15000);
            checar(viuArvore, "#102 sinalização única: ResolverAtivos deve enxergar pai e filho antes do Parar");

            await runner.Parar("cmd-sinal-unico-102");

            List<(int Pid, bool Forcar)> graciosos;
            lock (sinalizados) graciosos = sinalizados.Where(x => !x.Forcar).ToList();
            checar(graciosos.Count == 1 && (pidPai <= 0 || graciosos[0].Pid == pidPai),
                $"#102 sinalização única: fase graciosa de PlanoComando deve chamar encerrar exatamente 1 vez na raiz ({pidPai}), nunca duplicando no filho ({pidFilho}); chamadas=[{string.Join(", ", graciosos.Select(x => $"{x.Pid}:{x.Forcar}"))}]");
            checar(!So.ProcessoVivo(pidFilho), "#102 sinalização única: filho deve encerrar após parada do Comando");
        }
        finally
        {
            try { await runner.Parar("cmd-sinal-unico-102"); } catch { }
            File.WriteAllText(Config.Arquivo, cfgAntes);
        }
    }

    static async Task<bool> EsperarAsync(Func<Task<bool>> condicao, int timeoutMs)
    {
        var limite = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < limite)
        {
            if (await condicao()) return true;
            await Task.Delay(50);
        }
        return await condicao();
    }
}
