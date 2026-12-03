param(
    [string]$Dist
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($Dist)) { $Dist = Join-Path $repo 'dist' }
$Dist = [IO.Path]::GetFullPath($Dist)

# Os .exe do Setup e do Updater são aplicativos de janela (WinExe): o PowerShell não espera por eles com "&"
# e deixaria $LASTEXITCODE desatualizado. Start-Process + WaitForExit garante que o smoke leia o código de saída real.
function Invoke-Exe([string]$exe, [string[]]$arguments, [int]$TimeoutMs = 180000) {
    $argLine = ($arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
    $p = Start-Process -FilePath $exe -ArgumentList $argLine -PassThru
    # Com timeout: uma falha do Setup/Updater abre MessageBox e, sem isso, o smoke ficaria pendurado.
    if (-not $p.WaitForExit($TimeoutMs)) {
        & taskkill.exe /PID $p.Id /T /F 2>&1 | Out-Null  # Windows PowerShell 5.1 não tem Process.Kill($true)
        # O .exe de arquivo único pode ter reiniciado a si mesmo: encerra também outras instâncias desse mesmo arquivo.
        Start-Sleep -Milliseconds 500
        Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($exe)) -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $exe } | ForEach-Object { & taskkill.exe /PID $_.Id /T /F 2>&1 | Out-Null }
        throw "$(Split-Path $exe -Leaf) $($arguments -join ' ') did not finish within $([int]($TimeoutMs / 1000))s (probably an error dialog); process killed"
    }
    $p.WaitForExit()
    $global:LASTEXITCODE = $p.ExitCode
}

$version = ([xml](Get-Content (Join-Path $repo 'src\Directory.Build.props'))).Project.PropertyGroup.Version
$versions = Get-Content (Join-Path $repo 'third-party\VERSIONS.json') -Raw | ConvertFrom-Json
$tar = if ($IsWindows -or $env:OS -eq 'Windows_NT') { Join-Path $env:SystemRoot 'System32\tar.exe' } else { 'tar' }
if (-not (Get-Command $tar -ErrorAction SilentlyContinue)) { throw "tar not found: $tar" }

$windowsArchive = Join-Path $Dist "pitstop-$version-win-x64.zip"
$linuxArchive = Join-Path $Dist "pitstop-$version-linux-x64.tar.xz"
$obsoleteWindowsTar = Join-Path $Dist "pitstop-$version-win-x64.tar.xz"
$installers = @{
    'win-x64' = Join-Path $Dist "pitstop-$version-setup-win-x64.exe"
    'linux-x64' = Join-Path $Dist "pitstop-$version-linux-x64.run"
}
$releaseFiles = @($windowsArchive, $linuxArchive) + @($installers.Values)
if (Test-Path $obsoleteWindowsTar) { throw "obsolete Windows portable archive still present: $obsoleteWindowsTar" }
foreach ($a in $releaseFiles) { if (-not (Test-Path $a)) { throw "release file not found: $a" } }

$sumFile = Join-Path $Dist 'SHA256SUMS.txt'
if (-not (Test-Path $sumFile)) { throw 'SHA256SUMS.txt not found' }
$expectedHash = @{}
foreach ($line in Get-Content $sumFile) {
    if ($line -match '^([0-9a-fA-F]{64})\s+(.+)$') { $expectedHash[$matches[2]] = $matches[1].ToLowerInvariant() }
}
foreach ($a in $releaseFiles) {
    $name = Split-Path $a -Leaf
    $actual = (Get-FileHash $a -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expectedHash[$name] -ne $actual) { throw "SHA-256 mismatch: $name" }
}

# Layout do pacote: definição única em scripts\release\pacote-layout.json (a mesma do empacotar.ps1 e do Pitstop.Install.Core).
$layout = Get-Content (Join-Path $repo 'scripts\release\pacote-layout.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$required = @($layout.obrigatorios)
$requiredWindows = @($layout.windows.obrigatorios)
$requiredLinux = @($layout.linux.obrigatorios)
$forbidden = @($layout.proibidos)

# Toda biblioteca de runtime precisa estar coberta pelos notices versionados do pacote.
# Se aparecer um pacote novo no .deps.json, o release deve parar até a licença ser revisada.
$coveredLibraryPatterns = @(
    '^Pitstop(?:\.Core)?/',
    '^runtimepack\.Microsoft\.(?:NETCore|AspNetCore)\.App\.Runtime\.',
    '^Avalonia(?:\.|/)',
    '^SkiaSharp(?:\.|/)',
    '^HarfBuzzSharp(?:\.|/)',
    '^MicroCom\.Runtime/',
    '^Tmds\.DBus\.Protocol/'
)
function Assert-LibrariesCovered([string[]]$libraries, [string]$rid) {
    foreach ($lib in $libraries) {
        $covered = $false
        foreach ($pattern in $coveredLibraryPatterns) {
            if ($lib -match $pattern) { $covered = $true; break }
        }
        if (-not $covered) { throw "$rid dependency has no reviewed notice mapping: $lib" }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$windowsRoot = "pitstop-$version-win-x64"
$zip = [System.IO.Compression.ZipFile]::OpenRead($windowsArchive)
try {
    $windowsEntries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/').TrimEnd('/') })
    foreach ($rel in ($required + $requiredWindows)) {
        if ($windowsEntries -notcontains "$windowsRoot/$rel") { throw "win-x64 package missing $rel" }
    }
    foreach ($pattern in $forbidden) {
        $bad = $windowsEntries | Where-Object { $_ -match $pattern }
        if ($bad) { throw "win-x64 package contains forbidden path: $($bad[0])" }
    }
}
finally {
    $zip.Dispose()
}

$linuxRoot = "pitstop-$version-linux-x64"
$raw = @(& $tar -tf $linuxArchive)
if ($LASTEXITCODE -ne 0) { throw 'tar list failed: linux-x64' }
$linuxEntries = @($raw | ForEach-Object { $_ -replace '^\./', '' })
foreach ($rel in ($required + $requiredLinux)) {
    if ($linuxEntries -notcontains "$linuxRoot/$rel") { throw "linux-x64 package missing $rel" }
}
foreach ($pattern in $forbidden) {
    $bad = $linuxEntries | Where-Object { $_ -match $pattern }
    if ($bad) { throw "linux-x64 package contains forbidden path: $($bad[0])" }
}

$linuxVerbose = @(& $tar -tvf $linuxArchive)
if ($LASTEXITCODE -ne 0) { throw 'tar verbose list failed for linux-x64' }
foreach ($rel in @($layout.linux.executaveis | Where-Object { $_ -ne 'app/createdump' })) {
    $line = $linuxVerbose | Where-Object { $_ -match ("/" + [regex]::Escape($rel) + '$') } | Select-Object -First 1
    if (-not $line) { throw "linux executable missing: $rel" }
    if ($line -notmatch '^-rwxr-xr-x') { throw "linux executable mode is not 0755: $rel ($line)" }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("pitstop-package-smoke-" + [Guid]::NewGuid().ToString('N'))
$oldRoot = $env:PIT_RAIZ
$oldAuto = $env:PIT_SEM_AUTOSTART
try {
    New-Item -ItemType Directory -Force $tmp | Out-Null
    Expand-Archive -Path $windowsArchive -DestinationPath $tmp -Force
    $pkg = Join-Path $tmp "pitstop-$version-win-x64"
    # .NET no Windows usa licenciamento misto. Falha fechado se surgir um binario com outra licenca.
    $dotnetLicenseInfo = Join-Path $pkg 'third-party\dotnet\LICENSE-INFORMATION-WINDOWS.md'
    $dotnetLibraryLicense = Join-Path $pkg 'third-party\dotnet\DOTNET-LIBRARY-LICENSE.html'
    $dotnetLibraryBinaries = @('coreclr.dll','Microsoft.DiaSymReader.Native.amd64.dll','PresentationNative_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll')
    $foundDotnetLibraryBinaries = @($dotnetLibraryBinaries | Where-Object { Test-Path (Join-Path $pkg ('app\' + $_)) })
    if ($foundDotnetLibraryBinaries.Count -gt 0) {
        if (-not (Test-Path $dotnetLicenseInfo) -or -not (Test-Path $dotnetLibraryLicense)) {
            throw "Windows package contains .NET Library License binaries but Microsoft license files are missing: $($foundDotnetLibraryBinaries -join ', ')"
        }
        $licenseInfoText = Get-Content $dotnetLicenseInfo -Raw
        $libraryLicenseText = Get-Content $dotnetLibraryLicense -Raw
        if ($licenseInfoText -notmatch 'coreclr\.dll' -or $licenseInfoText -notmatch 'Microsoft\.DiaSymReader\.Native') {
            throw 'Microsoft Windows .NET license mapping is incomplete or unexpected'
        }
        if ($libraryLicenseText -notmatch 'MICROSOFT SOFTWARE LICENSE TERMS' -or $libraryLicenseText -notmatch 'MICROSOFT \.NET LIBRARY') {
            throw 'Microsoft .NET Library License snapshot is missing expected terms'
        }
    }
    if (Test-Path (Join-Path $pkg 'app\D3DCompiler_47_cor3.dll')) {
        throw 'Windows package now contains D3DCompiler_47_cor3.dll (Windows SDK License). Add/review the Windows SDK license before release.'
    }

    $env:PIT_RAIZ = $pkg
    $env:PIT_SEM_AUTOSTART = '1'
    & (Join-Path $pkg 'app\pit.exe') status | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "packaged pit.exe status failed with exit code $LASTEXITCODE" }

    $updater = Join-Path $pkg 'app\updater\Pitstop.Updater.exe'
    Invoke-Exe $updater @('--smoke-blocker')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop integrated updater blocker smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $updater @('--smoke-update', '--package', $windowsArchive, '--sha256', $expectedHash[(Split-Path $windowsArchive -Leaf)])
    if ($LASTEXITCODE -ne 0) { throw "Pitstop integrated updater apply smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $updater @('--smoke-rollback', '--package', $windowsArchive, '--sha256', $expectedHash[(Split-Path $windowsArchive -Leaf)])
    if ($LASTEXITCODE -ne 0) { throw "Pitstop updater transactional rollback smoke failed with exit code $LASTEXITCODE" }

    Invoke-Exe $installers['win-x64'] @('--smoke')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup payload smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $installers['win-x64'] @('--smoke-install')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup install smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $installers['win-x64'] @('--smoke-root-path')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup root-path normalization smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $installers['win-x64'] @('--smoke-update')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup update/preservation smoke failed with exit code $LASTEXITCODE" }
    Invoke-Exe $installers['win-x64'] @('--smoke-update-blocker')
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup blocker detection smoke failed with exit code $LASTEXITCODE" }

    # Setup --update e Updater usam a mesma troca transacional (Pitstop.Install.Core): aplicados sobre
    # instalações idênticas têm de gerar árvores idênticas (inclusive docs\), preservando config\ e .env.
    function New-FakeInstall([string]$raiz) {
        New-Item -ItemType Directory -Force (Join-Path $raiz 'app'), (Join-Path $raiz 'docs'), (Join-Path $raiz 'config') | Out-Null
        Set-Content -Encoding ASCII (Join-Path $raiz 'app\Pitstop.exe') 'antigo'
        Set-Content -Encoding ASCII (Join-Path $raiz 'app\old.txt') 'old'
        Set-Content -Encoding ASCII (Join-Path $raiz 'docs\old-doc.md') 'old doc'
        Set-Content -Encoding ASCII (Join-Path $raiz 'config\perfis.json') '{"perfis":{}}'
        Set-Content -Encoding ASCII (Join-Path $raiz '.env') 'MANTER=1'
    }
    function Get-TreeHash([string]$raiz) {
        $base = (Resolve-Path -LiteralPath $raiz).Path.TrimEnd('\')
        @(Get-ChildItem -LiteralPath $raiz -Recurse -Force -File | Sort-Object FullName | ForEach-Object {
            $_.FullName.Substring($base.Length).ToLowerInvariant() + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        })
    }
    $destSetup = Join-Path $tmp 'equiv-setup\Pitstop'
    $destUpdater = Join-Path $tmp 'equiv-updater\Pitstop'
    New-FakeInstall $destSetup
    New-FakeInstall $destUpdater
    Invoke-Exe $installers['win-x64'] @('--update', '--destination', $destSetup)
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Setup --update failed with exit code $LASTEXITCODE" }
    Invoke-Exe $updater @('--package', $windowsArchive, '--sha256', $expectedHash[(Split-Path $windowsArchive -Leaf)], '--destination', $destUpdater)
    if ($LASTEXITCODE -ne 0) { throw "Pitstop Updater apply failed with exit code $LASTEXITCODE" }
    $treeSetup = Get-TreeHash $destSetup
    $treeUpdater = Get-TreeHash $destUpdater
    $diff = Compare-Object $treeSetup $treeUpdater
    if ($diff) { throw "Setup --update and Updater produced different installations: $(($diff | Select-Object -First 5 | ForEach-Object { $_.InputObject }) -join '; ')" }
    foreach ($rel in $requiredWindows + $required) {
        if (-not (Test-Path (Join-Path $destSetup ($rel -replace '/', '\')))) { throw "Setup --update installation missing $rel (docs must be updated too)" }
    }
    if (Test-Path (Join-Path $destSetup 'docs\old-doc.md')) { throw 'Setup --update left old docs file behind' }
    if (Test-Path (Join-Path $destSetup 'app\old.txt')) { throw 'Setup --update left old app file behind' }
    if ((Get-Content (Join-Path $destSetup '.env') -Raw).Trim() -ne 'MANTER=1' -or -not (Test-Path (Join-Path $destSetup 'config\perfis.json'))) { throw 'Setup --update did not preserve .env/config' }

    # Regressão: Windows PowerShell 5.1 falha em New-Item -Force na raiz de uma unidade já existente.
    # Usa SUBST para testar uma raiz real sem tocar em C:\ ou em outros discos do usuário/runner.
    $substRoot = Join-Path $tmp 'subst-root'
    New-Item -ItemType Directory -Force $substRoot | Out-Null
    $substDrive = $null
    foreach ($letter in @('P','Q','R','S','T','U','V','W','X','Y','Z')) {
        if (-not (Test-Path ($letter + ':\'))) { $substDrive = $letter + ':'; break }
    }
    if (-not $substDrive) { throw 'no free drive letter for root-path smoke' }
    try {
        & subst.exe $substDrive $substRoot
        if ($LASTEXITCODE -ne 0) { throw "subst failed for $substDrive" }
        $rootDest = $substDrive + '\'
        powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $pkg 'instalar.ps1') -Destino $rootDest -Silencioso -NaoAbrir -SemPath -SemMenu -SemRegistro
        if ($LASTEXITCODE -ne 0) { throw "instalar.ps1 root destination failed with exit code $LASTEXITCODE" }
        if (-not (Test-Path (Join-Path $rootDest 'Pitstop\app\Pitstop.exe'))) { throw 'root destination smoke did not install Pitstop\app\Pitstop.exe' }
        # Regressão: destino que já contém uma instalação (app\Pitstop.exe) é atualizado no lugar, sem subpasta Pitstop aninhada.
        $existente = Join-Path $tmp 'PitstopApp-existente'
        New-Item -ItemType Directory -Force (Join-Path $existente 'app') | Out-Null
        Set-Content -Encoding ASCII (Join-Path $existente 'app\Pitstop.exe') 'antigo'
        Set-Content -Encoding ASCII (Join-Path $existente 'app\old.txt') 'old'
        powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $pkg 'instalar.ps1') -Destino $existente -Silencioso -NaoAbrir -SemPath -SemMenu -SemRegistro
        if ($LASTEXITCODE -ne 0) { throw "instalar.ps1 existing destination failed with exit code $LASTEXITCODE" }
        if ((Get-Item (Join-Path $existente 'app\Pitstop.exe')).Length -le 100) { throw 'existing install was not updated in place' }
        if (Test-Path (Join-Path $existente 'app\old.txt')) { throw 'existing install left old app file' }
        if (Test-Path (Join-Path $existente 'Pitstop')) { throw 'existing install was nested into a Pitstop subfolder' }
        if (-not (Test-Path (Join-Path $rootDest 'Pitstop\THIRD-PARTY-NOTICES.md'))) { throw 'Windows install omitted root third-party notices' }
        if (-not (Test-Path (Join-Path $rootDest 'Pitstop\third-party\VERSIONS.json'))) { throw 'Windows install omitted third-party directory' }
    }
    finally {
        & subst.exe $substDrive /D 2>$null
    }

    $deps = Get-Content (Join-Path $pkg 'app\Pitstop.deps.json') -Raw | ConvertFrom-Json
    $libs = @($deps.libraries.PSObject.Properties.Name)
    Assert-LibrariesCovered $libs 'win-x64'
    $expectedLibs = @(
        "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/$($versions.dotnet)",
        "runtimepack.Microsoft.AspNetCore.App.Runtime.win-x64/$($versions.aspnetcore)",
        "Avalonia/$($versions.avalonia)",
        "Avalonia.Angle.Windows.Natives/$($versions.avaloniaAngleWindowsNatives)",
        "SkiaSharp/$($versions.skiasharp)",
        "SkiaSharp.NativeAssets.Win32/$($versions.skiasharp)",
        "HarfBuzzSharp/$($versions.harfbuzzsharp)",
        "HarfBuzzSharp.NativeAssets.Win32/$($versions.harfbuzzsharp)",
        "MicroCom.Runtime/$($versions.microcomRuntime)",
        "Tmds.DBus.Protocol/$($versions.tmdsDbusProtocol)"
    )
    foreach ($lib in $expectedLibs) {
        if ($libs -notcontains $lib) { throw "third-party version mismatch or dependency missing: $lib" }
    }

    $linuxRoot = "pitstop-$version-linux-x64"
    $linuxDepsText = (@(& $tar -xOf $linuxArchive "./$linuxRoot/app/Pitstop.deps.json") -join [Environment]::NewLine)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($linuxDepsText)) { throw 'could not read Linux Pitstop.deps.json' }
    $linuxDeps = $linuxDepsText | ConvertFrom-Json
    $linuxLibs = @($linuxDeps.libraries.PSObject.Properties.Name)
    Assert-LibrariesCovered $linuxLibs 'linux-x64'
    foreach ($lib in @(
        "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/$($versions.dotnet)",
        "runtimepack.Microsoft.AspNetCore.App.Runtime.linux-x64/$($versions.aspnetcore)",
        "SkiaSharp.NativeAssets.Linux/$($versions.skiasharp)",
        "HarfBuzzSharp.NativeAssets.Linux/$($versions.harfbuzzsharp)"
    )) {
        if ($linuxLibs -notcontains $lib) { throw "Linux third-party version mismatch or dependency missing: $lib" }
    }

    Write-Host 'PACKAGE SMOKE OK: hashes, privacy, licenses/notices, Linux modes, dependencies, Windows CLI, integrated updater, Setup EXE, isolated install, Setup --update/Updater equivalence and drive-root regression.' -ForegroundColor Green
}
finally {
    $env:PIT_RAIZ = $oldRoot
    $env:PIT_SEM_AUTOSTART = $oldAuto
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
