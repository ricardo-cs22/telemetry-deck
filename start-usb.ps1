<#
.SYNOPSIS
    Abre o túnel USB (adb reverse) e inicia o TelemetryServer como Administrador.
.DESCRIPTION
    Deixe esta janela aberta: o Android descarta o túnel sempre que o cabo sai, e o script o refaz quando ele volta.
    Ctrl+C encerra só o túnel. Para encerrar o servidor, feche a janela dele; as ventoinhas voltam ao automático.
.PARAMETER AdbPath
    Caminho do adb.exe, se ele não estiver no PATH nem em uma das pastas padrão do Android SDK.
#>
param([string]$AdbPath)

$ErrorActionPreference = 'Stop'
$port = 5000
$serverDir = Join-Path $PSScriptRoot 'TelemetryServer'
$serverExe = Join-Path $serverDir 'bin\Release\net10.0-windows\TelemetryServer.exe'

function Find-Adb {
    $onPath = Get-Command adb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($onPath) { return $onPath.Source }

    $sdkRoots = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk", "${env:ProgramFiles(x86)}\Android\android-sdk")
    foreach ($root in $sdkRoots | Where-Object { $_ }) {
        $candidate = Join-Path $root 'platform-tools\adb.exe'
        if (Test-Path $candidate) { return $candidate }
    }
}

function Test-ServerPort {
    $client = New-Object System.Net.Sockets.TcpClient
    try { return $client.ConnectAsync('127.0.0.1', $port).Wait(500) }
    catch { return $false }
    finally { $client.Dispose() }
}

function Invoke-Adb {
    # O adb escreve avisos normais em stderr; com 'Stop', o PowerShell 5.1 os trataria como erro fatal.
    $ErrorActionPreference = 'Continue'
    & $AdbPath @args 2>$null
}

if (-not $AdbPath) { $AdbPath = Find-Adb }
if (-not $AdbPath -or -not (Test-Path $AdbPath)) {
    throw 'adb não encontrado. Instale o Android SDK Platform-Tools ou informe -AdbPath C:\caminho\adb.exe'
}

if (Test-ServerPort) {
    Write-Host "Porta $port já em uso: assumindo que o TelemetryServer está rodando." -ForegroundColor Yellow
}
else {
    Write-Host 'Compilando o TelemetryServer...'
    dotnet build $serverDir -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o TelemetryServer.' }

    # Se a elevação usar outra conta, %USERPROFILE% apontaria para o perfil dela, sem os logs do Claude.
    Start-Process $serverExe -Verb RunAs -WindowStyle Minimized -ArgumentList "--UserProfile `"$env:USERPROFILE`""

    $deadline = (Get-Date).AddSeconds(20)
    while (-not (Test-ServerPort)) {
        if ((Get-Date) -gt $deadline) { throw "O TelemetryServer não abriu a porta $port. Veja a janela dele." }
        Start-Sleep -Milliseconds 500
    }
    Write-Host "TelemetryServer em execução na porta $port." -ForegroundColor Green
}

$lastStatus = ''
while ($true) {
    $devices = @(Invoke-Adb devices | Select-String '^(\S+)\s+(device|unauthorized|offline)\s*$')
    $ready = @($devices | Where-Object { $_.Matches[0].Groups[2].Value -eq 'device' } | ForEach-Object { $_.Matches[0].Groups[1].Value })

    $connected = @(foreach ($serial in $ready) {
        Invoke-Adb -s $serial reverse "tcp:$port" "tcp:$port" | Out-Null
        if ($LASTEXITCODE -eq 0) { $serial }
    })

    if ($connected.Count -gt 0) { $status = "Túnel USB ativo: $($connected -join ', ')"; $color = 'Green' }
    elseif ($ready.Count -gt 0) { $status = 'O adb recusou o túnel; tentando de novo...'; $color = 'Red' }
    elseif ($devices.Count -gt 0) { $status = 'Celular detectado, mas sem autorização: aceite a depuração USB na tela dele.'; $color = 'Yellow' }
    else { $status = 'Aguardando o celular no cabo USB...'; $color = 'Yellow' }

    if ($status -ne $lastStatus) {
        Write-Host "$(Get-Date -Format HH:mm:ss)  $status" -ForegroundColor $color
        $lastStatus = $status
    }
    Start-Sleep -Seconds 2
}
