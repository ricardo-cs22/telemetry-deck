<#
.SYNOPSIS
    Instala o TelemetryServer como serviço do Windows, para ele iniciar com o PC, sem janela e sem cabo.
.DESCRIPTION
    Compila o servidor, copia para "Arquivos de Programas" e registra o serviço TelemetryDeck. Pede elevação pelo UAC.
    Rode de novo para atualizar, inclusive depois de mudar o appsettings.json.
.PARAMETER Uninstall
    Remove o serviço e a cópia instalada.
.PARAMETER UserProfile
    Pasta do usuário que usa o Claude Code. O padrão é a de quem roda o script.
.PARAMETER Elevated
    Uso interno: a parte que roda como Administrador.
#>
param(
    [switch]$Uninstall,
    [string]$UserProfile = $env:USERPROFILE,
    [switch]$Elevated
)

$ErrorActionPreference = 'Stop'
$name = 'TelemetryDeck'
$port = 5000
$stage = Join-Path $PSScriptRoot 'TelemetryServer\bin\service'
$result = Join-Path $PSScriptRoot 'TelemetryServer\bin\service-install.log'

# O serviço roda com privilégio total: a cópia dele fica onde só administradores podem gravar.
$target = Join-Path $env:ProgramFiles 'TelemetryDeck'

function Install-Deck {
    $service = Get-Service $name -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') {
        Stop-Service $name
        Get-Process TelemetryServer -ErrorAction SilentlyContinue | Wait-Process -Timeout 30
    }

    if ($Uninstall) {
        if ($service) {
            sc.exe delete $name | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "O Windows não removeu o serviço (erro $LASTEXITCODE)." }
        }
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        return
    }

    New-Item $target -ItemType Directory -Force | Out-Null
    Copy-Item (Join-Path $stage '*') $target -Recurse -Force

    $command = '"{0}" --UserProfile "{1}"' -f (Join-Path $target 'TelemetryServer.exe'), $UserProfile.TrimEnd('\')
    if ($service) {
        $change = Get-CimInstance Win32_Service -Filter "Name='$name'" | Invoke-CimMethod -MethodName Change -Arguments @{ PathName = $command }
        if ($change.ReturnValue -ne 0) { throw "O Windows não atualizou o serviço (erro $($change.ReturnValue))." }
    }
    else {
        New-Service $name -BinaryPathName $command -DisplayName 'Telemetry Deck' -StartupType Automatic `
            -Description 'Telemetria do PC para o painel no celular e no relógio.' | Out-Null
    }

    # Se cair, o Windows sobe de novo depois de 5, 30 e 60 segundos.
    sc.exe failure $name reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
    Start-Service $name
}

if ($Elevated) {
    # A janela elevada some ao terminar; quem mostra o resultado é o script que a abriu.
    try { Install-Deck; $text = 'OK' }
    catch { $text = "$_" }
    Set-Content $result $text -Encoding UTF8
    return
}

function Test-ServerPort {
    $client = New-Object System.Net.Sockets.TcpClient
    try { return $client.ConnectAsync('127.0.0.1', $port).Wait(500) }
    catch { return $false }
    finally { $client.Dispose() }
}

if (-not $Uninstall) {
    $running = Get-Service $name -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running'
    if (-not $running -and (Test-ServerPort)) {
        throw "A porta $port já está em uso. Se for a janela do TelemetryServer, feche-a e rode de novo."
    }

    Write-Host 'Compilando o TelemetryServer...'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    dotnet publish (Join-Path $PSScriptRoot 'TelemetryServer') -c Release -o $stage --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o TelemetryServer.' }
}

New-Item (Split-Path $result) -ItemType Directory -Force | Out-Null
Set-Content $result 'A parte elevada não terminou.' -Encoding UTF8
$arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Elevated -UserProfile `"$($UserProfile.TrimEnd('\'))`""
if ($Uninstall) { $arguments += ' -Uninstall' }
Write-Host 'Aprove a janela do UAC para continuar.'
Start-Process powershell -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList $arguments

$text = (Get-Content $result -Raw -Encoding UTF8).Trim()
Remove-Item $result
if ($text -ne 'OK') { throw $text }

if ($Uninstall) {
    Write-Host 'Serviço removido.' -ForegroundColor Green
    return
}

$deadline = (Get-Date).AddSeconds(30)
while (-not (Test-ServerPort)) {
    if ((Get-Date) -gt $deadline) { throw "O serviço subiu, mas não abriu a porta $port. Veja o Visualizador de Eventos, em Aplicativo." }
    Start-Sleep -Milliseconds 500
}
Write-Host "Pronto: o serviço $name está rodando e inicia com o Windows." -ForegroundColor Green
