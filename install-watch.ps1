<#
.SYNOPSIS
    Instala o Telemetry Deck no relógio por depuração sem fio.
.DESCRIPTION
    Se o PC não alcança a rede do relógio, a conexão passa pelo celular ligado no cabo USB,
    que só precisa estar no mesmo Wi-Fi do relógio.
    Sem -ConnectAddress o script pergunta tudo; com ele, roda até o fim sem perguntas.
.PARAMETER AdbPath
    Caminho do adb.exe, se ele não estiver no PATH.
.PARAMETER Apk
    APK do relógio. O padrão é o que acompanha o repositório.
.PARAMETER ConnectAddress
    IP:porta da tela "Depuração sem fio" do relógio.
.PARAMETER PairAddress
    IP:porta da tela "Parear novo dispositivo". Só na primeira vez neste PC.
.PARAMETER PairCode
    Código de 6 dígitos da mesma tela.
.EXAMPLE
    .\install-watch.ps1 -PairAddress 192.168.0.10:37123 -PairCode 123456 -ConnectAddress 192.168.0.10:41555
#>
param(
    [string]$AdbPath = 'adb',
    [string]$Apk = (Join-Path $PSScriptRoot 'apk\telemetry-deck-watch.apk'),
    [string]$ConnectAddress,
    [string]$PairAddress,
    [string]$PairCode
)

$ErrorActionPreference = 'Stop'
if (-not (Get-Command $AdbPath -ErrorAction SilentlyContinue)) { throw 'adb não encontrado. Informe -AdbPath C:\caminho\adb.exe' }
if (-not (Test-Path $Apk)) { throw "APK não encontrado: $Apk" }
$AdbPath = (Get-Command $AdbPath).Source

function Invoke-Adb {
    # O adb escreve avisos normais em stderr; com 'Stop', o PowerShell 5.1 os trataria como erro fatal.
    $ErrorActionPreference = 'Continue'
    & $AdbPath @args 2>&1 | ForEach-Object { "$_" }
}

function ConvertTo-Address([string]$Text) {
    if ($Text.Trim() -match '^(\d{1,3}(?:\.\d{1,3}){3}):(\d{1,5})$') { return @{ Ip = $Matches[1]; Port = [int]$Matches[2] } }
}

function Read-Address([string]$Prompt) {
    while ($true) {
        $address = ConvertTo-Address (Read-Host $Prompt)
        if ($address) { return $address }
        Write-Host 'Digite no formato 192.168.0.10:37123, como aparece no relógio.' -ForegroundColor Yellow
    }
}

function Test-Direct($Address) {
    $client = New-Object System.Net.Sockets.TcpClient
    try { return $client.ConnectAsync($Address.Ip, $Address.Port).Wait(2000) }
    catch { return $false }
    finally { $client.Dispose() }
}

function Find-Phone {
    Invoke-Adb devices | Select-String '^(\S+)\s+device\s*$' |
        ForEach-Object { $_.Matches[0].Groups[1].Value } |
        Where-Object { $_ -notmatch ':' -and $_ -notmatch '^adb-' } |
        Select-Object -First 1
}

# O PC fala com o celular pelo cabo (adb forward) e o netcat do Android leva dali até o relógio.
# Ligar direto na entrada e saída do "adb shell" não serve: no Windows ele altera dados binários.
$phone = $null
$bridges = @()
function Get-Route($Address) {
    if (Test-Direct $Address) { return "$($Address.Ip):$($Address.Port)" }

    if (-not $script:phone) { $script:phone = Find-Phone }
    if (-not $script:phone) { throw 'O PC não alcança o relógio e não há celular no cabo USB para servir de ponte.' }
    Write-Host 'O PC não alcança o relógio direto; passando pelo celular.' -ForegroundColor Yellow

    $relayPort = 5201 + $script:bridges.Count
    $relay = "nc -s 127.0.0.1 -p $relayPort -L nc $($Address.Ip) $($Address.Port)"
    $process = Start-Process $AdbPath -ArgumentList "-s $script:phone shell -T `"$relay`"" -WindowStyle Hidden -PassThru
    $local = (Invoke-Adb -s $script:phone forward tcp:0 "tcp:$relayPort") -join ''
    $script:bridges += @{ Process = $process; Local = $local; Relay = $relay }
    Start-Sleep -Seconds 1
    return "127.0.0.1:$local"
}

function Close-Bridges {
    foreach ($bridge in $script:bridges) {
        Invoke-Adb -s $script:phone forward --remove "tcp:$($bridge.Local)" | Out-Null
        Invoke-Adb -s $script:phone shell "pkill -f '^$($bridge.Relay)'" | Out-Null
        if (-not $bridge.Process.HasExited) { $bridge.Process.Kill() }
    }
    $script:bridges = @()
}

$interactive = -not $ConnectAddress
$pairing = $null
if (-not $interactive) {
    $connection = ConvertTo-Address $ConnectAddress
    if (-not $connection) { throw "-ConnectAddress deve ser IP:porta: $ConnectAddress" }
    if ([bool]$PairAddress -ne [bool]$PairCode) { throw 'Informe -PairAddress e -PairCode juntos.' }
    if ($PairAddress) {
        $pairing = ConvertTo-Address $PairAddress
        if (-not $pairing) { throw "-PairAddress deve ser IP:porta: $PairAddress" }
    }
}

$target = $null
try {
    if ($interactive) {
        Write-Host @'

No relógio, com o Wi-Fi ligado na mesma rede do celular:
  1. Configurações > Sobre o relógio > Informações do software > toque 5 vezes em "Versão do software".
  2. Configurações > Opções do desenvolvedor > ligue "Depuração ADB" e "Depuração sem fio".
  3. Em "Depuração sem fio", toque em "Parear novo dispositivo" e deixe essa tela aberta.

'@
        if ((Read-Host 'Este PC já foi pareado com o relógio antes? (s/N)') -notmatch '^[sS]') {
            $pairing = Read-Address 'Endereço da tela de pareamento (IP:porta)'
            $PairCode = Read-Host 'Código de 6 dígitos'
        }
    }

    if ($pairing) {
        $result = (Invoke-Adb pair (Get-Route $pairing) $PairCode.Trim()) -join "`n"
        if ($result -notmatch 'Successfully paired') { throw "O pareamento falhou: $result" }
        Write-Host 'Pareado.' -ForegroundColor Green
    }

    if ($interactive) {
        Write-Host 'Volte uma tela no relógio. O endereço de "Depuração sem fio" tem outra porta.'
        $connection = Read-Address 'Endereço da tela "Depuração sem fio" (IP:porta)'
    }
    $target = Get-Route $connection
    $result = (Invoke-Adb connect $target) -join "`n"
    if ($result -notmatch 'connected to') { throw "Não conectou ao relógio: $result" }

    $model = (Invoke-Adb -s $target shell getprop ro.product.model) -join ''
    if (((Invoke-Adb -s $target shell getprop ro.build.characteristics) -join '') -notmatch 'watch') { throw "$model não é um relógio; nada foi instalado." }

    Write-Host "Instalando em $model..."
    $result = (Invoke-Adb -s $target install -r $Apk) -join "`n"
    if ($result -notmatch 'Success') { throw "A instalação falhou: $result" }

    Invoke-Adb -s $target shell monkey -p com.obsidian.telemetrydeck -c android.intent.category.LAUNCHER 1 | Out-Null
    Write-Host 'Pronto: o Telemetry Deck abriu no relógio. Deixe o app do celular aberto também.' -ForegroundColor Green
}
finally {
    if ($target) { Invoke-Adb disconnect $target | Out-Null }
    Close-Bridges
}
