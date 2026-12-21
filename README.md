# Obsidian Telemetry Deck

Painel no celular e no relógio com telemetria do PC, tokens do Claude Code e controle das ventoinhas e da música que toca no PC.
O PC fala com o celular pelo cabo USB-C, e o celular repassa ao relógio por Bluetooth. Um segundo PC, como o de casa, pode ser visto de qualquer lugar pelo Tailscale.

<img src="preview.png" width="560" alt="Painel no celular">

<img src="preview-watch.png" width="258" alt="Painel no relógio"> <img src="preview-watch-music.png" width="258" alt="Relógio com música tocando">

## O que ele faz

- **PC:** uso de CPU, GPU e RAM, temperaturas, clock e VRAM, uma vez por segundo.
- **Claude Code:** tokens e custo estimado de hoje e dos últimos 7 dias.
- **Música:** capa, faixa, anterior, pausar, próxima e volume no celular; os mesmos botões e mudo no relógio.
- **Ventoinhas:** rotação e controle manual de 20% a 100%, nos PCs que permitem.
- **De longe:** o painel do PC de casa pela internet, só para leitura.

Requer Windows 10 (1809) ou 11 e um celular com Android 7 ou mais novo. O relógio é opcional, com Wear OS 3 ou mais novo.

## Instalar

Com o Claude Code, clone o repositório, abra a pasta nele e peça "instale". O passo a passo está em [CLAUDE.md](CLAUDE.md). A história do projeto, as decisões e o que falta estão em [CONTEXTO.md](CONTEXTO.md).

```
TelemetryServer/     servidor Windows (.NET 10), ws://127.0.0.1:5000/ws
TelemetryApp/        app do celular (.NET MAUI 10)
TelemetryWatch/      app do relógio Wear OS (.NET 10 para Android)
start-usb.ps1        túnel adb + servidor elevado
install-service.ps1  servidor como serviço do Windows, para ver o PC de longe
install-watch.ps1    instala o app no relógio
apk/                 os dois apps já compilados
```

### Preparação manual (uma vez)

```powershell
winget install Microsoft.DotNet.SDK.10
winget install Google.PlatformTools
winget install namazso.PawnIO
```

1. **PawnIO** é opcional: o driver usado pela LibreHardwareMonitor. Sem ele não há temperatura/clock de CPU nem ventoinhas da placa-mãe, e a biblioteca não acusa erro.
2. **Celular**: ative *Opções do desenvolvedor > Depuração USB* e aceite a chave do PC na primeira conexão.
3. **App do celular**, com ele no cabo: `adb install -r apk\telemetry-deck-phone.apk`
4. Mantenha o projeto em uma pasta de caminho curto. O build falha perto de 260 caracteres.

### Atualizar

1. Feche a janela do `TelemetryServer` e a do `start-usb.ps1`. Com o servidor antigo aberto, o script continua usando ele.
2. Rode `git pull` e instale o app do celular de novo: `adb install -r apk\telemetry-deck-phone.apk`
3. Atualize também o relógio, com `.\install-watch.ps1`.
4. Rode `.\start-usb.ps1`. Nos PCs que usam o serviço, rode `.\install-service.ps1`.

## Uso

```powershell
.\start-usb.ps1
```

Se o adb estiver fora do PATH e das pastas padrão, informe `-AdbPath C:\caminho\adb.exe`.

Deixe a janela do script aberta. O Android descarta o `adb reverse` quando o cabo sai, e o script refaz o túnel quando ele volta.

Para sair, feche a janela do servidor ou use Ctrl+C nela: as ventoinhas voltam ao automático. Encerrar pelo Gerenciador de Tarefas pula essa etapa e a velocidade manual fica valendo.

## Ver o PC de casa de qualquer lugar

No PC de casa, instale o serviço e o [Tailscale](https://tailscale.com/download), e publique o painel só para os aparelhos da sua conta:

```powershell
.\install-service.ps1
tailscale up
tailscale set --unattended=true
tailscale serve --bg 5000
```

No celular, instale o Tailscale com a mesma conta. No app, toque em `USB-C`, no canto superior esquerdo, e digite o endereço que o último comando mostrou. A partir daí, cada toque alterna entre `USB-C` e `CASA`, e o relógio acompanha.

- De longe é só leitura. O servidor recusa qualquer comando que não venha do cabo. A música não aparece, porque um serviço do Windows não a enxerga.
- Com o app fora da tela e o relógio sem o painel aberto, a conexão com `CASA` pausa para não gastar internet móvel.
- Não abra a porta 5000 no roteador nem use `tailscale funnel`: o servidor não tem senha.
- O certificado HTTPS deixa o nome do PC e da rede em um registro público. Se o nome do PC for pessoal, renomeie a máquina no painel do Tailscale antes do `serve`.
- O PC precisa estar ligado e sem suspender. O Android só aceita uma VPN por vez.

Para remover: `.\install-service.ps1 -Uninstall` e `tailscale serve reset`.

## Relógio

```powershell
.\install-watch.ps1
```

O script mostra o que ligar no relógio e pede o endereço e o código que aparecem nele. Se o PC não alcançar o Wi-Fi do relógio, a instalação passa pelo celular no cabo. Deixe a tela do relógio acesa durante a instalação: no Bluetooth, ele costuma desligar o Wi-Fi quando ela apaga.

- O app do celular precisa estar aberto; pode ficar em segundo plano ou com a tela apagada. Tirá-lo da lista de recentes encerra o repasse.
- O celular só transmite enquanto o painel está visível no relógio. Com dados chegando, a tela do relógio fica acesa e gasta mais bateria.
- Aviso no topo: `SEM CELULAR` (fora do alcance do Bluetooth), `ABRA NO CELULAR` (app fechado nele) ou `SEM PC` (cabo solto ou servidor parado).

## O que cada número significa

| Campo | Origem |
|---|---|
| CLAUDE ATIVO | Houve uso do Claude Code dentro da janela atual de 5 h. |
| HOJE / SEMANA | Tokens e custo de todas as sessões, desde a meia-noite e nos últimos 7 dias. Inclui leitura de cache, por isso os totais são altos. A barra compara o custo com o maior dia e a maior semana dos últimos 30 dias; não é o limite do plano, que não está nos logs. O custo é uma estimativa pelas tarifas de `appsettings.json`. |
| FPS | FPS do jogo em placas AMD (dado do driver); nas demais, a taxa de atualização do monitor. `--` quando o servidor roda como serviço, que não enxerga o monitor. |
| `--` | Sensor inexistente no PC (`null` no JSON) |

O JSON do servidor traz também a sessão atual do Claude (contexto usado, limite, custo e tempo até renovar), que os apps não mostram.

## Música

Quando há algo tocando ou pausado no PC, o canto inferior esquerdo do celular mostra a capa, a faixa, anterior, pausar, próxima e o volume geral do Windows. Sem mídia, as ventoinhas ocupam a largura toda.

No relógio, o player abre sozinho quando a música começa: anterior, pausar, próxima e mudo. `FANS`, embaixo, volta ao painel com os controles das ventoinhas, e a nota musical ao lado de `AUTO` reabre o player. Depois de 5 minutos em pausa, o painel normal volta.

- Funciona com os programas que aparecem nos controles de mídia do Windows. Um botão apagado indica que o programa não aceita aquele comando.
- Com vários abertos, vale o que o Windows considera atual; se ele estiver pausado e outro tocando, vale o que toca.
- O volume some se o PC estiver sem saída de som.
- Só pelo cabo, com o servidor aberto pelo `start-usb.ps1`. Com o serviço instalado, a música não aparece.

## Ventoinhas

- A faixa é de 20% a 100%, aplicada no servidor. Se a placa de vídeo tiver mínimo maior, ele prevalece.
- O valor manual continua valendo se o celular desconectar, até `AUTO` ou o fechamento do servidor.
- Se a ventoinha da CPU aparecer como "sem sensor", veja no log do servidor os nomes encontrados e preencha `Hardware:CpuFanName` e `Hardware:CpuFanControlName`. O servidor não adivinha, para não controlar a ventoinha errada.
- Muitos PCs de marca (Dell, HP, Lenovo) e notebooks não expõem as ventoinhas à biblioteca.

## Compilar os apps

Só é preciso para mudar o código. Requer o workload `maui-android`, o Android SDK (platform-tools, platform 36, build-tools 36) e um JDK 17 a 21. No Visual Studio Installer, é a carga *Desenvolvimento de interface do usuário de aplicativo multiplataforma .NET*.

```powershell
dotnet build TelemetryApp -c Release -f net10.0-android
dotnet build TelemetryWatch -c Release -f net10.0-android
copy TelemetryApp\bin\Release\net10.0-android\com.obsidian.telemetrydeck-Signed.apk apk\telemetry-deck-phone.apk
copy TelemetryWatch\bin\Release\net10.0-android\com.obsidian.telemetrydeck-Signed.apk apk\telemetry-deck-watch.apk
```

O Wear OS só liga os dois apps se tiverem o mesmo id e a mesma assinatura. Cada PC assina com a própria chave de depuração, então compile e reinstale sempre os dois juntos. Para trocar um app assinado em outro PC, desinstale o antigo antes.
