$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$dll = Join-Path $repo 'src\Pitstop.Cli\bin\Release\net10.0\pit.dll'
if (-not (Test-Path $dll)) { throw "Build CLI first: $dll" }

$tmp = Join-Path $env:TEMP ('pitstop-mcp-test-' + [Guid]::NewGuid().ToString('N'))
$oldRoot = $env:PIT_RAIZ
$oldAuto = $env:PIT_SEM_AUTOSTART
$oldBrowser = $env:RUNNER_ABRIR_NAVEGADOR
$proc = $null

function Rpc([int]$id, [string]$method, [object]$p) {
    @{ jsonrpc = '2.0'; id = $id; method = $method; params = $p } | ConvertTo-Json -Depth 12 -Compress
}
try {
    New-Item -ItemType Directory -Force $tmp | Out-Null
    Copy-Item -Recurse (Join-Path $repo 'web') (Join-Path $tmp 'web')
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()
    Set-Content -LiteralPath (Join-Path $tmp '.env') -Value "RUNNER_PORTA=$port" -Encoding Ascii
    $env:PIT_RAIZ = $tmp
    $env:PIT_SEM_AUTOSTART = '1'
    $env:RUNNER_ABRIR_NAVEGADOR = 'false'

    $argList = @('"' + $dll + '"', 'ui', "$port")
    $proc = Start-Process -FilePath 'dotnet' -ArgumentList $argList -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $tmp 'server.stdout') -RedirectStandardError (Join-Path $tmp 'server.stderr')
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 150
        try {
            $null = Invoke-RestMethod -Uri "http://127.0.0.1:$port/api/status" -TimeoutSec 2
            $ready = $true
            break
        } catch { }
        if ($proc.HasExited) { break }
    }
    if (-not $ready) { throw 'Servidor isolado nÃ£o iniciou' }

    $reqs = @(
        (Rpc 1 'initialize' @{ protocolVersion = '2024-11-05'; capabilities = @{}; clientInfo = @{ name = 'smoke'; version = '1' } }),
        (Rpc 2 'tools/list' @{}),
        (Rpc 3 'tools/call' @{ name = 'pitstop_status'; arguments = @{} }),
        (Rpc 4 'tools/call' @{ name = 'pitstop_save_profile'; arguments = @{ perfil = 'mcp-teste'; dados = @{ tipo = 'comando'; comando = 'echo ok'; shell = 'auto' } } }),
        (Rpc 9 'tools/call' @{ name = 'pitstop_save_profile'; arguments = @{ perfil = 'mcp-teste'; dados = @{ autoIniciar = $false } } }),
        (Rpc 10 'tools/call' @{ name = 'pitstop_profile'; arguments = @{ perfil = 'mcp-teste' } }),
        (Rpc 5 'tools/call' @{ name = 'pitstop_profiles'; arguments = @{} }),
        (Rpc 6 'tools/call' @{ name = 'pitstop_logs'; arguments = @{ perfil = 'mcp-teste'; linhas = 20 } }),
        (Rpc 7 'tools/call' @{ name = 'pitstop_delete_profile'; arguments = @{ perfil = 'mcp-teste' } }),
        (Rpc 8 'tools/call' @{ name = 'pitstop_profiles'; arguments = @{} }),
        (Rpc 11 'tools/call' @{ name = 'pitstop_action'; arguments = @{ perfil = 'qualquer'; acao = 'formatar' } })
    )
    # Stdin explicito em UTF-8 sem BOM: o pipe nativo do PS 5.1 prefixa BOM na 1a linha e derruba o initialize.
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = 'dotnet'
    $psi.Arguments = '"' + $dll + '" mcp'
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object Text.UTF8Encoding $false
    $mcp = [Diagnostics.Process]::Start($psi)
    $errTask = $mcp.StandardError.ReadToEndAsync()
    $stdin = New-Object IO.StreamWriter($mcp.StandardInput.BaseStream, (New-Object Text.UTF8Encoding $false))
    $stdin.NewLine = "`n"
    foreach ($q in $reqs) { $stdin.WriteLine($q) }
    $stdin.Flush(); $stdin.Close()
    $stdoutText = $mcp.StandardOutput.ReadToEnd()
    if (-not $mcp.WaitForExit(60000)) { $mcp.Kill(); throw 'MCP nao encerrou' }
    if ($mcp.ExitCode -ne 0) { throw "MCP exited $($mcp.ExitCode): $($errTask.Result)" }
    $out = @($stdoutText -split "`r?`n" | Where-Object { $_.Trim() })
    if ($out.Count -ne $reqs.Count) { throw "Expected $($reqs.Count) messages, got $($out.Count): $out" }
    $r = @($out | ForEach-Object { $_ | ConvertFrom-Json })
    if ($r[0].result.serverInfo.name -ne 'pitstop') { throw 'initialize failed' }
    if ($r[1].result.tools.Count -lt 19) { throw 'Missing MCP tools' }
    if ($null -eq $r[1].result.tools[0].annotations.readOnlyHint) { throw 'Missing tool annotations' }
    foreach ($index in @(2,3,4,5,6,7,8,9)) {
        if ($r[$index].result.isError) { throw "Tool $index failed: $($r[$index].result.content[0].text)" }
    }
    $perfil = $r[5].result.content[0].text | ConvertFrom-Json
    if ($perfil.comando -ne 'echo ok') { throw 'Profile patch lost the existing command' }
    $lista = @($r[6].result.content[0].text | ConvertFrom-Json)
    if (-not ($lista | Where-Object { $_.nome -eq 'mcp-teste' })) { throw 'Profile not created' }
    $depois = @($r[9].result.content[0].text | ConvertFrom-Json)
    if ($depois | Where-Object { $_.nome -eq 'mcp-teste' }) { throw 'Profile not removed' }
    Write-Host 'OK MCP: initialize, tools/list, status, create/list/delete profile, logs (isolated)'
    # #85: enum, allowlist e anotacoes de pitstop_action vem do catalogo de acoes; acao fora do catalogo e recusada
    $acaoTool = @($r[1].result.tools | Where-Object { $_.name -eq 'pitstop_action' })[0]
    $esperadas = @('start','debug','stop','reiniciar','build','sync','preparar','abrir','terminal','limpar')
    if ((@($acaoTool.inputSchema.properties.acao.enum) -join ',') -ne ($esperadas -join ',')) { throw 'enum de pitstop_action diferente do catalogo' }
    if ($acaoTool.annotations.readOnlyHint -or -not $acaoTool.annotations.destructiveHint) { throw 'pitstop_action deveria ser mutavel e destrutiva' }
    foreach ($t in @($r[1].result.tools | Where-Object { $_.name -in @('pitstop_status','pitstop_logs','pitstop_settings') })) { if (-not $t.annotations.readOnlyHint) { throw "$($t.name) deveria ser somente leitura" } }
    if (-not $r[10].result.isError -or $r[10].result.content[0].text -notmatch 'permitida') { throw ('acao fora do catalogo deveria ser recusada: ' + ($r[10] | ConvertTo-Json -Depth 6)) }
    Write-Host 'OK MCP: pitstop_action usa o catalogo (enum, anotacoes) e recusa acao desconhecida'

    # #83: perfil de tipo desconhecido no meio de dois bons: o MCP lista os bons e marca o ruim com o erro
    $cfgBase = Join-Path $tmp 'config\perfis.json'
    New-Item -ItemType Directory -Force (Split-Path $cfgBase) | Out-Null
    Set-Content -LiteralPath $cfgBase -Encoding UTF8 -Value '{"perfis":{"bom-a":{"tipo":"comando","comando":"echo a"},"ruim":{"tipo":"Tomcat"},"bom-b":{"tipo":"npm","pasta":"x"}}}'
    $psi.Arguments = '"' + $dll + '" mcp'
    $mcp2 = [Diagnostics.Process]::Start($psi)
    $stdin2 = New-Object IO.StreamWriter($mcp2.StandardInput.BaseStream, (New-Object Text.UTF8Encoding $false))
    $stdin2.NewLine = "`n"
    $stdin2.WriteLine((Rpc 1 'initialize' @{ protocolVersion = '2024-11-05'; capabilities = @{}; clientInfo = @{ name = 'smoke'; version = '1' } }))
    $stdin2.WriteLine((Rpc 2 'tools/call' @{ name = 'pitstop_profiles'; arguments = @{} }))
    $stdin2.Flush(); $stdin2.Close()
    $saida2 = @($mcp2.StandardOutput.ReadToEnd() -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
    $null = $mcp2.WaitForExit(30000)
    if ($saida2[1].result.isError) { throw "MCP com perfil ruim falhou: $($saida2[1].result.content[0].text)" }
    $lista2 = @($saida2[1].result.content[0].text | ConvertFrom-Json | ForEach-Object { $_ })
    $bons = @($lista2 | Where-Object { (@('bom-a', 'bom-b') -contains $_.nome) -and -not $_.erro })
    $ruim = @($lista2 | Where-Object { $_.nome -eq 'ruim' })
    if ($bons.Count -ne 2 -or $ruim.Count -ne 1 -or $ruim[0].erro -notmatch 'Tomcat' -or -not $ruim[0].invalido) { throw ('MCP deveria listar os bons e marcar o ruim com o erro: ' + $saida2[1].result.content[0].text) }
    Write-Host 'OK MCP: perfil de tipo invalido isolado na listagem'
} finally {
    if ($proc -and -not $proc.HasExited) {
        $proc.Kill()
        $proc.WaitForExit()
    }
    $env:PIT_RAIZ = $oldRoot
    $env:PIT_SEM_AUTOSTART = $oldAuto
    $env:RUNNER_ABRIR_NAVEGADOR = $oldBrowser
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
