using Pitstop;
using Pitstop.Cli;

/// <summary>Uma opção da linha de comando: o nome oficial (o primeiro) e os apelidos antigos, que continuam valendo.</summary>
sealed record OpcaoCli(params string[] Nomes)
{
    public string Oficial => Nomes[0];
    public bool Casa(string arg) => Nomes.Contains(arg, StringComparer.Ordinal);
}

/// <summary>Uma linha da ajuda: como se escreve e o que faz.</summary>
sealed record LinhaAjuda(string Uso, string Texto);

/// <summary>O argumento sem traço depois do comando.</summary>
enum Posicional
{
    Nenhum,
    /// <summary>Nome de um perfil existente (obrigatório).</summary>
    Perfil,
    /// <summary>Porta, opcional (pit ui).</summary>
    Porta,
}

/// <summary>Tudo o que um comando recebe já interpretado: o comando como foi digitado, o perfil e as opções (pelo nome oficial).</summary>
sealed class ContextoCli(string cmd, string? nome, Runner? runner, Perfil? perfil, IReadOnlySet<string> opcoes, string[]? args = null)
{
    public string Cmd { get; } = cmd;
    public string? Nome { get; } = nome;
    public Runner Runner => runner!;
    /// <summary>Perfil lido da configuração (só nos comandos de <see cref="Posicional.Perfil"/>).</summary>
    public Perfil Perfil => perfil!;
    /// <summary>Argumentos brutos após o comando principal (usado por comandos com <see cref="ComandoCli.ArgsProprios"/>).</summary>
    public string[] Args { get; } = args ?? [];
    public bool Tem(string oficial) => opcoes.Contains(oficial);
}

/// <summary>
/// Um comando da CLI. A tabela <see cref="Cli.Comandos"/> é a única fonte do que existe: reconhecer o comando (nome ou
/// apelido), recusar opção desconhecida, despachar e escrever o <c>--help</c>.
/// </summary>
sealed record ComandoCli
{
    public required string Nome { get; init; }
    public string[] Apelidos { get; init; } = [];
    /// <summary>Opções aceitas; qualquer outra é recusada (salvo <see cref="IgnoraOpcoes"/>).</summary>
    public OpcaoCli[] Opcoes { get; init; } = [];
    public Posicional Posicional { get; init; } = Posicional.Nenhum;
    /// <summary>Opção que dispensa o perfil (<c>down --todos</c>): sem perfil, o comando trata a opção.</summary>
    public string? DispensaPerfil { get; init; }
    public required LinhaAjuda[] Ajuda { get; init; }
    public required Func<ContextoCli, Task<int>> Executar { get; init; }
    /// <summary>Precisa do <see cref="Runner"/> (os comandos de ajuda, versão e MCP não criam um).</summary>
    public bool UsaRunner { get; init; } = true;
    /// <summary>O log do perfil sai direto no console (todos, menos a tela).</summary>
    public bool LogNoConsole { get; init; } = true;
    /// <summary>Comandos de protocolo (MCP, capabilities, ajuda, versão) nunca recusaram opções extras.</summary>
    public bool IgnoraOpcoes { get; init; }
    /// <summary>Comando com subcomandos/opções com valor que faz a própria validação dos argumentos brutos.</summary>
    public bool ArgsProprios { get; init; }

    public bool Responde(string cmd) => Nome == cmd || Apelidos.Contains(cmd, StringComparer.Ordinal);

    public OpcaoCli? Opcao(string arg) => Opcoes.FirstOrDefault(o => o.Casa(arg));
}

static partial class Cli
{
    static readonly OpcaoCli Debug = new("--debug");
    static readonly OpcaoCli Compilar = new("--build");
    static readonly OpcaoCli SemCompilar = new("--sem-compilar");
    static readonly OpcaoCli Desacoplar = new("--detach", "-d");
    static readonly OpcaoCli Forcar = new("--forcar", "-f");
    static readonly OpcaoCli Reiniciar = new("--reiniciar", "-r");
    static readonly OpcaoCli Todos = new("--todos");
    static readonly OpcaoCli Json = new("--json");
    /// <summary>--apagar-base, com os apelidos --com-base e -b (a lista é a mesma que o HTTP e a documentação usam).</summary>
    static readonly OpcaoCli ApagarBase = new(Opcoes.ApagarBaseCli.ToArray());

    /// <summary>
    /// A tabela única de comandos, na ordem do <c>--help</c>. Para um comando novo: uma entrada aqui (nome, apelidos, opções,
    /// ajuda e o que executar); reconhecimento, validação de opções, despacho e ajuda saem dela.
    /// </summary>
    public static readonly ComandoCli[] Comandos =
    [
        new()
        {
            Nome = "ui", Posicional = Posicional.Porta, LogNoConsole = false,
            Ajuda = [new("ui [porta]", "tela web (padrão 9999 / RUNNER_PORTA)")],
            Executar = c => Tela(c.Runner, int.TryParse(c.Nome, out var porta) ? porta : Ajustes.Porta),
        },
        new()
        {
            Nome = "up", Apelidos = ["start"], Posicional = Posicional.Perfil, Opcoes = [Debug, Compilar, SemCompilar, Desacoplar],
            Ajuda =
            [
                new("up <perfil> [--debug] [--build] [--detach|-d]", "sobe no terminal atual (Ctrl+C para parar) ou em segundo plano com --detach"),
                new("up <app> [--sem-compilar]", "app Java: não compila antes"),
                new("start|up <perfil> [--detach|-d]", "inicia no terminal atual (ou em segundo plano)"),
            ],
            Executar = c => NoTerminal(c.Runner, c.Nome!, c.Tem("--debug"), c.Tem("--build"), c.Tem("--sem-compilar"), c.Tem("--detach")),
        },
        new()
        {
            Nome = "down", Apelidos = ["stop"], Posicional = Posicional.Perfil, Opcoes = [Todos], DispensaPerfil = "--todos",
            Ajuda =
            [
                new("down|stop <perfil>", "para o perfil"),
                new("down|stop --todos", "para todos os perfis com ownership confirmado"),
            ],
            Executar = async c =>
            {
                // --todos percorre a configuração: não procura um perfil chamado --todos
                if (c.Tem("--todos")) await c.Runner.PararTodos(Config.NomesPerfis(Config.Ler()));
                else await c.Runner.Parar(c.Nome!);
                return 0;
            },
        },
        new()
        {
            Nome = "remover", Apelidos = ["remove"], Posicional = Posicional.Perfil, Opcoes = [ApagarBase],
            Ajuda = [new("remover|remove <perfil> [--apagar-base|-b]", "remove o perfil (recusa se no ar; opção de apagar a base)")],
            Executar = Remover,
        },
        new()
        {
            Nome = "perfil", UsaRunner = false, ArgsProprios = true,
            Ajuda =
            [
                new("perfil copiar <origem> <novo> [--repo <pasta>] [--porta <n>]", "copia um perfil (opções de repo e porta)"),
                new("perfil vmarg <perfil> <-Dx=y> [--remover|-r]", "adiciona, atualiza ou remove um vmArg do perfil"),
            ],
            Executar = PerfilCmd,
        },
        new()
        {
            Nome = "restart", Posicional = Posicional.Perfil, Opcoes = [Debug, Compilar, SemCompilar, Desacoplar],
            Ajuda = [new("restart <perfil> [--detach|-d]", "para e inicia novamente no terminal (ou em segundo plano)")],
            Executar = async c =>
            {
                await c.Runner.Parar(c.Nome!);
                return await NoTerminal(c.Runner, c.Nome!, c.Tem("--debug"), c.Tem("--build"), c.Tem("--sem-compilar"), c.Tem("--detach"));
            },
        },
        new()
        {
            Nome = "logs", Posicional = Posicional.Perfil,
            Ajuda = [new("logs <perfil>", "último log persistido (Comando, Tomcat ou execuções --detach)")],
            Executar = Logs,
        },
        new()
        {
            Nome = "build", Posicional = Posicional.Perfil, Opcoes = [Forcar, Reiniciar, Debug, SemCompilar],
            Ajuda = [new("build <perfil> [--forcar|-f] [--reiniciar|-r]", "build dos artefatos ativos (recusa se no ar)")],
            Executar = Build,
        },
        new()
        {
            Nome = "sync", Posicional = Posicional.Perfil,
            Ajuda = [new("sync <perfil>", "copia estáticos/classes para a pasta explodida")],
            Executar = c =>
            {
                c.Runner.Sync(c.Nome!);
                return Task.FromResult(0);
            },
        },
        new()
        {
            Nome = "status", Opcoes = [Json],
            Ajuda = [new("status", "perfis, NO AR/parado, último build/sync e docBase (--json em JSON)")],
            Executar = Status,
        },
        new()
        {
            Nome = "projetos",
            Ajuda = [new("projetos", "repositórios e módulos war encontrados")],
            Executar = ListarProjetos,
        },
        new()
        {
            Nome = "ajustes",
            Ajuda = [new("ajustes", "ajustes globais (.env) e onde ficam os arquivos")],
            Executar = MostrarAjustes,
        },
        new()
        {
            Nome = "capabilities", UsaRunner = false, IgnoraOpcoes = true,
            Ajuda = [new("capabilities", "catálogo JSON de ferramentas para agentes de IA")],
            Executar = _ =>
            {
                Console.WriteLine(Mcp.CatalogoJson());
                return Task.FromResult(0);
            },
        },
        new()
        {
            Nome = "mcp", UsaRunner = false, IgnoraOpcoes = true,
            Ajuda = [new("mcp", "servidor MCP stdio para agentes locais (requer UI rodando)")],
            Executar = _ => Mcp.Rodar(),
        },
        new()
        {
            Nome = "version", Apelidos = ["--version", "-v", "-V", "--versao"], UsaRunner = false, IgnoraOpcoes = true,
            Ajuda = [new("version|-v|--version", "exibe a versão instalada do Pitstop")],
            Executar = _ =>
            {
                Console.WriteLine(Versao());
                return Task.FromResult(0);
            },
        },
        new()
        {
            Nome = "--help", Apelidos = ["-h", "/?"], UsaRunner = false, IgnoraOpcoes = true,
            Ajuda = [new("-h|--help", "exibe esta ajuda")],
            Executar = _ =>
            {
                Ajuda();
                return Task.FromResult(0);
            },
        },
    ];

    static ComandoCli? Achar(string cmd) => Comandos.FirstOrDefault(c => c.Responde(cmd));

    /// <summary>O texto do <c>--help</c>, gerado da tabela (a coluna do texto alinha pelo uso mais comprido que cabe).</summary>
    static string TextoAjuda()
    {
        const int Coluna = 35;
        var sb = new System.Text.StringBuilder("uso: pit <comando> [perfil] [flags]");
        foreach (var l in Comandos.SelectMany(c => c.Ajuda))
            sb.Append("\n  ").Append(l.Uso.Length >= Coluna ? l.Uso + " " : l.Uso.PadRight(Coluna)).Append(l.Texto);
        return sb.ToString();
    }

    static void Ajuda() => Console.WriteLine(TextoAjuda());
}
