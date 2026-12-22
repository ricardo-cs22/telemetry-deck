# Contexto do projeto

Registro do que foi feito, por que foi feito assim e o que falta. Serve para continuar o trabalho em outro PC ou em outra conversa com o Claude, sem depender do histórico da original.

- Para **instalar**, siga o [CLAUDE.md](CLAUDE.md).
- Para **usar e entender os números**, veja o [README.md](README.md).
- Estado descrito aqui: 21/12/2026, versão 1.3 dos apps.

## O que é

Um painel que mostra, em um celular Android deitado ao lado do PC e em um relógio Wear OS:

- CPU, GPU e RAM do PC com Windows;
- tokens, custo e janela de uso do Claude Code, lidos dos logs locais;
- velocidade das ventoinhas, com controle manual de 20% a 100%;
- a música que toca no PC, com controles nos dois e volume no celular.

## Como chegou aqui

1. **Servidor e app do celular.** Nasceu de uma especificação escrita e de uma imagem do painel desejado: servidor .NET com LibreHardwareMonitor, WebSocket na porta 5000, app .NET MAUI e túnel pelo cabo USB.
2. **Visual minimalista.** O painel do celular foi refeito a partir de uma foto de referência: fundo preto, três medidores no topo, bloco do Claude e ventoinhas embaixo.
3. **Relógio.** Surgiu o app Wear OS, alimentado pelo celular por Bluetooth, com os totais `HOJE` e `SEMANA`.
4. **GitHub.** O projeto ganhou os apps compilados em `apk/` e o `CLAUDE.md`, para o Claude instalar em outro PC.
5. **PC de casa.** A versão 1.1 passou a ver um segundo PC de qualquer lugar, pelo Tailscale, só para leitura.
6. **Música.** A versão 1.2 trouxe o controle de mídia, seguindo duas novas fotos de referência. No celular, `HOJE` e `SEMANA` entraram no lugar da sessão atual do Claude, que segue só no JSON. No relógio, o player toma a metade de baixo enquanto há música.
7. **Troca automática.** A versão 1.3 passa sozinha para o cabo quando ele responde e volta para casa quando ele sai. Os APKs passaram a ser assinados em outro PC, o que exigiu reinstalar os dois apps.

## Como funciona

```
TelemetryServer ──ws://127.0.0.1:5000/ws──┬── adb reverse (cabo USB) ───────────────► celular ──Bluetooth──► relógio
                                          └── tailscale serve (wss, rede privada) ──► celular ──Bluetooth──► relógio
```

- O servidor só escuta em `127.0.0.1` e envia um JSON por segundo a cada cliente.
- O celular fala com um PC por vez. `PcSource.cs` guarda a escolha e o endereço de casa.
- `LinkService.cs` é um serviço em primeiro plano no celular. Ele é dono da conexão e a repassa ao relógio, mesmo com a tela apagada.
- O relógio envia um aviso a cada 4 s enquanto o painel está visível. Sem esse aviso, o celular para de transmitir para ele.

| Arquivo | Papel |
|---|---|
| `TelemetryServer/Program.cs` | WebSocket, transmissão, regras de acesso e comandos |
| `TelemetryServer/HardwareService.cs` | Sensores e ventoinhas |
| `TelemetryServer/ClaudeLogService.cs` | Leitura incremental dos logs do Claude Code |
| `TelemetryServer/MediaService.cs` | Música: faixa, capa e comandos |
| `TelemetryServer/SystemVolume.cs` | Volume geral do Windows |
| `TelemetryServer/Models.cs` | Contrato JSON e opções |
| `TelemetryApp/TelemetryClient.cs` | Conexão com o PC, reconexão, troca de PC e pausa |
| `TelemetryApp/PcSource.cs` | PC do cabo ou PC de casa |
| `TelemetryApp/Platforms/Android/LinkService.cs` | Repasse ao relógio |
| `TelemetryApp/WatchProtocol.cs` | Mensagens entre celular e relógio |
| `TelemetryWatch/DeckView.cs` | Painel redondo, desenhado à mão em uma tela de 480 x 480 |
| `TelemetryWatch/PhoneLink.cs` | Conexão do relógio com o celular |
| `start-usb.ps1` | Servidor elevado e túnel USB |
| `install-service.ps1` | Servidor como serviço do Windows |
| `install-watch.ps1` | Instalação no relógio, com desvio pelo celular |

## Decisões e motivos

### Segurança

- **Sem senha, então sem exposição.** O servidor nunca escuta fora de `127.0.0.1`. De longe, quem controla o acesso é o Tailscale: só entram aparelhos da mesma conta.
- **De longe é só leitura.** O `tailscale serve` chega por `127.0.0.1`, igual ao cabo, mas acrescenta `X-Forwarded-For` e mantém o nome público em `Host`. O servidor usa os dois para marcar a conexão como remota, recusar comandos e enviar `remote: true`. Os apps apenas refletem essa marca.
- **Funnel e navegadores levam 403.** O Funnel publicaria o painel na internet aberta. O bloqueio de `Origin` e `Sec-Fetch-Site` impede que um site aberto no PC mexa nas ventoinhas ou descubra o que está tocando.
- **O serviço roda de `Arquivos de Programas`.** Ele tem privilégio total; se rodasse da pasta do projeto, qualquer programa poderia trocar o executável.
- **O PC de casa é sempre por `wss`.** Um certificado inválido derruba a conexão.

### Ventoinhas

- A faixa de 20% a 100% é aplicada no servidor, não só nos apps.
- O comando só sai ao soltar o controle, nunca durante o arraste.
- Ao encerrar, o servidor devolve as ventoinhas ao automático. Matar o processo pula essa etapa; por isso a regra de nunca usar `Stop-Process`.
- Se o nome da ventoinha da CPU não for reconhecido, o servidor não adivinha.

### Música

- **Controles de mídia do Windows** (`GlobalSystemMediaTransportControlsSessionManager`), e não a API de um programa: serve para qualquer player, sem login nem chave. É por isso que o servidor compila para `net10.0-windows10.0.17763.0`.
- **A capa fica fora do JSON**, em `/art/{id}`. O id vem do conteúdo, então o celular só baixa quando a imagem muda.
- **A capa é relida por 5 s** depois de trocar a faixa, porque vários programas publicam o título antes dela.
- **O volume é o geral do Windows**, não o do programa. Mexer nele religa o som.
- **O toque aparece na hora** no celular, que ignora o PC por 2 s para o botão não piscar.
- **Não existe no serviço do Windows**, que roda isolado dos programas do usuário.
- **No relógio, o player abre quando a música começa** e sai 5 minutos depois da pausa, para uma aba esquecida em pausa não esconder o painel. Ele nunca abre no meio de um toque, nem de longe, onde os botões seriam recusados.
- **O relógio não mostra a capa** nem o volume: só mudo. A capa não passa pelo Bluetooth.

### Uso do Claude

- O log repete a mesma resposta em várias linhas. As entradas são identificadas por mensagem e requisição, senão tokens e custo sairiam multiplicados.
- O percentual de `HOJE` e `SEMANA` compara o custo com o maior dia e a maior semana dos últimos 30 dias, porque o limite do plano não está nos logs.
- A janela de uso é uma estimativa: 5 h a partir da hora cheia da primeira requisição. É ela que acende o `CLAUDE ATIVO`.
- As tarifas ficam em `appsettings.json` e precisam de atualização manual quando mudarem.

### Apps

- **Mesmo id e mesma assinatura** no celular e no relógio: sem isso o Wear OS não entrega as mensagens. Os APKs de `apk/` foram assinados com a chave de depuração de um único PC. Compilar em outro PC muda a assinatura e obriga a reinstalar os dois.
- **Relógio sem MAUI**, para o app ficar menor e abrir mais rápido. Inclui 32 bits, porque vários relógios com chip de 64 bits rodam um sistema de 32.
- **Pausa de longe.** Pelo cabo a conexão fica sempre aberta. Com o PC de casa, ela só existe se alguém estiver olhando no celular ou no relógio, para não gastar internet móvel.
- **Troca automática de PC** (`AutoSource.cs`). Com o endereço de casa informado, o celular passa ao cabo assim que chega telemetria por ele e volta para casa após 8 s sem dados pelo cabo. Em `CASA` o cabo é testado a cada 3 s, só com alguém olhando. Um toque para trocar vale até o cabo entrar ou sair.
- **Página nova ao trocar de PC**, para os números de um nunca aparecerem com o nome do outro.
- **Sem conexão**, os últimos números continuam na tela, mas apagados.

### Versões fixadas

| Pacote | Versão | Motivo |
|---|---|---|
| `LibreHardwareMonitorLib` | 0.9.6 | As seguintes mudam a unidade da VRAM de MB para bytes |
| `Xamarin.GooglePlayServices.Wearable` | 119.0.0.4 | Usa o mesmo AndroidX do MAUI 10; a 120 quebra o build do celular |

## Ambiente usado para compilar

- SDK .NET 10.0.401 com o workload `maui-android`
- Android SDK: platform-tools, platform 36 e build-tools 36.0.0
- JDK 19

Fora do Visual Studio, informe os caminhos no build:

```powershell
dotnet build TelemetryApp -c Release -f net10.0-android "-p:AndroidSdkDirectory=C:\caminho\android-sdk" "-p:JavaSdkDirectory=C:\caminho\jdk"
```

Mantenha o projeto em um caminho curto: o build falha perto de 260 caracteres.

## O que foi testado

| Item | Como |
|---|---|
| Painel do celular: normal, alerta de 80 °C, sem conexão e reconexão | Galaxy S25 real |
| Painel do relógio, arraste, `AUTO` e recebimento só por Bluetooth | Galaxy Watch8 real, na versão 1.0 |
| Totais do Claude | Comparados com um cálculo independente sobre os mesmos logs |
| Troca entre `USB-C` e `CASA`, endereço inválido, queda, volta, pausa e reabertura do app | S25 real com um PC de casa simulado |
| Conexão `wss` | S25 real: certificado válido aceito, autoassinado e de outro nome recusados |
| Comandos de longe, Funnel e navegador | Servidor real atrás de um proxy que imita o `tailscale serve`: comandos recusados e 403 |
| Painel do relógio 1.1 | Desenhado e tocado por código no celular; nenhum comando sai em `CASA` |
| Música no servidor | Player de teste no Windows: faixa, capa, tocar, pausar, próxima e anterior; comandos de longe recusados |
| Música e volume reais | Chrome tocando e fone ligado: capa, volume e mudo no servidor; pausar e tocar pelo S25 com o servidor elevado; tela do Watch8 |
| Tela de música do celular | S25 real com um PC simulado: todos os botões, volume, título longo, sem capa, sem volume, sem música e só leitura |
| Tela de música do relógio | Desenhada e tocada por código no celular: todos os botões, troca com as ventoinhas, pausa longa, sem PC e de longe |
| Música pelo relógio, de ponta a ponta | Galaxy Watch8 e S25 reais com um PC simulado: anterior, pausar, próxima, mudo e troca com as ventoinhas |
| `install-service.ps1` | Instalar, atualizar, falhar e remover, com os comandos do Windows simulados |
| `install-watch.ps1` com parâmetros | Com um relógio simulado |

## O que ainda não foi testado

- A música com outros programas além do Chrome.
- O caminho real pelo Tailscale, com o celular na internet móvel.
- A instalação real do serviço no Windows, a leitura da placa de vídeo dentro dele e a volta das ventoinhas ao automático quando ele para.
- Controle de ventoinhas reais e temperatura da CPU: o PC de desenvolvimento não tem o PawnIO e não expõe ventoinhas.
- O relógio recebendo do PC de casa com a tela do celular apagada.
- A instalação completa, do zero, em outro PC.

## Pendências

1. **PawnIO:** opcional; é ele que libera a temperatura da CPU e as ventoinhas da placa-mãe.

## Armadilhas já encontradas

- O Galaxy Watch desliga o Wi-Fi quando está no Bluetooth e com a tela apagada, e a depuração sem fio cai junto. Para instalar, deixe a tela acesa.
- `adb shell` no Windows corrompe dados binários. O desvio pelo celular usa `adb forward` com `nc`.
- O Android descarta o `adb reverse` quando o cabo sai; `start-usb.ps1` refaz o túnel a cada 2 s.
- Com o servidor fechado, o `adb` ainda aceita a conexão. O app só se considera conectado quando chega telemetria.
- O Wear OS entende arraste para a direita como fechar o app; o painel precisa pedir o gesto para si.
- Um serviço do Windows não enxerga o monitor: nem o WMI informa a taxa dele. Ela vem da configuração de monitores mais recente em `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\Configuration`, a maior entre os monitores, relida a cada 30 s.
- Com o celular deitado, o teclado cobre o diálogo de endereço. `Concluído` fecha o teclado e mostra o botão `Salvar`.
