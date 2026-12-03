param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$repo = Split-Path $PSScriptRoot -Parent
$dll = Join-Path $repo "src\Pitstop.Cli\bin\$Configuration\net10.0\pit.dll"
if (-not (Test-Path $dll)) { throw "pit.dll not found: $dll (run dotnet build first)" }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found in PATH' }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("pitstop-smoke-" + [Guid]::NewGuid().ToString('N'))
$proc = $null
$http = $null
$oldRoot = $env:PIT_RAIZ
$oldAuto = $env:PIT_SEM_AUTOSTART
$oldBrowser = $env:RUNNER_ABRIR_NAVEGADOR

try {
    New-Item -ItemType Directory -Force $tmp | Out-Null
    Copy-Item -Recurse (Join-Path $repo 'web') (Join-Path $tmp 'web')
    # #88: o stop do Comando segue STOP_TIMEOUT_SEG; o cenário de reinício foi escrito com os 5 s de antes
    Set-Content -Path (Join-Path $tmp '.env') -Value 'STOP_TIMEOUT_SEG=5' -Encoding utf8

    $env:PIT_RAIZ = $tmp
    $env:PIT_SEM_AUTOSTART = '1'
    $env:RUNNER_ABRIR_NAVEGADOR = 'false'

    & dotnet $dll status | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "pit status failed with exit code $LASTEXITCODE" }

    $versionOut = (& dotnet $dll --version 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $versionOut -notmatch '^\d+\.\d+\.\d+$') {
        throw "pit --version smoke failed: exit=$LASTEXITCODE output=$versionOut"
    }

    $helpOut = (& dotnet $dll --help 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) {
        throw "pit --help smoke failed: exit=$LASTEXITCODE output=$helpOut"
    }
    foreach ($esperado in @(
        'ui', 'start|up', 'down|stop --todos', 'restart', 'logs',
        'build', '--forcar|-f', '--reiniciar|-r', 'sync', 'remover', '--apagar-base|-b',
        'status', 'projetos', 'ajustes', 'capabilities', 'mcp', '--version'
    )) {
        if ($helpOut.IndexOf($esperado, [StringComparison]::Ordinal) -lt 0) {
            throw "pit --help missing '$esperado': output=$helpOut"
        }
    }

    $oldPrefCli = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $badOptOut = (& dotnet $dll --invalida 2>&1 | Out-String).Trim()
        $badOptCode = $LASTEXITCODE
        $badCmdOut = (& dotnet $dll comando-inexistente 2>&1 | Out-String).Trim()
        $badCmdCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $oldPrefCli
    }
    if ($badOptCode -eq 0 -or $badOptOut -notmatch 'desconhecida.*--invalida' -or $badOptOut -notmatch '--help' -or $badOptOut -match 'informe o perfil') {
        throw "pit --invalida smoke failed: exit=$badOptCode output=$badOptOut"
    }
    if ($badCmdCode -eq 0 -or $badCmdOut -notmatch 'comando desconhecido.*comando-inexistente' -or $badCmdOut -notmatch '--help' -or $badCmdOut -match 'informe o perfil') {
        throw "pit comando-inexistente smoke failed: exit=$badCmdCode output=$badCmdOut"
    }

    $cfgPath = Join-Path $tmp 'config\perfis.json'
    if (-not (Test-Path $cfgPath)) { throw 'status did not create config/perfis.json' }
    $cfg = Get-Content $cfgPath -Raw | ConvertFrom-Json
    if ($null -eq $cfg.perfis) { throw 'generated config does not contain perfis' }

    # Perfil Comando: execução, mesma sessão, fail-fast, fallback da pasta e precedência .env < env do perfil.
    $work = Join-Path $tmp 'command-work'
    New-Item -ItemType Directory -Force $work | Out-Null
    $envFile = Join-Path $tmp 'command.env'
    Set-Content -Path $envFile -Value 'PIT_ENV_TEST=from-file' -Encoding UTF8

    $runningOnWindows = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
    $sameSession = if ($runningOnWindows) { "set PIT_SAME=works`necho %PIT_SAME%" } else { "PIT_SAME=works`necho `"`$PIT_SAME`"" }
    $envEcho = if ($runningOnWindows) { 'echo %PIT_ENV_TEST%' } else { 'echo "$PIT_ENV_TEST"' }
    $cwdEcho = if ($runningOnWindows) { 'cd' } else { 'pwd' }
    $failFast = if ($runningOnWindows) { "echo before`ncmd /d /c exit 7`necho after" } else { "echo before`nfalse`necho after" }
    $longRun = if ($runningOnWindows) { 'ping 127.0.0.1 -t >nul' } else { 'sleep 60' }

    $testCfg = [ordered]@{
        projetosDir = $work
        perfis = [ordered]@{
            simple = [ordered]@{ tipo = 'comando'; comando = "echo stdout-ok`necho stderr-ok 1>&2"; shell = 'auto' }
            session = [ordered]@{ tipo = 'comando'; comando = $sameSession; shell = 'auto' }
            env = [ordered]@{ tipo = 'comando'; comando = $envEcho; shell = 'auto'; envArquivo = $envFile; env = 'PIT_ENV_TEST=inline' }
            fallback = [ordered]@{ tipo = 'comando'; comando = $cwdEcho; shell = 'auto' }
            failfast = [ordered]@{ tipo = 'comando'; comando = $failFast; shell = 'auto' }
            longrun = [ordered]@{ tipo = 'comando'; comando = $longRun; shell = 'auto' }
            timeout = [ordered]@{ tipo = 'comando'; comando = $longRun; shell = 'auto'; timeoutExecucaoSeg = 1 }
            autoblocked = [ordered]@{ tipo = 'comando'; comando = $longRun; shell = 'auto'; autoIniciar = $true }
            logrotate = [ordered]@{ tipo = 'comando'; comando = 'echo rotation'; shell = 'auto' }
        }
    }
    $testCfg | ConvertTo-Json -Depth 8 | Set-Content -Path $cfgPath -Encoding UTF8

    function Invoke-CommandProfile([string]$Name) {
        $oldPreference = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $out = (& dotnet $dll up $Name 2>&1 | Out-String)
            $code = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $oldPreference
        }
        [pscustomobject]@{ Output = $out; ExitCode = $code }
    }

    $simple = Invoke-CommandProfile 'simple'
    if ($simple.ExitCode -ne 0 -or $simple.Output -notmatch 'stdout-ok' -or $simple.Output -notmatch 'stderr-ok') {
        throw "command stdout/stderr smoke failed: exit=$($simple.ExitCode) output=$($simple.Output)"
    }

    $session = Invoke-CommandProfile 'session'
    if ($session.ExitCode -ne 0 -or $session.Output -notmatch 'works') {
        throw "command same-shell-session smoke failed: exit=$($session.ExitCode) output=$($session.Output)"
    }

    $envResult = Invoke-CommandProfile 'env'
    if ($envResult.ExitCode -ne 0 -or $envResult.Output -notmatch '(?m)^inline\s*$' -or $envResult.Output -match 'from-file') {
        throw "command env precedence smoke failed: exit=$($envResult.ExitCode) output=$($envResult.Output)"
    }

    $fallback = Invoke-CommandProfile 'fallback'
    if ($fallback.ExitCode -ne 0 -or $fallback.Output -notmatch [regex]::Escape($work)) {
        throw "command working-directory fallback smoke failed: exit=$($fallback.ExitCode) output=$($fallback.Output)"
    }

    $cfgMissingGlobal = Get-Content $cfgPath -Raw | ConvertFrom-Json
    $cfgMissingGlobal.projetosDir = Join-Path $tmp 'missing-projects-dir'
    $cfgMissingGlobal | ConvertTo-Json -Depth 8 | Set-Content -Path $cfgPath -Encoding UTF8
    $homeFallback = Invoke-CommandProfile 'fallback'
    $expectedHome = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    if (-not $expectedHome) { $expectedHome = $HOME }
    if ($homeFallback.ExitCode -ne 0 -or $homeFallback.Output -notmatch [regex]::Escape($expectedHome)) {
        throw "command HOME fallback smoke failed: exit=$($homeFallback.ExitCode) output=$($homeFallback.Output)"
    }

    $fail = Invoke-CommandProfile 'failfast'
    if ($fail.ExitCode -eq 0 -or $fail.Output -notmatch 'before' -or $fail.Output -match '(?m)^after\s*$') {
        throw "command fail-fast smoke failed: exit=$($fail.ExitCode) output=$($fail.Output)"
    }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()

    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = (Get-Command dotnet).Source
    $psi.UseShellExecute = $false
    $psi.Arguments = '"' + $dll + '" ui ' + $port
    $psi.Environment['PIT_RAIZ'] = $tmp
    $psi.Environment['PIT_SEM_AUTOSTART'] = '1'
    $psi.Environment['RUNNER_ABRIR_NAVEGADOR'] = 'false'
    $proc = [Diagnostics.Process]::Start($psi)

    $http = [Net.Http.HttpClient]::new()
    $http.Timeout = [TimeSpan]::FromSeconds(10)
    $base = "http://127.0.0.1:$port"
    $ready = $false
    for ($i = 0; $i -lt 40; $i++) {
        if ($proc.HasExited) { throw "pit ui exited early with code $($proc.ExitCode)" }
        try {
            $response = $http.GetAsync("$base/api/status").GetAwaiter().GetResult()
            if ([int]$response.StatusCode -eq 200) { $ready = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 250
    }
    if (-not $ready) { throw 'HTTP server did not become ready' }

    function Invoke-ProfileAction([string]$Name, [string]$Action) {
        $response = $null
        $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$base/api/p/$Name/$Action")
        $request.Headers.Add('X-PIT', '1')
        $request.Content = [Net.Http.StringContent]::new('')
        try {
            $response = $http.SendAsync($request).GetAwaiter().GetResult()
            if ([int]$response.StatusCode -ne 200) {
                $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                throw "POST $Name/$Action returned $([int]$response.StatusCode): $body"
            }
        } finally {
            if ($response) { $response.Dispose() }
            $request.Dispose()
        }
    }

    function Wait-CommandState([string]$Name, [bool]$Running, [int]$Attempts = 40) {
        for ($i = 0; $i -lt $Attempts; $i++) {
            $statusJson = $http.GetStringAsync("$base/api/status").GetAwaiter().GetResult() | ConvertFrom-Json
            $item = @($statusJson | Where-Object nome -eq $Name) | Select-Object -First 1
            $isRunning = $null -ne $item -and ($null -ne $item.execucao -or $item.emUso -eq $true)
            if ($isRunning -eq $Running) { return $item }
            Start-Sleep -Milliseconds 250
        }
        throw "$Name did not reach running=$Running"
    }

    $autoBlocked = Wait-CommandState 'autoblocked' $false
    if ($null -ne $autoBlocked.execucao -or $autoBlocked.emUso -eq $true) {
        throw 'PIT_SEM_AUTOSTART=1 did not suppress automatic command startup'
    }

    Invoke-ProfileAction 'longrun' 'start'
    $beforeRestart = Wait-CommandState 'longrun' $true

    $doubleStart = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$base/api/p/longrun/start")
    $doubleStart.Headers.Add('X-PIT', '1')
    $doubleStart.Content = [Net.Http.StringContent]::new('')
    $doubleStartResponse = $http.SendAsync($doubleStart).GetAwaiter().GetResult()
    if ([int]$doubleStartResponse.StatusCode -ne 400) { throw "second command instance returned $([int]$doubleStartResponse.StatusCode), expected 400" }

    $beforeDesde = $beforeRestart.execucao.desde
    Invoke-ProfileAction 'longrun' 'reiniciar'
    $restarted = $false
    for ($i = 0; $i -lt 60; $i++) {
        $statusJson = $http.GetStringAsync("$base/api/status").GetAwaiter().GetResult() | ConvertFrom-Json
        $long = @($statusJson | Where-Object nome -eq 'longrun') | Select-Object -First 1
        if ($null -ne $long.execucao -and $long.execucao.desde -ne $beforeDesde -and $long.execucao.tipo -eq 'comando') {
            $restarted = $true
            break
        }
        Start-Sleep -Milliseconds 250
    }
    if (-not $restarted) { throw 'longrun restart did not create a new command execution' }
    Invoke-ProfileAction 'longrun' 'stop'
    $null = Wait-CommandState 'longrun' $false

    Invoke-ProfileAction 'timeout' 'start'
    $timeoutStatus = Wait-CommandState 'timeout' $false 60
    if ($null -eq $timeoutStatus.ultimo -or $timeoutStatus.ultimo.motivo -ne 'timeout') {
        throw "command timeout did not record motivo=timeout"
    }

    for ($n = 0; $n -lt 12; $n++) {
        Invoke-ProfileAction 'logrotate' 'start'
        $null = Wait-CommandState 'logrotate' $false
    }
    $logDir = Join-Path $tmp 'cache\logrotate\logs'
    $logs = @(Get-ChildItem $logDir -Filter '*.log' -File -ErrorAction Stop)
    if ($logs.Count -lt 1 -or $logs.Count -gt 10) { throw "command log rotation kept $($logs.Count) files, expected 1..10" }
    if (@($logs | Where-Object Length -gt (5MB)).Count -gt 0) { throw 'command log exceeded 5 MB' }
    $persisted = (& dotnet $dll logs logrotate 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0 -or $persisted -notmatch 'rotation') { throw "persisted command log smoke failed: $persisted" }

    $rootResponse = $http.GetAsync("$base/").GetAwaiter().GetResult()
    if ([int]$rootResponse.StatusCode -ne 200) { throw "GET / returned $([int]$rootResponse.StatusCode)" }
    if ($rootResponse.Headers.GetValues('X-Content-Type-Options') -notcontains 'nosniff') { throw 'GET / missing X-Content-Type-Options: nosniff' }
    if (($rootResponse.Headers.GetValues('Content-Security-Policy') -join ';') -notmatch "frame-ancestors 'none'") { throw "GET / missing CSP frame-ancestors 'none'" }
    if ($rootResponse.Headers.GetValues('Referrer-Policy') -notcontains 'no-referrer') { throw 'GET / missing Referrer-Policy: no-referrer' }

    $badHost = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/status")
    $badHost.Headers.Host = 'example.invalid'
    $badHostResponse = $http.SendAsync($badHost).GetAwaiter().GetResult()
    if ([int]$badHostResponse.StatusCode -ne 403) { throw "invalid Host returned $([int]$badHostResponse.StatusCode), expected 403" }

    $put = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Put, "$base/api/cfg")
    $put.Content = [Net.Http.StringContent]::new('{"perfis":{}}', [Text.Encoding]::UTF8, 'application/json')
    $putResponse = $http.SendAsync($put).GetAwaiter().GetResult()
    if ([int]$putResponse.StatusCode -ne 403) { throw "PUT without X-PIT returned $([int]$putResponse.StatusCode), expected 403" }

    # Navegador de pastas: exige o cabeçalho X-PIT.
    $pastasNoHeader = $http.GetAsync("$base/api/pastas").GetAwaiter().GetResult()
    if ([int]$pastasNoHeader.StatusCode -ne 403) { throw 'GET /api/pastas without X-PIT should return 403' }
    foreach ($rota in '/api/projetos', '/api/mains') {
        $semHeader = $http.GetAsync("$base$rota").GetAwaiter().GetResult()
        if ([int]$semHeader.StatusCode -ne 403) { throw "GET $rota without X-PIT returned $([int]$semHeader.StatusCode), expected 403" }
    }
    # GET de rota que recebe caminho local: sempre com X-PIT.
    function Get-Pit([string]$url) {
        $r = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $url)
        $r.Headers.Add('X-PIT', '1')
        $resp = $http.SendAsync($r).GetAwaiter().GetResult()
        if (-not $resp.IsSuccessStatusCode) { throw "GET $url returned $([int]$resp.StatusCode)" }
        $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }

    # Diretórios: lista subpastas do diretório de teste, sem listar arquivos.
    $subDir = Join-Path $work 'sample-folder'
    New-Item -ItemType Directory -Force $subDir | Out-Null
    Set-Content -Path (Join-Path $work 'sample-file.txt') -Value 'sample'
    $reqFolders = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/pastas?dir=$([Uri]::EscapeDataString($work))")
    $reqFolders.Headers.Add('X-PIT', '1')
    $resFolders = $http.SendAsync($reqFolders).GetAwaiter().GetResult()
    if ([int]$resFolders.StatusCode -ne 200) { throw 'GET /api/pastas failed' }
    $dataFolders = $resFolders.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (@($dataFolders.pastas | Where-Object nome -eq 'sample-folder').Count -ne 1) { throw 'directory not listed' }
    if (@($dataFolders.pastas | Where-Object nome -eq 'sample-file.txt').Count -ne 0) { throw 'file listed as folder' }
    $missingDir = Join-Path $work 'missing-directory'
    $missingReq = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/pastas?dir=$([Uri]::EscapeDataString($missingDir))")
    $missingReq.Headers.Add('X-PIT', '1')
    $missingRes = $http.SendAsync($missingReq).GetAwaiter().GetResult()
    if ([int]$missingRes.StatusCode -ne 400) { throw 'missing directory did not return 400' }

    # Descoberta Maven: pasta do próprio projeto e pasta contendo projetos.
    $mavenDir = Join-Path $work 'maven-sample'
    New-Item -ItemType Directory -Force $mavenDir | Out-Null
    Set-Content -Path (Join-Path $mavenDir 'pom.xml') -Encoding UTF8 -Value '<project><modelVersion>4.0.0</modelVersion><groupId>test</groupId><artifactId>maven-sample</artifactId><version>1</version><packaging>war</packaging></project>'
    $direct = Get-Pit "$base/api/projetos?dir=$([Uri]::EscapeDataString($mavenDir))" | ConvertFrom-Json
    if (@($direct).Count -ne 1 -or @(@($direct)[0].artefatos).Count -ne 1) { throw 'direct Maven directory not discovered' }
    $parent = Get-Pit "$base/api/projetos?dir=$([Uri]::EscapeDataString($work))" | ConvertFrom-Json
    if (@($parent | Where-Object nome -eq 'maven-sample').Count -ne 1) { throw 'Maven parent directory not discovered' }

    # Issues #22 e #23: dois repos em pastas distintas e repo offline sem perder a seleção.
    $other = Join-Path $tmp 'other-workspace\repo-two'
    New-Item -ItemType Directory -Force $other | Out-Null
    Set-Content -Path (Join-Path $other 'pom.xml') -Encoding UTF8 -Value '<project><modelVersion>4.0.0</modelVersion><groupId>test</groupId><artifactId>repo-two</artifactId><version>1</version><packaging>war</packaging></project>'
    $offline = Join-Path $tmp 'other-workspace\offline'
    # A lista externa vem da configuração salva, não de parâmetros HTTP arbitrários.
    $configMulti = Get-Content $cfgPath -Raw | ConvertFrom-Json
    $configMulti.perfis | Add-Member -NotePropertyName 'multi' -NotePropertyValue ([ordered]@{
        tipo = 'tomcat'; projetos = @($other, $mavenDir, $offline)
    })
    $configMulti | ConvertTo-Json -Depth 12 | Set-Content $cfgPath -Encoding UTF8
    $urlMulti = "$base/api/projetos?dir=$([Uri]::EscapeDataString($mavenDir))&perfil=multi"
    $multi = Get-Pit $urlMulti | ConvertFrom-Json
    if (@($multi).Count -ne 3) { throw 'independent repositories were not merged/deduplicated' }
    if (@($multi | Where-Object { $_.repo -eq $other -and @($_.artefatos).Count -eq 1 }).Count -ne 1) { throw 'second independent Maven project missing' }
    if (@($multi | Where-Object { $_.repo -eq $offline -and $_.erro }).Count -ne 1) { throw 'offline selected repository not preserved' }
    $naoAutorizado = Join-Path $tmp 'pasta-nao-cadastrada'
    $urlInjetada = "$urlMulti&repos=$([Uri]::EscapeDataString($naoAutorizado))"
    $resultadoInjetado = Get-Pit $urlInjetada | ConvertFrom-Json
    if (@($resultadoInjetado).Count -ne 3) { throw 'untrusted repo query must be ignored' }


    # Cadastro guiado: Maven/navegação por pasta e npm, somente a partir da UI local.
    $inspectNoHeader = $http.GetAsync("$base/api/inspecionar?dir=$([Uri]::EscapeDataString($mavenDir))").GetAwaiter().GetResult()
    if ([int]$inspectNoHeader.StatusCode -ne 403) { throw 'inspection without X-PIT should return 403' }
    $inspectReq = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/inspecionar?dir=$([Uri]::EscapeDataString($mavenDir))")
    $inspectReq.Headers.Add('X-PIT', '1')
    $inspectRes = $http.SendAsync($inspectReq).GetAwaiter().GetResult()
    if ([int]$inspectRes.StatusCode -ne 200) { throw 'Maven inspection failed' }
    $inspect = $inspectRes.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ($inspect.tipo -ne 'tomcat' -or @($inspect.projetos).Count -ne 1) { throw 'Maven inspection got wrong project' }
    $npmDir = Join-Path $work 'npm-sample'
    New-Item -ItemType Directory -Force $npmDir | Out-Null
    Set-Content -Path (Join-Path $npmDir 'package.json') -Value '{"name":"npm-sample","scripts":{"dev":"node main.js"}}' -Encoding UTF8
    $npmReq = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/inspecionar?dir=$([Uri]::EscapeDataString($npmDir))")
    $npmReq.Headers.Add('X-PIT', '1')
    $npmRes = $http.SendAsync($npmReq).GetAwaiter().GetResult()
    if ([int]$npmRes.StatusCode -ne 200) { throw 'npm inspection failed' }
    $npm = $npmRes.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ($npm.tipo -ne 'npm' -or $npm.script -ne 'dev') { throw 'npm inspection got wrong script' }

    $scriptsNoHeader = $http.GetAsync("$base/api/scripts?perfil=inexistente").GetAwaiter().GetResult()
    if ([int]$scriptsNoHeader.StatusCode -ne 403) { throw "GET /api/scripts without X-PIT returned $([int]$scriptsNoHeader.StatusCode), expected 403" }

    $scriptsInvalid = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, "$base/api/scripts?perfil=..")
    $scriptsInvalid.Headers.Add('X-PIT', '1')
    $scriptsInvalidResponse = $http.SendAsync($scriptsInvalid).GetAwaiter().GetResult()
    if ([int]$scriptsInvalidResponse.StatusCode -ne 400) { throw "GET /api/scripts with unsafe profile returned $([int]$scriptsInvalidResponse.StatusCode), expected 400" }

    $unsafe = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Put, "$base/api/cfg")
    $unsafe.Headers.Add('X-PIT', '1')
    $unsafe.Content = [Net.Http.StringContent]::new('{"perfis":{"..":{}}}', [Text.Encoding]::UTF8, 'application/json')
    $unsafeResponse = $http.SendAsync($unsafe).GetAwaiter().GetResult()
    if ([int]$unsafeResponse.StatusCode -ne 400) { throw "unsafe profile name returned $([int]$unsafeResponse.StatusCode), expected 400" }
    $cfgAfterUnsafe = Get-Content $cfgPath -Raw | ConvertFrom-Json
    if ($cfgAfterUnsafe.perfis.PSObject.Properties.Name -contains '..') { throw 'unsafe profile name was persisted' }

    # Não existe endpoint de execução arbitrária: só ações sobre comandos já persistidos em perfis.
    $arbitrary = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$base/api/p/longrun/exec")
    $arbitrary.Headers.Add('X-PIT', '1')
    $arbitrary.Content = [Net.Http.StringContent]::new('{"comando":"echo nao"}', [Text.Encoding]::UTF8, 'application/json')
    $arbitraryResponse = $http.SendAsync($arbitrary).GetAwaiter().GetResult()
    if ([int]$arbitraryResponse.StatusCode -ne 404) { throw "arbitrary command endpoint returned $([int]$arbitraryResponse.StatusCode), expected 404" }

    $invalidCommand = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Put, "$base/api/cfg")
    $invalidCommand.Headers.Add('X-PIT', '1')
    $invalidCommand.Content = [Net.Http.StringContent]::new('{"perfis":{"bad":{"tipo":"comando","comando":"   "}}}', [Text.Encoding]::UTF8, 'application/json')
    $invalidCommandResponse = $http.SendAsync($invalidCommand).GetAwaiter().GetResult()
    if ([int]$invalidCommandResponse.StatusCode -ne 400) { throw "invalid command profile returned $([int]$invalidCommandResponse.StatusCode), expected 400" }
    $cfgAfterInvalidCommand = Get-Content $cfgPath -Raw | ConvertFrom-Json
    if ($cfgAfterInvalidCommand.perfis.PSObject.Properties.Name -contains 'bad') { throw 'invalid command profile was persisted' }

    $exit = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$base/api/sair?rapido=1")
    $exit.Headers.Add('X-PIT', '1')
    $exit.Content = [Net.Http.StringContent]::new('')
    $exitResponse = $http.SendAsync($exit).GetAwaiter().GetResult()
    if ([int]$exitResponse.StatusCode -ne 200) { throw "POST /api/sair returned $([int]$exitResponse.StatusCode)" }

    if (-not $proc.WaitForExit(10000)) { throw 'pit ui did not exit after /api/sair' }
    if ($proc.ExitCode -ne 0) { throw "pit ui exited with code $($proc.ExitCode)" }

    Write-Host 'SMOKE OK: CLI, perfil Comando, fail-fast/env/fallback, restart/stop, API protections and clean shutdown.' -ForegroundColor Green
}
finally {
    if ($http) { $http.Dispose() }
    if ($proc -and -not $proc.HasExited) {
        try {
            try { $proc.Kill($true) } catch { $proc.Kill() }
            $proc.WaitForExit(3000) | Out-Null
        } catch { }
    }
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    $env:PIT_RAIZ = $oldRoot
    $env:PIT_SEM_AUTOSTART = $oldAuto
    $env:RUNNER_ABRIR_NAVEGADOR = $oldBrowser
}
