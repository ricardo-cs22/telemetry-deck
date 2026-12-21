# Contexto do projeto

Registro do que foi feito, por que foi feito assim e o que falta. Serve para continuar o trabalho em outro PC ou em outra conversa com o Claude, sem depender do histórico da original.

- Para **instalar**, siga o [CLAUDE.md](CLAUDE.md).
- Para **usar e entender os números**, veja o [README.md](README.md).
- Estado descrito aqui: 21/12/2026, versão 1.1 dos apps.

## O que é

Um painel que mostra, em um celular Android deitado ao lado do PC e em um relógio Wear OS:

- CPU, GPU e RAM do PC com Windows;
- tokens, custo e janela de uso do Claude Code, lidos dos logs locais;
- velocidade das ventoinhas, com controle manual de 20% a 100%.

## Como chegou aqui

1. **Servidor e app do celular.** Nasceu de uma especificação escrita e de uma imagem do painel desejado: servidor .NET com LibreHardwareMonitor, WebSocket na porta 5000, app .NET MAUI e túnel pelo cabo USB.
2. **Visual minimalista.** O painel do celular foi refeito a partir de uma foto de referência: fundo preto, três medidores no topo, bloco do Claude e ventoinhas embaixo.
3. **Relógio.** Surgiu o app Wear OS, alimentado pelo celular por Bluetooth, com os totais `HOJE` e `SEMANA`.
4. **GitHub.** O projeto ganhou os apps compilados em `apk/` e o `CLAUDE.md`, para o Claude instalar em outro PC.
5. **PC de casa.** A versão 1.1 passou a ver um segundo PC de qualquer lugar, pelo Tailscale, só para leitura.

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
- **Funnel e navegadores levam 403.** O Funnel publicaria o painel na internet aberta. O bloqueio de `Origin` impede que um site aberto no PC mexa nas ventoinhas.
- **O serviço roda de `Arquivos de Programas`.** Ele tem privilégio total; se rodasse da pasta do projeto, qualquer programa poderia trocar o executável.
- **O PC de casa é sempre por `wss`.** Um certificado inválido derruba a conexão.

### Ventoinhas

- A faixa de 20% a 100% é aplicada no servidor, não só nos apps.
- O comando só sai ao soltar o controle, nunca durante o arraste.
- Ao encerrar, o servidor devolve as ventoinhas ao automático. Matar o processo pula essa etapa; por isso a regra de nunca usar `Stop-Process`.
- Se o nome da ventoinha da CPU não for reconhecido, o servidor não adivinha.

### Uso do Claude

- O log repete a mesma resposta em várias linhas. As entradas são identificadas por mensagem e requisição, senão tokens e custo sairiam multiplicados.
- O percentual do painel do celular é a ocupação da janela de contexto. O do relógio compara o custo com o maior dia e a maior semana dos últimos 30 dias, porque o limite do plano não está nos logs.
- O tempo até renovar é uma estimativa: 5 h a partir da hora cheia da primeira requisição.
- As tarifas ficam em `appsettings.json` e precisam de atualização manual quando mudarem.

### Apps

- **Mesmo id e mesma assinatura** no celular e no relógio: sem isso o Wear OS não entrega as mensagens. Os APKs de `apk/` foram assinados com a chave de depuração de um único PC. Compilar em outro PC muda a assinatura e obriga a reinstalar os dois.
- **Relógio sem MAUI**, para o app ficar menor e abrir mais rápido. Inclui 32 bits, porque vários relógios com chip de 64 bits rodam um sistema de 32.
- **Pausa de longe.** Pelo cabo a conexão fica sempre aberta. Com o PC de casa, ela só existe se alguém estiver olhando no celular ou no relógio, para não gastar internet móvel.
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
| `install-service.ps1` | Instalar, atualizar, falhar e remover, com os comandos do Windows simulados |
| `install-watch.ps1` com parâmetros | Com um relógio simulado |

## O que ainda não foi testado

- O caminho real pelo Tailscale, com o celular na internet móvel.
- A instalação real do serviço no Windows, a leitura da placa de vídeo dentro dele e a volta das ventoinhas ao automático quando ele para.
- Controle de ventoinhas reais e temperatura da CPU: o PC de desenvolvimento não tem o PawnIO e não expõe ventoinhas.
- O relógio recebendo do PC de casa com a tela do celular apagada.
- A instalação completa, do zero, em outro PC.

## Pendências

1. **PC de casa:** seguir a etapa 7 do `CLAUDE.md`.
2. **Relógio:** instalar a versão 1.1 com `install-watch.ps1`. A 1.0 funciona, mas mostra `USB-C` mesmo vendo o PC de casa e oferece controles que o servidor recusa.
3. **PC de desenvolvimento:** o servidor aberto ainda é o anterior. Para usar o novo, feche a janela dele e rode `start-usb.ps1`.
4. **PawnIO:** opcional; é ele que libera a temperatura da CPU e as ventoinhas da placa-mãe.

## Armadilhas já encontradas

- `adb shell` no Windows corrompe dados binários. O desvio pelo celular usa `adb forward` com `nc`.
- O Android descarta o `adb reverse` quando o cabo sai; `start-usb.ps1` refaz o túnel a cada 2 s.
- Com o servidor fechado, o `adb` ainda aceita a conexão. O app só se considera conectado quando chega telemetria.
- O Wear OS entende arraste para a direita como fechar o app; o painel precisa pedir o gesto para si.
- Um serviço do Windows não enxerga o monitor; por isso o FPS aparece como `--`.
- Com o celular deitado, o teclado cobre o diálogo de endereço. `Concluído` fecha o teclado e mostra o botão `Salvar`.
