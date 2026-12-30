# Scrcpy Clone .NET

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF%20(Windows%20x64)-0078D4?logo=windows)](https://learn.microsoft.com/dotnet/desktop/wpf/)
[![Protocol](https://img.shields.io/badge/scrcpy%20protocol-v5.2-2ECC71)](https://github.com/Genymobile/scrcpy)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

Cliente desktop moderno em **C# (.NET 8 + WPF)** para espelhar e controlar celulares Android no Windows, falando diretamente o **protocolo binário nativo do [scrcpy v5.2](https://github.com/Genymobile/scrcpy)** — sem depender do executável em C/SDL.

Foco em **tela 100% livre**, **barra lateral retrátil estilo emulador Android**, **rotação completa**, **áudio exclusivamente no PC** (mudo no celular) e **instalador/atualizador próprio** integrado ao GitHub Releases.

---

## Créditos e Reconhecimento

> **Todo o mérito do protocolo, da arquitetura de baixa latência e do servidor Android pertence ao projeto original [`Genymobile/scrcpy`](https://github.com/Genymobile/scrcpy).**

- **Criador original do scrcpy**: **Romain Vimont (`rom1v`)** e equipe da **Genymobile** — [https://github.com/Genymobile/scrcpy](https://github.com/Genymobile/scrcpy) (licenciado sob Apache License 2.0).
- Este repositório é uma **reescrita independente apenas do cliente Windows** em C# / .NET 8 / WPF, que reutiliza o binário oficial `scrcpy-server` v5.2 (baixado com verificação SHA-256).
- **Bibliotecas e ferramentas utilizadas**:
  - **[Sdcb.FFmpeg](https://github.com/sdcb/Sdcb.FFmpeg)** / **FFmpeg** — decodificação de vídeo e áudio de baixa latência.
  - **[NAudio](https://github.com/naudio/NAudio)** — reprodução e captura WASAPI no Windows.
  - **Android SDK Platform Tools (`adb`)** — comunicação USB e Wi-Fi com o dispositivo.

---

## Recursos Principais

- **Tela do celular 100% desobstruída**: nenhuma barra ou texto sobreposto à tela ou à barra de status do Android.
- **Barra lateral vertical retrátil** à direita (estilo emulador Android):
  - Esconder/mostrar com **`›`**, aba flutuante **`‹`** ou **`Alt+B`**.
  - Grip de arraste **`⋮⋮`** no topo da barra lateral (ou **`Alt + Arrastar`** em qualquer ponto da janela).
  - Botões rápidos: **Power** (`Shift+Click` desliga apenas a tela física), **Volume + / −**, **Rotacionar Esquerda / Direita 90°** (`Shift+Click` gira apenas a janela local), **Screenshot** (`Alt+S`), **Áudio no PC**, **Ajustar / Tela Cheia** (`F11`), **Voltar**, **Home**, **Recentes** e menu **`•••`**.
- **Menu `•••` (Mais opções)**:
  - Cartão com modelo, versão do Android, resolução, FPS e status de áudio.
  - Desligar/ligar tela física mantendo o espelhamento (`Alt+O`).
  - Expandir notificações, configurações rápidas e recolher painéis.
  - Sempre no topo, envio de clipboard do PC para o celular e troca de dispositivo.
- **Entrada completa**: cliques, arrastes, scroll, teclado com suporte a acentos PT-BR, botão direito (`Voltar / Acordar`), botão do meio (`Home`) e **Drag & Drop** (`.apk` instala; outros arquivos vão para `/sdcard/Download/`).
- **Instalador de APK dedicado**: selecione ou arraste um ou mais `.apk`, com suporte a `-r` (substituir mantendo dados), `-d` (downgrade), `-g` (conceder permissões) e **Split APK (`install-multiple`)**, acompanhando o log completo da instalação.
- **Transferência de Arquivos bidirecional (PC ↔ Celular)**: navegue pelas pastas do Android (atalhos rápidos `Download`, `DCIM`, `Pictures`, `Documents`, `Music`, `/sdcard`), envie arquivos/pastas (inclusive por Drag & Drop), baixe arquivos selecionados para o PC e crie novas pastas. Funciona tanto conectado ao espelhamento quanto direto pela tela inicial.
- **Conexão USB e Wi-Fi** (TCP/IP).
- **Áudio exclusivamente no PC (mudo no celular) — 3 soluções integradas** no painel **`🎧`**:
  1. **USB / Wi-Fi Nativo (Android 11+)**: usa `audio_source=output` (`REMOTE_SUBMIX`) do `scrcpy-server` — redireciona 100% do áudio para o PC e silencia o alto-falante do celular automaticamente.
  2. **Bluetooth A2DP Sink (Android < 11, ex.: Android 9/10)**: usa a API nativa WinRT `AudioPlaybackConnection` do Windows. Detecta nome/MAC Bluetooth automaticamente via ADB, **auto-conecta** quando já pareado e oferece **pareamento + conexão assistidos em 1 clique** (silenciando o alto-falante do celular).
  3. **Cabo P2 / Entrada de Linha (Zero Latência — qualquer Android)**: passthrough direto `WasapiCapture → WasapiOut` dentro do próprio app, sem precisar configurar o Painel de Som do Windows.
  - Em todos os modos: seletor da **saída de áudio do Windows**, controle de **volume** e **mute** unificados.
- **Instalador e Atualizador integrados**:
  - Instalador nativo **`ScrcpyCloneSetup.exe`** (por usuário em `%LocalAppData%\Programs\ScrcpyCloneNet`, sem exigir administrador, com atalhos e desinstalador no Windows).
  - Atualização dentro do próprio app via **GitHub Releases** (com verificação **SHA-256**) ou selecionando manualmente um arquivo **`ScrcpyClient-win-x64.zip`**.

---

## Como Funciona (Arquitetura)

```mermaid
flowchart LR
    subgraph Android["Celular Android (USB / Wi-Fi)"]
        Server["scrcpy-server v5.2\n(app_process)"]
        BTSrc["Saída Bluetooth A2DP\n(Android < 11)"]
        AuxSrc["Saída P2 / 3.5mm\n(Opcional)"]
    end

    subgraph Client["Scrcpy Clone .NET (WPF / .NET 8)"]
        ADB["AdbManager\n(push, reverse/forward, shell, rotação)"]
        Conn["ScrcpyConnection\n(Sockets TCP: Video → Audio → Control)"]
        VDemux["StreamDemuxer +\nH26xPacketMerger"]
        ADemux["AudioDemuxer"]
        VDec["VideoDecoder\n(Sdcb.FFmpeg → BGRA32)"]
        ADec["AudioPlayer\n(Sdcb.FFmpeg + NAudio WASAPI)"]
        BTAudio["BluetoothA2dpSinkService\n(WinRT AudioPlaybackConnection)"]
        LineIn["LineInAudioBridgeService\n(NAudio WasapiCapture → WasapiOut)"]
        Ctrl["ControlChannel\n(Serializer + DeviceMessageReader)"]
        Updater["GitHubUpdateService +\nUpdateWindow"]
        UI["MainWindow + Sidebar\n(WriteableBitmap + CoordinateMapper)"]
    end

    ADB -->|"adb push & app_process"| Server
    Server -->|"H.264 / H.265 / AV1"| Conn
    Server -->|"Opus / AAC / FLAC / RAW"| Conn
    Conn <-->|"Toque, Teclas, Clipboard"| Server

    Conn --> VDemux --> VDec --> UI
    Conn --> ADemux --> ADec
    UI -->|"Mouse, Teclado, Botões"| Ctrl --> Conn
    Ctrl -->|"Clipboard do Celular"| UI
    BTSrc -.->|"Fallback Android < 11"| BTAudio
    AuxSrc -.->|"Zero Latência"| LineIn
    Updater -.->|"API Releases / .zip"| UI
```

### Estrutura do Repositório

```text
scrcpy-clone-net/
├── src/
│   ├── ScrcpyClient.App/          # Cliente WPF principal (.NET 8)
│   │   ├── Adb/                   # Descoberta ADB, túneis, BT info e rotação
│   │   ├── Protocol/              # Protocolo binário nativo scrcpy v5.2
│   │   ├── Media/                 # Vídeo FFmpeg, Áudio WASAPI, BT A2DP, Cabo P2
│   │   ├── Input/                 # Mapeamento de coordenadas (rotação) e teclado
│   │   ├── Updates/               # Verificador e aplicador de atualizações
│   │   └── Styles/                # Tema escuro estilo emulador Android
│   └── ScrcpyClient.Installer/    # Instalador/atualizador/desinstalador (ScrcpyCloneSetup.exe)
├── tests/
│   └── ScrcpyClient.Tests/        # Testes unitários xUnit (protocolo, demuxer, coordenadas, updater)
├── scripts/
│   └── build-release.ps1          # Empacota release win-x64 (.exe, .zip e SHA256SUMS.txt)
├── .github/workflows/release.yml  # CI de build/testes e publicação automática por tag v*
├── Directory.Build.props          # Versão centralizada da solução
├── LICENSE                        # Apache License 2.0
└── NOTICE                         # Créditos ao projeto original e bibliotecas
```

---

## Pré-requisitos

- **Windows 10 (build 19041+) ou Windows 11** (64-bit).
- **Android 5.0+ (API 21+)** com **Depuração USB** ativada nas Opções do Desenvolvedor.
  - Áudio nativo via USB/Wi-Fi exige **Android 11+ (API 30+)**.
  - Para **Android 10 ou inferior**, utilize o **Bluetooth A2DP Sink (1 clique)** ou **Cabo P2 / Line-In**.
- **`adb.exe`** instalado no `PATH` ou no Android SDK Platform Tools.

> Não é necessário instalar o .NET 8 Runtime para usar os pacotes prontos da página de **Releases** (são *self-contained*).

---

## Instalação e Atualização

### Opção 1 — Instalador Recomendado (`ScrcpyCloneSetup.exe`)
1. Baixe **`ScrcpyCloneSetup.exe`** na página de **[Releases](https://github.com/hamadakio/scrcpy-clone-net/releases/latest)**.
2. Execute o instalador e escolha:
   - **Baixar versão mais recente do GitHub Releases** (baixa e verifica o `SHA-256` automaticamente), ou
   - **Usar arquivo local (`.zip`)** (`ScrcpyClient-win-x64.zip`).
3. O aplicativo será instalado em `%LocalAppData%\Programs\ScrcpyCloneNet` (sem precisar de permissão de administrador), com atalho no Menu Iniciar e opção de desinstalação nas Configurações do Windows.

### Opção 2 — Versão Portátil (`.zip`)
1. Baixe **`ScrcpyClient-win-x64.zip`** em **[Releases](https://github.com/hamadakio/scrcpy-clone-net/releases/latest)**.
2. Extraia para qualquer pasta e execute **`ScrcpyClient.exe`**.

### Como Atualizar
- Ao abrir o aplicativo, ele verifica silenciosamente se há nova versão no GitHub Releases.
- Clique em **`vX.Y.Z • Atualizações`** (tela inicial) ou **`••• → Verificar atualizações...`** para:
  - **Baixar e Atualizar do GitHub** (verifica `SHA-256`, substitui os arquivos e reinicia automaticamente), ou
  - **Atualizar via Arquivo (`.zip`)** escolhendo qualquer pacote baixado manualmente.

---

## Atalhos de Teclado e Mouse

| Ação | Atalho |
| :--- | :--- |
| Esconder / mostrar barra lateral | `Alt + B` |
| Mover a janela (inclusive sem barra) | `Alt + Arrastar` na tela ou arrastar pelo `⋮⋮` |
| Voltar / Acordar tela | Botão direito do mouse |
| Home | Botão do meio do mouse ou `Alt + H` |
| Power | `Alt + P` |
| Desligar / ligar tela física (espelhando) | `Alt + O` |
| Esconder / mostrar botões de navegação do celular | `Alt + N` |
| Rotacionar celular (90°) | `Alt + R` |
| Rotacionar apenas a janela local | `Alt + ←` / `Alt + →` |
| Capturar tela (PNG + Clipboard) | `Alt + S` |
| Tela cheia | `F11` |
| Colar clipboard do PC no celular | `Ctrl + V` |
| Silenciar / ativar áudio do PC | `Shift + Click` no ícone `🎧` |

---

## Como Compilar e Publicar Novas Versões

### Build e Testes locais
```powershell
dotnet restore ScrcpyClient.sln
dotnet build ScrcpyClient.sln -c Release
dotnet test ScrcpyClient.sln -c Release
```

### Gerar Pacotes de Release localmente
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```
Serão gerados em `dist/`:
- `ScrcpyCloneSetup.exe` (instalador single-file self-contained `win-x64`)
- `ScrcpyClient-win-x64.zip` (pacote portátil / atualização)
- `SHA256SUMS.txt` (hashes SHA-256 dos artefatos)

### Publicar uma nova versão no GitHub
1. Atualize `<Version>` (e `AssemblyVersion`/`FileVersion`) em [`Directory.Build.props`](Directory.Build.props).
2. Faça commit, crie a tag e envie:
   ```powershell
   git add -A
   git commit -m "Release v1.1.0"
   git tag v1.1.0
   git push origin main --tags
   ```
3. O workflow `.github/workflows/release.yml` compila, testa, empacota e publica a nova Release automaticamente — e todos os clientes instalados detectam a atualização imediatamente.

---

## Licença

Distribuído sob a licença **Apache License 2.0** — veja [`LICENSE`](LICENSE) e [`NOTICE`](NOTICE) para os termos completos e atribuições.
