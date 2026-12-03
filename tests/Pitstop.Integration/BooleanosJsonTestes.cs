using System.Text.Json.Nodes;
using Pitstop;

/// <summary>Leitura única de booleanos do JSON (JsonAux.Bool) e os padrões por campo do perfis.json.</summary>
static class BooleanosJsonTestes
{
    public static void Executar(Action<bool, string> checar)
    {
        foreach (var padrao in new[] { false, true })
        {
            var o = JsonNode.Parse("""{"v":true,"f":false,"s":"true","s2":"false","n":1,"n0":0,"nulo":null,"obj":{},"arr":[]}""");
            checar(JsonAux.Bool(o, "v", padrao), "Bool: true literal é true (padrão " + padrao + ")");
            checar(!JsonAux.Bool(o, "f", padrao), "Bool: false literal é false (padrão " + padrao + ")");
            foreach (var chave in new[] { "s", "s2", "n", "n0", "nulo", "obj", "arr", "ausente" })
                checar(JsonAux.Bool(o, chave, padrao) == padrao, "Bool: valor estranho/ausente '" + chave + "' devolve o padrão " + padrao + " sem lançar");
            checar(JsonAux.Bool(null, "x", padrao) == padrao, "Bool: nó nulo devolve o padrão " + padrao);
            checar(JsonAux.Bool(JsonNode.Parse("[true]"), "x", padrao) == padrao, "Bool: não objeto devolve o padrão " + padrao);
        }
        checar(!JsonAux.Bool(JsonNode.Parse("{}"), "x"), "Bool: padrão implícito é false");

        // Padrões por campo, lidos de perfis.json (valores estranhos viram o padrão do campo).
        var estranho = JsonNode.Parse("""{"compilarAntes":"nao","ativo":"nao","prepararAoIniciar":"true","syncAutomatico":1,"publicacaoDireta":null,"reloadAutomatico":{},"abrirNavegadorPronto":"true","autoIniciar":1}""");
        checar(JsonAux.Bool(estranho, "compilarAntes", true), "padrão true: compilarAntes estranho continua true");
        checar(JsonAux.Bool(estranho, "ativo", true), "padrão true: ativo estranho continua true");
        foreach (var chave in new[] { "prepararAoIniciar", "syncAutomatico", "publicacaoDireta", "reloadAutomatico", "abrirNavegadorPronto", "autoIniciar" })
            checar(!JsonAux.Bool(estranho, chave), "padrão false: " + chave + " estranho continua false");
        var vazio = JsonNode.Parse("{}");
        checar(JsonAux.Bool(vazio, "compilarAntes", true) && JsonAux.Bool(vazio, "ativo", true), "padrão true: ausentes continuam true");
        var falsos = JsonNode.Parse("""{"compilarAntes":false,"ativo":false}""");
        checar(!JsonAux.Bool(falsos, "compilarAntes", true) && !JsonAux.Bool(falsos, "ativo", true), "padrão true: false literal desliga");
        Console.WriteLine("OK #88 leitura única de booleanos do JSON: só true/false, nunca lança, padrão por campo");
    }
}
