# Telemetry Deck: instruções para o Claude

Painel com telemetria do PC (Windows), uso do Claude Code, controle de ventoinhas e da música do PC, no celular Android e, se houver, no relógio Wear OS.

```
PC no cabo:  TelemetryServer (ws://127.0.0.1:5000/ws)  --cabo USB, adb reverse-->  celular  --Bluetooth-->  relógio
PC de casa:  TelemetryServer (serviço do Windows)      --Tailscale, internet---->  celular  --Bluetooth-->  relógio
```

Quando pedirem para instalar, siga as etapas na ordem. Cada uma termina com uma conferência; só avance quando ela passar. Os apps já estão compilados em `apk/`: não instale ferramentas de build Android para instalar.

## Regras

- Antes de baixar ou instalar algo no PC, diga o que é, de onde vem e o tamanho, e espere o sim.
- Fica com a pessoa: aprovar a janela do UAC, aceitar a chave USB no celular, mexer nas telas do celular e do relógio.
- Não encerre o `TelemetryServer` com `Stop-Process` nem pelo Gerenciador de Tarefas: as ventoinhas ficariam presas na velocidade manual. Peça para fechar a janela dele, que está minimizada. Se ele for o serviço, use `Stop-Service TelemetryDeck` como Administrador.
- Nunca exponha a porta 5000: nada de abrir porta no roteador, mudar `Urls` para `0.0.0.0` ou usar `tailscale funnel`. O servidor não tem senha.
- Não desinstale um app do celular ou do relógio sem perguntar.

Se já houver uma versão instalada e pedirem para atualizar, siga a seção *Atualizar* do [README.md](README.md).

## 0. Pergunte antes de começar

1. O celular é Android 7 ou mais novo e está no PC com um cabo de dados?
2. Há um relógio com Wear OS 3 ou mais novo, já pareado com esse celular? Sem relógio, pule a etapa 5.
3. Quer temperatura, GHz da CPU e ventoinhas? Isso exige o driver PawnIO (etapa 6, opcional).
4. Quer ver este PC de qualquer lugar, sem cabo? É a etapa 7, opcional, e troca a etapa 4: o servidor vira um serviço que inicia com o Windows.

## 1. PC

O repositório precisa estar em um caminho curto, como `C:\telemetry-deck`: em pastas longas o build do servidor falha por passar de 260 caracteres.

```powershell
dotnet --list-sdks
adb version
```

Precisa haver um SDK `10.x` e o `adb`. Para o que faltar:

```powershell
winget install --id Microsoft.DotNet.SDK.10 -e
winget install --id Google.PlatformTools -e
```

O PATH só muda em terminais novos. Se o `adb` seguir ausente, ache o `adb.exe` e passe `-AdbPath` aos dois scripts.

**Conferência:** `dotnet build TelemetryServer -c Release` termina com 0 erros.

## 2. Celular

Peça para a pessoa:

1. Abrir *Configurações > Sobre o telefone > Informações do software* e tocar 7 vezes em *Número da versão* (em algumas marcas fica direto em *Sobre o telefone*).
2. Ligar *Opções do desenvolvedor > Depuração USB*.
3. Aceitar o aviso de chave do computador, marcando *Sempre permitir*.

**Conferência:** `adb devices` mostra o aparelho como `device`. `unauthorized` significa que falta aceitar o aviso; lista vazia costuma ser cabo só de carga.

## 3. App do celular

```powershell
adb install -r apk\telemetry-deck-phone.apk
adb shell monkey -p com.obsidian.telemetrydeck -c android.intent.category.LAUNCHER 1
```

**Conferência:** a instalação responde `Success` e o app abre deitado, mostrando `DESCONECTADO` (o servidor ainda não está no ar).

`INSTALL_FAILED_UPDATE_INCOMPATIBLE` quer dizer que já existe uma versão assinada em outro PC. Pergunte antes de desinstalar; o app não guarda dados.

## 4. Servidor

`start-usb.ps1` compila o servidor, pede elevação pelo UAC e depois fica rodando para manter o túnel USB. Ele não termina sozinho: peça para a pessoa rodar em um terminal próprio, ou rode em segundo plano e avise que a janela do UAC vai aparecer.

```powershell
.\start-usb.ps1
```

**Conferência:** o script mostra `Túnel USB ativo` e o topo do app muda para `USB-C`, com os números andando.

Se o PowerShell recusar por política de execução, isto vale só para essa vez: `powershell -ExecutionPolicy Bypass -File .\start-usb.ps1`.

## 5. Relógio

Peça para a pessoa, com o Wi-Fi do relógio ligado na mesma rede do celular:

1. *Configurações > Sobre o relógio > Informações do software*: tocar 5 vezes em *Versão do software*.
2. *Configurações > Opções do desenvolvedor*: ligar *Depuração ADB* e *Depuração sem fio*.
3. Dentro de *Depuração sem fio*, informar o `IP:porta` que aparece na tela. É o `-ConnectAddress`.
4. Tocar em *Parear novo dispositivo*, informar o outro `IP:porta` e o código de 6 dígitos, e deixar essa tela aberta. São o `-PairAddress` e o `-PairCode`.

As portas são diferentes e mudam sempre que a depuração sem fio é religada; o código vale só enquanto a tela está aberta. Rode assim que receber:

```powershell
.\install-watch.ps1 -ConnectAddress IP:PORTA -PairAddress IP:PORTA -PairCode CODIGO
```

Se este PC já foi pareado com o relógio, basta `-ConnectAddress`. Sem parâmetros o script faz perguntas, o que trava em um terminal não interativo.

O PC não precisa alcançar o Wi-Fi do relógio: se não alcançar, o script passa pelo celular no cabo. Se nem o celular alcançar, a rede isola os aparelhos; ligue o relógio no roteador Wi-Fi do próprio celular.

**Conferência:** o script termina com `Pronto` e o relógio mostra `USB-C` com os mesmos números do celular. Depois peça para desligar a *Depuração sem fio* do relógio, que só serve para instalar.

## 6. PawnIO (opcional)

É um driver de kernel; explique isso e deixe a decisão com a pessoa.

```powershell
winget install --id namazso.PawnIO -e
```

Peça para fechar a janela do servidor e rode `start-usb.ps1` de novo.

**Conferência:** a temperatura da CPU aparece. As ventoinhas podem continuar em `--` ou `sem sensor`: muitos PCs de marca e notebooks não liberam essa leitura. Se a placa-mãe liberar e só a da CPU faltar, veja os nomes no log do servidor e preencha `Hardware` em `TelemetryServer/appsettings.json`.

## 7. Ver este PC de longe (opcional)

O Tailscale cria uma rede privada e criptografada entre os aparelhos de uma mesma conta. Diga à pessoa, antes de começar:

- De longe é só leitura: o servidor recusa qualquer comando que não venha do cabo.
- Com o servidor como serviço, o controle de música deixa de funcionar neste PC, inclusive pelo cabo: um serviço não enxerga os programas do usuário.
- O PC precisa ficar ligado e sem suspender.
- O Android aceita uma VPN por vez: o Tailscale não funciona junto com a VPN de uma empresa.
- O certificado HTTPS deixa o nome do PC e da rede em um registro público. Se o nome do PC revelar algo pessoal, renomeie a máquina no painel do Tailscale antes do passo 4. O acesso continua restrito à conta.

1. **Servidor como serviço.** Se a janela do `TelemetryServer` estiver aberta, peça para fechar. O script abre o UAC; avise antes.

   ```powershell
   .\install-service.ps1
   ```

   Rode com o usuário do Windows que usa o Claude Code, ou informe a pasta dele em `-UserProfile`. Conferência: termina com `Pronto`.

2. **Tailscale no PC.** A pessoa entra na conta dela na janela que abrir.

   ```powershell
   winget install --id Tailscale.Tailscale -e
   tailscale up
   ```

3. **Funcionar antes de alguém entrar no Windows.**

   ```powershell
   tailscale set --unattended=true
   ```

4. **Publicar o painel só para os aparelhos da conta.** Na primeira vez o comando pode mostrar um link para a pessoa ligar HTTPS e MagicDNS na conta.

   ```powershell
   tailscale serve --bg 5000
   tailscale serve status
   ```

   Conferência: o status mostra `https://NOME.REDE.ts.net` com `(tailnet only)` e o proxy para `http://127.0.0.1:5000`. Se aparecer `Funnel on`, desligue com `tailscale funnel reset` e repita.

5. **Tailscale no celular.** A pessoa instala pela Play Store, entra com a mesma conta e liga a VPN.

6. **Endereço no app.** A pessoa toca em `USB-C` (ou `DESCONECTADO`), no canto superior esquerdo, e digita `NOME.REDE.ts.net`. Depois disso, cada toque ali alterna entre o PC do cabo e o de casa; `EDITAR` muda o endereço.

7. **Suspensão.** Só se a pessoa quiser, na tomada: `powercfg /change standby-timeout-ac 0`.

**Conferência:** com o cabo solto e o Wi-Fi do celular desligado, o topo do app mostra `CASA` e os números andam. No relógio aparece `CASA`, sem o botão `AUTO`.

O cabo continua funcionando neste PC com o serviço instalado: o `start-usb.ps1` usa o servidor que já está no ar. Para remover: `.\install-service.ps1 -Uninstall` e `tailscale serve reset`.

## Problemas comuns

| Sintoma | Causa provável |
|---|---|
| Celular em `DESCONECTADO` | `start-usb.ps1` parado, cabo solto ou janela do servidor fechada |
| Relógio em `SEM PC` | O mesmo, visto do relógio |
| Relógio em `ABRA NO CELULAR` | App do celular fechado, ou os dois apps com assinaturas diferentes |
| Relógio em `SEM CELULAR` | Bluetooth desligado ou celular longe |
| `CASA` não conecta e o endereço está certo | VPN do Tailscale desligada no celular ou no PC, PC suspenso, serviço parado ou rede que bloqueia o Tailscale (teste com os dados móveis) |
| `-- FPS` no serviço | O registro do driver de vídeo não tem a taxa do monitor (PC que nunca teve monitor ligado) |
| Ventoinhas não respondem em `CASA` | Normal: de longe é só leitura |
| Música tocando, mas sem os controles no celular e no relógio | Servidor antigo ainda aberto, servidor rodando como serviço, ou programa que não aparece nos controles de mídia do Windows |
| Controles de música sem volume | PC sem saída de som ativa |
| `Porta 5000 já em uso`, mas sem dados | Outro programa usa a porta 5000 |
| `HOJE` e `SEMANA` em `--` por mais de um minuto | Servidor antigo ainda aberto, ou sem logs em `%USERPROFILE%\.claude\projects` |

## Ao mudar o código

- Leia antes o [CONTEXTO.md](CONTEXTO.md): decisões e motivos, o que já foi testado e o que falta. Atualize-o quando uma decisão ou pendência mudar.
- `TelemetryModels.cs`, `TelemetryFormat.cs` e `WatchProtocol.cs` ficam em `TelemetryApp/`, mas são compilados também no relógio. O contrato JSON do servidor está em `TelemetryServer/Models.cs`; mude os dois lados juntos.
- O campo `remote` do JSON é decidido pelo servidor, pelos cabeçalhos que o `tailscale serve` acrescenta. É ele que trava os comandos; os apps só mostram.
- Depois de mudar o servidor ou o `appsettings.json`, rode `install-service.ps1` de novo nos PCs que usam o serviço.
- Compile e reinstale sempre os dois apps juntos, no mesmo PC, e atualize `apk/`. O motivo e os comandos estão no `README.md`.
- `Xamarin.GooglePlayServices.Wearable` fica em 119.0.0.4: é a versão que usa o mesmo AndroidX do MAUI 10.
- `LibreHardwareMonitorLib` fica em 0.9.6: as seguintes mudam a unidade da VRAM.
