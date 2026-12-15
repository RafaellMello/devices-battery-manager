# Devices Battery Manager

Bateria de todos os seus controles, fones e mouses sem fio, num lugar só: na bandeja do Windows.

![Painel com a bateria de cada dispositivo](docs/panel.png)

## Por que eu criei

No meu PC eu uso um controle de Xbox 360 no receptor sem fio, um DualSense de PS5 por Bluetooth, um
headphone QCY H3 e um mouse 2.4 GHz (Digital Alliance Carbon Z1). Saber a bateria de cada um era um
inferno:

- o Windows só mostra a bateria de alguns aparelhos Bluetooth, e escondida em Configurações → Bluetooth;
- o controle de Xbox no receptor e o DualSense não aparecem em lugar nenhum;
- o mouse 2.4 GHz não tem programa da fabricante que mostre a bateria;
- cada marca que tem programa exige um app pesado, que fica aberto o tempo todo.

O resultado era sempre o mesmo: o controle morrendo no meio da partida, o fone apitando na call. Então
fiz um app pequeno que lê a bateria de cada aparelho direto, do jeito que cada um informa, e mostra tudo
na bandeja, perto do relógio.

## O que ele faz

- **Um ícone por aparelho na bandeja**: o desenho do aparelho com um anel em volta, preenchido conforme
  a bateria. **Verde** acima de 50%, **amarelo** de 20% a 50% e **vermelho** abaixo de 20%. Um raio
  aparece quando o aparelho está carregando.
- **Ordem fixa**: controles → mouse → fone → outros.
- **Painel** (clique esquerdo em um ícone): todos os aparelhos com a %, quanto tempo ainda deve durar e
  detalhes.
- **Na barra dos outros monitores**: o Windows 11 só mostra os ícones da bandeja no monitor principal. O app coloca uma faixa com o anel e a % de cada aparelho ao lado do relógio da barra dos outros monitores. Útil quando um jogo em tela cheia cobre o monitor principal. Clique esquerdo abre o painel; dá para desligar no menu.
- **Overlay em jogos** (`Ctrl+Alt+B`): um cartão translúcido no canto da tela, por cima do jogo, que não
  rouba o foco e some sozinho em alguns segundos.
- **Estimativa de duração**: o app aprende quanto cada aparelho gasta por hora de uso e mostra algo como
  "~3h20 restantes".
- **Notificação de carga completa** quando um aparelho que estava carregando chega a 100%.
- **Personalização** (clique direito): renomear cada aparelho, trocar o ícone, ocultar um aparelho, e
  mostrar no ícone o desenho, a porcentagem ou alternar entre os dois.
- Aparelho desligado sai da bandeja. Checa tudo a cada 15 segundos, e na hora quando algo conecta ou desconecta.
- Leve: ~0,2% de um núcleo da CPU, ~19 MB de memória privada e ~5 MB no Gerenciador de Tarefas. Sem internet, sem conta, sem telemetria.

| Overlay em jogo | Ícones (16, 24 e 32 px; tema escuro e claro) |
|---|---|
| ![Overlay](docs/overlay.png) | ![Ícones](docs/icons.png) |

## Aparelhos suportados

| Aparelho | Como a bateria é lida | Precisão |
|---|---|---|
| Fones, mouses e teclados Bluetooth (ex.: QCY H3) | Valor que o próprio Windows recebe (Bluetooth Battery Service / Hands-Free) | % exata |
| Controle Xbox via Bluetooth | Idem | % exata |
| Controle Xbox via receptor/dongle | XInput, que só tem 4 níveis | cheia = 100%, média = 75%, baixa = 15%, vazia = 5% |
| DualSense / DualSense Edge (Bluetooth ou USB) | Relatório HID do próprio controle | passos de 10% |
| Mouses 2.4 GHz com chip Compx, VID `3554` (ex.: DA Carbon Z1, e muitos VXE, ATK, Attack Shark) | Comando do receptor (`08 04`) | % calculada pela tensão (o firmware arredonda e fica em 100% por dias) |

Observações:

- **Mouses Compx** informam uma % que fica travada em 100% enquanto a bateria está quase cheia. Por isso o app calcula a % pela tensão, com a curva típica de uma bateria de lítio (margem de ~5–10%); enquanto o mouse carrega, usa a % do próprio mouse. Eles também só respondem quando estão acordados (logo depois de mexer neles). Enquanto o mouse
  dorme, o app mostra a última leitura e o horário dela.
- **Bluetooth**: o Windows guarda a última % de aparelhos já desconectados. O app confere se cada aparelho
  está realmente conectado antes de mostrar.
- **Overlay**: aparece por cima de jogos em janela, sem bordas e na tela cheia normal do Windows 10/11.
  Jogos em tela cheia *exclusiva* (raro hoje) desenham por cima de qualquer janela.
- A estimativa de duração precisa de pelo menos 1 hora de uso registrada. Não existe para o controle de
  Xbox no receptor, porque com só 4 níveis ela sairia errada.

## Instalar

1. Baixe o `DevicesBatteryManager-Setup-x.y.z.exe` em [Releases](../../releases).
2. Rode o instalador. Ele instala só para o seu usuário, sem pedir administrador. Você escolhe a pasta, e
   por padrão ele inicia junto com o Windows.

O Windows 11 costuma esconder ícones novos na setinha `^` da bandeja. O app pede para os dele aparecerem
na barra. Se algum continuar escondido, use clique direito → "Mostrar ícones na barra".

Requisitos: Windows 10 (2004) ou 11, 64 bits. Não precisa instalar o .NET.

## Como funciona

```
src/DevicesBatteryManager/
  Program.cs              entrada, instância única
  TrayApp.cs              agenda as leituras, ícones, menu, painel, overlay, notificação
  TrayIcons.cs            Shell_NotifyIcon: ícones, ordem, atalho global, notificações
  TaskbarStrips.cs        faixa com a bateria na barra de tarefas dos outros monitores
  IconRenderer.cs         desenho dos ícones (pixel art em 16 px, vetor nos tamanhos maiores)
  History.cs              histórico e estimativa de duração
  Settings.cs             nomes, ícones e aparelhos ocultos
  Ui/                     painel, overlay e janela de renomear
  Providers/
    BluetoothProvider.cs  DEVPKEY_Bluetooth_Battery + estado real da conexão
    XInputProvider.cs     controles Xbox via XInput
    DualSenseProvider.cs  relatório HID da Sony
    CompxProvider.cs      receptores 2.4 GHz Compx
installer/                script do Inno Setup
```

Algumas coisas que não são óbvias:

- **Ordem dos ícones na bandeja**: o Windows 11 ordena os ícones pela primeira vez em que cada um
  apareceu (os mais novos à esquerda) e ignora a ordem em que o app os adiciona. Para manter a ordem, cada
  aparelho tem uma "geração" de GUID. Quando a ordem sai errada, os ícones visíveis são recriados com GUIDs
  novos, do último para o primeiro.
- **Barra dos outros monitores**: a faixa é uma janela transparente filha da barra `Shell_SecondaryTrayWnd`. Ela é criada como popup e depois movida com `SetParent`, porque o Windows recusa criá-la direto dentro da janela do Explorer. A posição do relógio vem da UI Automation e é consultada numa thread separada: se fosse na thread da interface, o Explorer, para responder, consultaria a própria faixa, que estaria esperando a resposta (deadlock).
- **DualSense por Bluetooth** começa mandando um relatório curto, sem bateria. Ler o feature report `0x05`
  muda o controle para o relatório completo (`0x31`).
- **Compx**: frames de 17 bytes com report ID `0x08`. O último byte faz a soma de todos dar `0x55`. O
  comando `03` diz se o mouse está acordado e o `04` devolve a %, se está carregando e a tensão.

Dados ficam em `%APPDATA%\DevicesBatteryManager` (configurações, histórico) e o log em
`%LOCALAPPDATA%\DevicesBatteryManager\log.txt`.

## Compilar

Requisitos: .NET 8 SDK e Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1                  # gera dist\DevicesBatteryManager-Setup-1.3.0.exe
.\build.ps1 -Version 1.3.0
```

Em builds de Debug, `DBM_FAKE=1` adiciona aparelhos falsos para testar ícones, ordem e notificações. `DBM_PROFILE=1` registra no log quanto de CPU cada leitor gasta.

## Créditos

O protocolo dos receptores Compx foi documentado por projetos open source como
[Wireless-Device-Battery-Monitor](https://github.com/ferloom/Wireless-Device-Battery-Monitor),
[lamzu-battery](https://github.com/lavandiI/lamzu-battery),
[MouseBatteryIndicator](https://github.com/xIIyassineIIx/MouseBatteryIndicator) e
[mouse-client-x11](https://github.com/johnlrt/mouse-client-x11).
Leitura de HID com [HidSharp](https://www.zer7.com/software/hidsharp).
