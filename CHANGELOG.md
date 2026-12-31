# Changelog — LumeStation

Registro oficial de versões, recursos, otimizações e correções do **LumeStation** (Console Launcher para PC).
Todas as alterações futuras são adicionadas no topo deste arquivo em ordem cronológica reversa.

---

## [v4.1.6] — 2026-12-31

### 📊 Overlay Padrão Benchmark (PresentMon 2.6.0 + CPU Temp/Watts via PawnIO WHQL + Visor GAMDIAS), F9 Global, Auto-180 Hz & Ecossistema LumeStation OS
- **📊 Overlay FPS & Benchmarks Corrigido e Aprimorado (`Services/FpsOverlayService.cs`, `Overlay/FpsOverlayForm.cs`):**
  - **Correção crítica do PresentMon 2.6.0:** substituída a flag removida `--no_top` por `--no_console_stats`, corrigido o detector de `warning:` ETW e adicionado auto-restart automático após suspensão/Quick Resume.
  - **Cálculo padrão Benchmark (CapFrameX / PresentMon / RTSS):**
    - **`MEDIA FPS` real da sessão:** total de quadros entregues ÷ tempo total da medição (com reset automático ao trocar de jogo ou religar o overlay).
    - **`1% Low` e `0,1% Low` ponderados por tempo** sobre janela ampliada de até **6.000 quadros** ordenados por duração em ms — captura engasgos reais sem distorcer por 1 único frame isolado.
    - Atualização instantânea a cada **500 ms** e remoção da chamada repetida de `SetWindowPos(HWND_TOPMOST)` a cada tick para **zero interferência no DWM / MPO Independent Flip** (não limita FPS!).
- **🌡️ Temperatura (`CPU TEMP °C`) e Consumo (`CPU PWR W`) Nativos via `PawnIO` WHQL (`Services/CpuSensorService.cs`):**
  - Integração com `LibreHardwareMonitorLib 0.9.6` usando **exclusivamente módulos assinados Microsoft WHQL `PawnIO`** (`RyzenSMU`, `AMDFamily17`, `IntelMSR` — **ZERO `WinRing0`**, zero falsos positivos de antivírus!).
  - Novo modo daemon silencioso (`LumeStation.exe --cpu-sensor-daemon`, ~0,1% CPU via tarefa `SYSTEM` → memória compartilhada `Global\LumeCpuSensorsV1`) + fallback para **MSI Afterburner** e **HWiNFO64 Shared Memory (`Global\HWiNFO_SENS_SM2`)**.
- **❄️ Suporte Nativo USB HID a Visores Digitais GAMDIAS (`Services/GamdiasDisplayBridge.cs`):**
  - Projeta automaticamente a temperatura real da CPU (°C) nos coolers digitais **GAMDIAS CHIONE Digital (`1B80:B53C`)**, **BOREAS P2-62D (`1B80:B53A`)**, **ATLAS Digital (`1B80:B538`)** e **BOREAS M2-51D (`1B80:B554`)** com alerta visual a partir de 90 °C e cessão automática caso `ZEUS CAST` esteja aberto.
- **⌨️ Atalhos Globais Nativos `F9` e `Shift + F9` (`Services/GlobalHotkeyService.cs`, `Program.cs`, `wwwroot/app.js`):**
  - `F9` (ligar/desligar Overlay) e `Shift + F9` (alternar Benchmarks RTSS / LUME Compacto) agora registrados globalmente via Win32 `RegisterHotKey` — funcionam dentro de qualquer jogo, no Desktop e no Modo OS sem Explorer (com debounce anti-duplo acionamento e sincronização com a UI).
- **🖥️ Modo Console OS / LumeStation OS Blindado (`Services/ConsoleOsService.cs`, `Program.cs`, `Services/LibraryScanner.cs`):**
  - **Desbloqueio automático da taxa máxima do monitor (`EnsureMaxNativeRefreshRate`):** no Modo Shell (instalações limpas de Dual Boot onde o Windows inicia em 60 Hz), detecta e aplica automaticamente a taxa máxima nativa do monitor (120 / 144 / 165 / 180 / 240 Hz).
  - **Auto-foco em 2 estágios (Jogo e Launcher → Jogo)** + **Retorno automático imediato ao LumeStation ao fechar jogos** (timer acelerado para `1s` + guarda anti-tela-preta no Modo Shell).
  - **Detecção Cross-OS multi-disco:** descobre automaticamente Steam (`SteamLibrary` em todos os discos + abertura direta via `steam.exe -applaunch`), Epic (`ProgramData\Epic` em todos os discos), EA/Origin, GOG, Remote Play (**Apollo / Sunshine / Parsec**), ponte `host-bridge-games.json` e `LumeSharedAppData` via NTFS Junctions.
  - **Transferência oficial de logins WebView2 (`Services/WebViewCookieTransfer.cs`):** importa cookies migrados pelo *LumeStation OS Builder* usando `CoreWebView2.CookieManager` (recriptografando nativamente no DPAPI do usuário atual e removendo o arquivo temporário imediatamente).
  - **Motor OBS & FrameGen (`MFG Super Motion`) no Modo Shell:** ocultação silenciosa do OBS (`SW_HIDE`) sem bandeja, remapeamento automático de `Videos\LumeStation`, captura **DXGI (`CaptureApi = 0`)** automática no MFG Super Motion em Modo Shell e foco automático na janela do jogo antes do toggle de FrameGen.

---

## [v4.1.5] — 2026-12-30

### ⚡ Alt+Tab Nativo (Mesmo Sem Explorer no Modo OS), Retorno Instantâneo ao Fechar Jogo & Auditoria Anti-Crash
- **⚡ Switcher Nativo `Alt + Tab` do LumeStation (`Native/AltTabHookService.cs`, `Overlay/AltTabOverlayForm.cs`, `Program.cs`):**
  - Funciona **mesmo no Modo Console OS Real sem `explorer.exe`** (onde o `Alt+Tab` padrão do Windows não existe!) e também sempre que houver um jogo rodando ou Modo OS ativo.
  - **Toque rápido (`Alt + Tab`):** alterna instantaneamente entre o **Jogo** e o **LumeStation** (acordando da hibernação/minimização e forçando foco confiável via `AttachThreadInput` + `SetForegroundWindow`).
  - **Segurar `Alt` + `Tab` / `Shift + Tab`:** abre o card nativo translúcido **`TopMost` sem roubar foco** listando **🎮 LumeStation (`CONSOLE`)**, **🕹 Jogo em execução (`JOGO`)** e **🪟 todas as janelas abertas (`APP`)** com ícone real; soltar `Alt` alterna imediatamente (com watchdog anti-travamento) e `Esc` cancela.
- **🚫 Retirada da Tela de Retorno ao Encerrar Jogo (`wwwroot/app.js`):**
  - Removida a cortina `"Bem-vindo de volta ao LumeStation"` ao fechar jogos — retorno imediato e sem bloqueio para a interface principal.
- **🛡️ Auditoria Completa Anti-Crash (55 arquivos C# revisados — 0 Erros, 0 Avisos de Código):**
  - **`SendEvent` / `SendResponse` / `SafeBeginInvoke` 100% Thread-Safe (`Program.cs`):** impede crashes de acesso cross-thread/COM ao `CoreWebView2` durante minimização, troca de janela ou encerramento.
  - **Blindagem de todos os handlers `async void`** em `Program.cs`, `AudioServiceForm.cs`, `PipPlayerForm.cs` e `BroadcastAccountForm.cs`.
  - **Correção de 4 possíveis `NullReferenceException`** (`CS8602`/`CS8604` em `Program.cs` e `SteamGridDbService.cs`).
  - **Rede global anti-crash:** adicionado `TaskScheduler.UnobservedTaskException`, log de falhas fatais em `Data\crash.log` (antes da restauração de emergência do `explorer.exe` no Modo Shell) e isolamento individual de cada `.Dispose()` no `FormClosing`.

---

## [v4.1.4] — 2026-12-28

### 📊 Overlay FPS Zero-Injeção (Sem MSI/RivaTuner + Escala & Opacidade) & 💿 Motor Audiófilo Nativo (CD Digital PCM + Auto-Tagger 5 Fontes + Letras LRCLIB)

#### 📊 Overlay de FPS & Telemetria (Etapa 1)
- **🔑 FPS Real Sem MSI Afterburner / RivaTuner (`Services/FpsOverlayService.cs`):**
  - Novo botão em 1 clique **`🔑 Liberar FPS (ETW)`** que adiciona o usuário ao grupo nativo do Windows *Performance Log Users* (SID `S-1-5-32-559`), liberando a leitura de FPS / Frametime via **Intel PresentMon (ETW — zero injeção de DLL)** permanentemente sem precisar abrir como Administrador e sem conflitar com Recomps (GTA VI / Larp / VODKA), DLSS Frame Gen ou anti-cheats!
  - Filtro automático por `ProcessID` da janela em primeiro plano no CSV do PresentMon (evitando capturar o `dwm.exe` da área de trabalho em vez do jogo) + detecção automática de `ETW🔒` no HUD caso a permissão ainda não tenha sido liberada.
- **🖥️ Auto-Detecção Completa de GPU & RAM Total (`Services/FpsOverlayService.cs`, `Overlay/FpsOverlayForm.cs`):**
  - Fallback automático via Registro do Windows (`DetectShortGpuNameFromRegistry()`) para identificar o modelo real de placas **NVIDIA, AMD Radeon e Intel Arc** em qualquer PC.
  - Exibição de **RAM Usada / Total em GB** em todos os layouts do HUD.
- **🎚️ Controle ao Vivo de Tamanho & Transparência (`Overlay/FpsOverlayForm.cs`, `Services/SettingsStore.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Sliders em tempo real de **Escala (`60%–160%` com renderização vetorial nítida)** e **Opacidade (`30%–100%`)**, com botão **Restaurar Padrão** e persistência automática no perfil.

#### 💿 Motor Audiófilo 100% Nativo em C# — CDs de Áudio, Auto-Tagger 5 Fontes & Letras (Etapa 2)
- **💿 Leitor Digital de CDs de Áudio (`CD-DA`) Bit-Perfect (`Services/AudioCdAndTaggerService.cs`):**
  - Lê a tabela de faixas real via Win32 (`IOCTL_CDROM_READ_TOC`) e reproduz o CD por **streaming digital PCM puro (44.1 kHz / 16-bit / Estéreo)** via `IOCTL_CDROM_RAW_READ` → `winmm.dll waveOut` com buffer circular de 4 estágios — funciona com som cristalino até em **drives de CD/DVD USB** no Windows 10/11 (onde o antigo MCI analógico fica mudo!).
  - Controle completo: **Play, Pause, Próxima, Anterior, Stop, Ejetar, Seek (barra de tempo), Volume real e avanço automático de faixa**.
  - **Integração total com o Player Flutuante & Overlay Transparente sobre Jogos (`Program.cs`):** ao tocar um CD, o overlay flutuante exibe automaticamente **`CD DE ÁUDIO`**, **capa do álbum**, **nome da faixa**, **banda**, **barra de progresso clicável**, **volume** e controles de mídia!
  - **💾 Ripper Digital em 1 Clique:** ripe seus CDs para **FLAC** (sem perdas), **MP3 320 kbps** ou **WAV PCM** já com tags, capa embutida e adição automática na biblioteca local.
- **🏷️ Auto-Tag Automático de CDs & Busca Manual Multi-Fonte (5 Fontes — Aceita Nome Parcial!):**
  - **Auto-Tag instantâneo de CDs:** consulta simultaneamente **MusicBrainz (DiscID + Fuzzy TOC)** e **GnuDB / FreeDB via protocolo nativo CDDBP TCP porta `8880`** (com fallback automático no espelho `freedb.dbpoweramp.com`) + busca automática de capa HD e cache local em `Data\cd-tags-cache.json`.
  - **Busca por Nome Parcial de Álbum/Banda em 5 Fontes:** funciona para **CDs de Áudio** e para **qualquer pasta local de MP3 / FLAC / WAV / M4A / OGG**, pesquisando em **iTunes**, **Deezer**, **MusicBrainz**, **AudioDB** e **GnuDB (CD)** mesmo digitando apenas parte do nome do álbum (artista opcional!), com destaque verde **`⭐ X faixas (CD)`** quando a quantidade de faixas coincide com o CD inserido.
  - **Gravador Nativo ID3v2.3 + Capa HD em C# Puro:** grava `TIT2`, `TPE1`, `TALB`, `TRCK`, `TYER`, `TCON` e capa `APIC` sem perdas diretamente nos `.mp3` + `cover.jpg` e `lume-album-tags.json` para FLAC/WAV/M4A/OGG.
- **📂 Player Local com Leitura Rápida de ID3v2 (`Services/LocalAudioPlayerService.cs`):**
  - Lê tags ID3v2 e sidecars imediatamente ao escanear pastas, ordena por álbum e número de faixa, e inclui atalho rápido `🏷️` em cada pasta adicionada.
- **🎤 Letras Sincronizadas & Texto via LRCLIB:**
  - Botão **`🎤 Letra`** no Leitor de CD e em Músicas do PC, com destaque ao vivo da linha cantada para letras sincronizadas (`.lrc`) e busca ajustável.
- **🪶 Zero Bloat & 100% MIT Open-Source:** implementado integralmente em C# nativo sem dependências externas pesadas (mantendo o executável em ~56 MB).

---

## [v4.1.3] — 2026-12-27

### 🛡️ Zero PowerShell Oculto no Boot (Menos Falsos Positivos), Gravação DX12 Corrigida & CI Open-Source
- **🛡️ Telemetria de Hardware 100% Nativa em C# (`Services/SystemInfoService.cs`):**
  - Removido completamente o processo oculto `powershell.exe -ExecutionPolicy Bypass` da inicialização do LumeStation.
  - Leitura de CPU, núcleos físicos, RAM, GPU, placa-mãe e versão do Windows feita agora **100% via APIs nativas do Windows e Registro** (`GlobalMemoryStatusEx`, `GetLogicalProcessorInformationEx` e `Registry`), reduzindo drasticamente falsos positivos comportamentais em antivírus (como Kaspersky PDM / Windows Defender) e acelerando a abertura do app.
- **🎬 Correção de Tela Preta em Gravações Locais DirectX 12 / DLSS Frame Gen (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`):**
  - Perfis antigos salvos com `"recCaptureEngine": "gdi"` (GDI `BitBlt`, que gera tela preta sobre SwapChains DirectX 12 *Independent Flip* / DLSS Frame Gen) agora migram automaticamente para o motor **`OBS Zero-Copy` (DXGI / DirectX 12)** quando o OBS embutido está disponível.
  - Rótulo da opção GDI atualizado com aviso explícito de que se destina apenas a 2D/Desktop.
- **📜 Transparência Open-Source & CI (`LICENSE`, `.github/workflows/build.yml`):**
  - Adicionada licença oficial **MIT** na raiz do repositório e workflow automatizado **GitHub Actions** (`Build LumeStation`) para builds reproduzíveis em `windows-latest`.

---

## [v4.1.2] — 2026-12-25

### 🎮 Reiniciar em Modo LS (1 vez — Sessão Única), Live Sem Tela Preta no Modo Console OS & Estabilidade no Boot Shell
- **🎮 Novo Botão no Menu de Energia (`⏻`): `Reiniciar em Modo LS (1 vez)` (`Services/ConsoleOsService.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Ideal para quem compartilha o PC com a família (trabalho/estudos): permite reiniciar o computador **direto no LumeStation sem carregar o `explorer.exe` apenas para aquela sessão de jogo**, sem precisar ativar o Modo Shell permanente.
  - **Auto-limpeza instantânea (`--one-shot-shell`):** assim que o LumeStation inicia no boot, a chave temporária em `HKCU\...\Winlogon\Shell` é removida imediatamente antes mesmo de abrir a interface — garantindo que no próximo boot (mesmo em caso de queda de energia) o Windows volte 100% normal para a Área de Trabalho.
- **📡 Correção Definitiva de Live Sem Imagem no Modo Console OS Real (`Services/LiveBroadcastService.cs`):**
  - Corrigido o erro `CreateForMonitor (0x80070057)` do *Windows Graphics Capture (WGC)* quando o `explorer.exe` não está rodando (que deixava transmissões no YouTube/Twitch com tela preta e causava lag de render).
  - Agora, no Modo Shell Real (sem `Shell_TrayWnd`), o motor OBS alterna automaticamente para **DXGI Desktop Duplication (`method = 1`)** (e o FFmpeg de `wgc` para `dxgi`), capturando direto da GPU em 60 FPS Zero-Copy sem depender do Explorer, além de desativar `--minimize-to-tray` / SysTray quando não existe bandeja do sistema.
- **🛡️ Inicialização Mais Estável no Modo Sistema Operacional (`Program.cs`, `Services/ConsoleOsService.cs`, `wwwroot/styles.css`):**
  - Força o diretório de trabalho correto (`AppContext.BaseDirectory`) no boot via `userinit.exe` (evitando `C:\Windows\System32`).
  - Retry automático (até 4 tentativas) na inicialização fria do WebView2 durante o login do Windows, com restauração de emergência do `explorer.exe` em caso de falha.
  - Foco imediato do controle e teclado na Tela de Escolha do Boot (`SetForegroundWindow` + `Activate()` + `_web.Focus()`) sem precisar clicar com o mouse.
  - Ignora a chamada COM `ITaskbarList2` quando a Barra de Tarefas não existe e restaura o **Desktop + Barra de Tarefas reais (`Shell_TrayWnd`)** (em vez de apenas abrir uma pasta do Explorador) ao clicar em *Ir para o Windows*.
  - Corrigida a quebra de linha indesejada em trechos em negrito dentro dos cards de configuração.

---

## [v4.1.1] — 2026-12-25

### 🧠 Gerenciador de Memória Virtual (Pagefile) & 🎮 Otimizador Automático de VRAM / FPS para Recomps
- **🧠 Gerenciador Nativo de Memória Virtual / Commit Charge (`Services/VirtualMemoryService.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - Diagnóstico em tempo real de **Commit Virtual (`Usado / Limite`)**, **Commit Livre**, **Pagefile Ativo** e modo atual do `pagefile.sys` via APIs nativas do Windows (`GlobalMemoryStatusEx`, `GetPerformanceInfo` e Registro).
  - Resolve crashes de "Memória Virtual Insuficiente" (*Commit Limit*) em Recomps pesados (*Larp / VODKA / StivenLVDK*), emuladores e jogos AAA/UE5 com **1 clique** em **`⚙ Sistema → ⚡ Desempenho & FPS`**:
    - **⚡ Recomp Seguro (16–32 GB)**, **🚀 Recomp Pesado (24–48 GB)** e **🪟 Windows Automático**, com seletor de SSD e trava automática de segurança de espaço livre em disco.
- **🎮 Otimizador de VRAM & FPS para Recomps Larp / VODKA / StivenLVDK (`Services/VirtualMemoryService.cs`):**
  - Detecção automática de instalações compatíveis (ou seleção manual de pasta) exibindo resolução, upscaler, `stream_budget`, `VRS`, `Copy-Slab Budget` e GPU/VRAM detectados.
  - Perfis em 1 clique (**✨ Otimizar Qualidade + FPS** e **🚀 Ultra Leve 6–8 GB VRAM**) que aplicam `DLSS/FSR Qualidade`, `vrs_enabled = on`, `LARP_COPY_SLAB_BUDGET = 1`, `LARP_COPY_SLAB_BINS = 1`, otimização de reflexos de água/cabelo/volumétricos e `stream_budget` calibrado para a VRAM da placa — reduzindo ~1,5 a 2,5 GB de VRAM e elevando o FPS sem perda visível de qualidade.
  - **Backup automático 100% reversível** em `backup-lume-antes\` (além do script `restaurar-backup-lume.cmd` e botão **↩ Restaurar Original** direto na interface).
- **📖 Manual Oficial Atualizado (`MANUAL.md`):**
  - Nova seção 8 documentando Memória Virtual (Pagefile) e Otimizador de Recomps.

---

## [v4.1.0] — 2026-12-25

### 🚀 O Maior Salto de um Sistema para PC Windows em Quick Resume + Modo Console OS Real (Estilo Steam Deck) & Manual Oficial
> **Destaque Histórico:** A **v4.1.0** representa **o maior salto já visto em um sistema de console para PC Windows com relação ao Quick Resume** — trazendo pela primeira vez de forma integrada para Desktops e Portáteis Windows (*ROG Ally, Legion Go, MSI Claw, notebooks e PCs gamer*) **Hibernação Real S4 (0% de bateria na mochila) + Pausa Automática 0% CPU + Tela Nativa Sobreposta que aguarda seu controle reconectar antes de despausar o jogo**!

- **⚡ Quick Resume Híbrido para PC & Portáteis Windows (`Services/QuickResumeService.cs`, `Overlay/QuickResumeOverlayForm.cs`, `Native/XInputBridge.cs`, `Program.cs`):**
  - **Hibernação Real S4 (0% de gasto de bateria):** ao acionar **⚡ Quick Resume** pela Barra Rápida (`LB + RB + ▲`), pela Central LUME ou pelo Menu de Energia (`⏻`), o LumeStation salva o checkpoint das horas jogadas, pausa o jogo com segurança (`NtSuspendProcess`) e grava RAM + estado gráfico no SSD via Hibernação S4 do Windows.
  - **Retorno Inteligente com Tela Nativa Sobreposta (`TopMost`) Aguardando Controle:** ao ligar o PC/portátil horas ou dias depois, o jogo **continua pausado com segurança** sob um card translúcido exibido por cima de qualquer jogo em tela cheia. O LumeStation re-escaneia automaticamente o controle (`XInput 1.4` + `XInput 9.1.0` + `WinMM` + `WM_DEVICECHANGE`) — assim que seu controle Bluetooth/USB reconectar, o card acende verde e basta apertar **`Ⓐ` ou `Start`** para despausar, focar o jogo e enviar sinal `WM_DEVICECHANGE` para o jogo reconhecer o controle na hora!
  - **⏸ Pausa Instantânea (0% CPU sem hibernar):** congele qualquer jogo single-player na hora (até jogos sem botão de pausa como *Elden Ring / Dark Souls*) e retome no exato frame.
  - **🛡️ Proteção Anti-Cheat Automática & Segurança:** detecta anti-cheats de kernel (*EasyAntiCheat, BattlEye, Vanguard, EA AntiCheat, RICOCHET, etc.*) e bloqueia automaticamente o congelamento de processo nesses jogos; também descongela automaticamente qualquer jogo caso o LumeStation seja encerrado, e oferece ativação em 1 clique da Hibernação S4 (`powercfg /hibernate on`).
- **🔥 Modo Console OS Real — Substituir Área de Trabalho no Boot (Estilo Steam Deck) (`Services/ConsoleOsService.cs`, `Services/LibraryScanner.cs`, `Program.cs`):**
  - Opção avançada (opt-in, apenas para a conta de usuário atual via `HKCU\...\Winlogon\Shell` — **zero alteração no sistema global nem em dual-boot Win11/Win10**) para ligar o PC **direto no LumeStation sem carregar o `explorer.exe`**, liberando mais RAM e CPU.
  - **🧭 Tela de Escolha no Boot (5s com Controle):** ao ligar em Modo Shell Real, exibe uma tela estilo dual-boot navegável pelo controle ou teclado para escolher entre **🎮 LumeStation (Console OS)** (padrão) ou **🖥 Windows (Área de Trabalho)** — com botão **🧭 Testar Tela Boot** para pré-visualizar sem reiniciar.
  - **🛡 Proteção Tripla Anti-Tela-Preta & Compatibilidade Xbox/UWP sem Explorer:** restaura `explorer.exe` automaticamente ao clicar em *Ir para o Windows* (`Ctrl+Alt+Shift+D`), ao fechar o LumeStation ou em qualquer falha fatal; jogos da Xbox Store / Game Pass agora abrem via COM nativa (`IApplicationActivationManager`) mesmo sem `explorer.exe`.
- **⏻ Menu de Energia Completo & Atalhos de Sistema (`wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - Novo Menu de Energia (`⏻` no topo e Central LUME) 100% navegável pelo controle: **Quick Resume (Hibernar)**, **Ir para o Windows**, **Sair do LumeStation**, **Suspender**, **Reiniciar** e **Desligar PC**, além de atalhos diretos para **📶 Wi-Fi**, **🦷 Bluetooth**, **🔊 Som** e **🖥 Vídeo**.
- **🎮 Novo Atalho Padrão da Barra Superior Rápida: `LB + RB + ▲ (Pad Digital)` (`Native/XInputBridge.cs`, `Services/GlobalHotkeyService.cs`):**
  - Atalho dedicado no D-Pad digital (evita acionamentos acidentais pelo analógico esquerdo durante corridas/ação), mantendo também opções alternativas em *Sistema → Console OS & Controle*.
- **📖 Manual Oficial Interativo (`F1` / `❓`) + Arquivo `MANUAL.md` (`wwwroot/index.html`, `wwwroot/app.js`, `MANUAL.md`, `installer/LumeStation.iss`):**
  - Central de Ajuda evoluída para um **Manual Oficial completo com 9 capítulos e busca em tempo real**, cobrindo Quick Resume, Modo OS Real, 3 Botões do Topo, Atalhos, Live Automática, Jogo Remoto, Consoles/BIOS, Capas e Horas Jogadas + guia rápido integrado no assistente **LUMI** e arquivo `MANUAL.md` incluso no Instalador e no Portable.

---

## [v4.0.3] — 2026-12-24

### Live Inteligente (Título/Jogo/Specs Automáticos), Abas Reorganizadas, Consoles com Logos Oficiais, Capas Web/Google & Horas Jogadas Oficiais
- **🤖 Automação de Metadados da Live (`Services/LiveBroadcastService.cs`, `BroadcastAccountForm.cs`, `Program.cs`, `wwwroot/app.js`):**
  - Preenchimento automático de **Título**, **Jogo/Categoria** e **Descrição** no painel integrado da plataforma (YouTube Studio, Twitch Stream Manager, Kick, Facebook) ao iniciar a transmissão ou ao trocar de jogo no meio da live.
  - Modelo de título configurável (`{jogo} | Ao vivo no LumeStation!`), inserção automática da **configuração do PC** (CPU, GPU, RAM, Windows) e assinatura oficial (`Transmissão feita com LumeStation` + link GitHub).
  - Botão **Iniciar Transmissão em Azul**, **Encerrar Transmissão em Vermelho** e indicador `AO VIVO` no cabeçalho exibindo exatamente quais plataformas estão no ar (incluindo Multistream).
- **🧭 Reorganização Completa dos Menus & Abas (`wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/i18n.js`):**
  - Unificação de *Consoles* e *Recomps* na aba **`Console / Recomp`** com sub-abas internas (`🕹 Consoles & Emuladores` e `⚡ Recomps & Ports Nativos`).
  - **`Troféus`** renomeado para **`Perfil`**; **`Transmitir`** abrindo direto em **`🔴 Live / Broadcast`**; **`⚙ Sistema`** dividido em 5 sub-abas limpas (`Aparência & Idioma`, `Desempenho & FPS`, `Console OS & Controle`, `Saves, Nuvem & Saúde`, `Hardware & Créditos`).
- **🕹 Cards dos Consoles Compactos com Logos Oficiais (`wwwroot/app.js`, `wwwroot/styles.css`):**
  - Cards reduzidos e mais delicados com botões em grade compacta de 2 colunas e **logos vetoriais oficiais** em SVG para todos os 13 sistemas (PS2, PS1, PS3, PSP, PS Vita, GameCube/Wii, Wii U, 3DS, NDS, Xbox 360, Xbox, Switch e RetroArch).
- **🎨 Capas Ausentes (Loja Original → Miniaturas Web/Google) & Epic "✓ Resgatado" (`Services/SteamGridDbService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Adicionado catálogo oficial da **Epic Games Store** e cascata priorizando a loja original do jogo antes de abrir automaticamente uma **janelinha compacta com miniaturas da Web/Google** para escolher capas não encontradas.
  - Botão **Grátis da Semana (Epic)** muda automaticamente para **`✓ Resgatado`** após o resgate ou quando o jogo já consta na biblioteca Epic.
- **⏱ Horas Jogadas Corrigidas + Importação das Lojas & Saves (`Services/PlaytimeStatsService.cs`, `Services/LibraryScanner.cs`, `Program.cs`):**
  - Importação automática das horas oficiais da **Steam (`localconfig.vdf`)**, emuladores (**PCSX2** `playtime.dat`, **RetroArch** `.lrtl`) e arquivos de **save de Recomps/jogos locais** que armazenam tempo jogado, além de checkpoint automático de sessões ao vivo a cada 45s e detecção aprimorada de jogos UWP/Xbox/launchers.

---

## [v4.0.2] — 2026-12-23

### Buscador Multi-Fonte de Capas (SteamGridDB + Libretro + GOG + XBOX + Steam + RAWG), Filtro "Adquiridos Recentemente" & Loja XBOX
- **🎨 Motor Multi-Fonte de Capas & Fundos (`Services/SteamGridDbService.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Mantido **SteamGridDB v2** e adicionadas novas fontes integradas em cascata e selecionáveis no modal de capas:
    - **🕹 Libretro Thumbnails CDN** (sem chave API — boxarts oficiais e screenshots para PS1, PS2, PS3, PSP, Vita, N64, SNES, NES, GameCube, Wii, Wii U, GBA, NDS, 3DS, Xbox e Recomps).
    - **🟣 GOG Catalog API** (sem chave API — capas verticais e fundos widescreen HD de jogos PC e clássicos).
    - **🟢 Microsoft / XBOX DisplayCatalog** (sem chave API — pôsteres `2:3` e `SuperHeroArt 16:9` oficiais).
    - **🎮 Steam Store CDN** (sem chave API) + **🖼 RAWG.io** (chave gratuita opcional em Configurações).
  - O botão **✨ Baixar Capas Ausentes** agora usa toda a cascata multi-fonte automaticamente.
- **🆕 Filtro "Adquiridos Recentemente" na Biblioteca e em Lojas (`Services/StoreAccountsService.cs`, `Services/LibraryScanner.cs`, `wwwroot/app.js`):**
  - Rastreamento automático `AcquiredAt` (preservando a ordem das compras/resgates recentes e datas locais) com filtro **`🆕 Adquiridos Recentemente`** combinável com qualquer loja na Biblioteca e dentro da aba **Lojas → Minhas Contas & Biblioteca**.
- **🟢 Loja renomeada para `XBOX`:**
  - Etiqueta da loja unificada como **`XBOX`** na Biblioteca, Lojas, filtros e janela de loja integrada.

---

## [v4.0.1] — 2026-12-23

### Nova Skin Lume (Visual Editorial Crimson Velvet + Rail Lateral de Ícones)
- **✨ Redesign Completo da Skin `Lume` (`wwwroot/index.html`, `wwwroot/styles.css`, `wwwroot/app.js`):**
  - **Atmosfera Crimson / Plum Velvet:** fundo radial cinematográfico em degradê vinho/ameixa noturno com destaques rubi (`#ff2e4c`).
  - **Barra Lateral Esquerda de Ícones (`#lume-rail`):** rail fixa minimalista de `68px` presente em todas as abas (com círculo branco sólido + indicador lateral rubi no item ativo, busca rápida, adicionar jogo e configurações no rodapé), deixando o topo ultra-limpo.
  - **Carrossel Hero Editorial com Colagem Inclinada 3D:** banner largo rotativo (troca automática + dots clicáveis) com colagem inclinada em 3D montada dinamicamente com as capas reais da biblioteca do usuário.
  - **Fileiras Editoriais com Barrinha Rubi & 3 Estilos de Cards:** **Continuar jogando** (cards poster `2:3` + atalhos rápidos), **Destaques** (cards cinematográficos `16:9`), **Mais jogados** (ranking **`#1`, `#2`, `#3`...** + pílula de tempo jogado + atalho para *Meus Números*), **Grátis da Semana (Epic)** e **Na sua biblioteca**, com navegação 100% compatível com Controle e Big Picture.

---

## [v4.0.0] — 2026-12-23

### Mega Atualização Console OS 4.0 — Skin XMB, Mascote LUMI, Galeria & Estatísticas, Auto-Instalador de Emuladores, Mods, Saves, Crash Doctor, Cloud Sync & Multi-Idioma
- **🌊 Nova Skin / Modo XMB (PS3 / PSP) (`wwwroot/app.js`, `wwwroot/styles.css`, `Services/SettingsStore.cs`):**
  - Fita animada em 3 camadas no Canvas, navegação cruzada horizontal (categorias) × vertical (jogos), efeitos sonoros vítreos exclusivos e áudio ambiente harmônico opcional.
- **✨ Animações Console Vivo, Cortinas de Transição & Refinamento Visual das Skins:**
  - Transições direcionais entre abas, entrada em cascata das capas, cortina de lançamento e cortina de boas-vindas de 3s (*"Bem-vindo de volta ao LumeStation"*) ao encerrar partidas.
  - Ajustes visuais completos nas skins **Big Picture** (elevada acima das barras inferiores), **Shelf 3D** (CoverFlow circular simétrico com último jogo centralizado e painel de detalhes no deck central) e **Xbox Series** (capas quadradas com brilho animado pulsante na borda).
  - Correção da versão dinâmica na tela de boot BIOS e retorno direto ao Welcome Hub ao trocar skins.
- **🤖 Assistente de Boas-Vindas (4 Passos) com Mascote Interativo `LUMI`:**
  - Guia interativo inicial (opção de pular a qualquer momento) com escolha de skin, varredura de bibliotecas/lojas e teste de controle ao vivo reagindo aos botões apertados.
- **🎁 Widget "Grátis da Semana" (Epic Games Oficial):**
  - Exibe na tela inicial os jogos gratuitos atuais e próximos da Epic Games Store com capas HD e resgate em 1 clique.
- **📸 Captura de Tela (Screenshot) + Galeria Integrada (`Services/ScreenshotService.cs`):**
  - Captura PNG na resolução nativa via **`Ctrl + Shift + S`**, **`Guide + RB`** ou botão **`📸 Captura`** na Barra Rápida (ocultando o overlay automaticamente antes do print), com sub-aba **📸 Galeria** e Lightbox em tela cheia dentro de **Troféus**.
- **📊 Painel "Meus Números" (`Services/PlaytimeStatsService.cs`):**
  - Rastreamento automático de sessões por perfil, horas totais, **Top 10 jogos mais jogados**, distribuição por plataforma e histórico recente na aba **Troféus → 📊 Meus Números**.
- **🖼 Fichas Completas no Botão `X` & 🎮 Exportar Atalhos para a Steam (`Services/GameSynopsisService.cs`, `Services/SteamShortcutService.cs`):**
  - Fichas enriquecidas com **Metacritic**, **Publisher** e carrossel de até **6 Screenshots HD** clicáveis.
  - Exportação nativa em 1 clique de jogos PC locais, Recomps e ROMs de emuladores para o `shortcuts.vdf` da Steam (com backup `.lume.bak`, CRC32 AppID oficial e capas em `config\grid\`).
- **🕹 Auto-Instalador / Auto-Updater Oficial de 13 Emuladores + Verificador de BIOS (`Services/EmulatorInstallerService.cs`, `Services/EmulatorService.cs`):**
  - Suporte para **PCSX2, DuckStation, RPCS3, PPSSPP, Vita3K, Dolphin, Cemu, Azahar 3DS, melonDS, Xenia Canary, xemu, Ryujinx/Switch e RetroArch** com instalação oficial em 1 clique (mediante confirmação do usuário), suporte `.zip`/`.7z` e verificador automático de BIOS/Firmware.
- **🧩 Gerenciador de Mods, Texturas HD & Parâmetros de Execução por Jogo (`Services/GameModsService.cs`):**
  - Launch Options personalizados por jogo, importação de mods/texturas HD e ativação/desativação segura sem exclusão de arquivos direto na ficha do jogo (botão `X`).
- **🩺 Auto-Updater SHA-256 + Rollback Automático + Crash Doctor (`Services/AutoUpdateService.cs`, `Services/CrashDoctorService.cs`):**
  - Validação obrigatória de integridade **SHA-256** antes de aplicar atualizações, backup automático `_lume_rollback\` com restauração automática caso o novo build falhe ao iniciar, e painel **🩺 Crash Doctor** em **Sistema** (verifica Visual C++, DirectX, Vulkan, WebView2, BIOS ausentes e executáveis/ROMs quebrados).
- **💾 Backup Automático Versionado de Saves + Restauração em 1 Clique (`Services/SaveBackupService.cs`):**
  - Backups automáticos pós-sessão (até 10 versões `.zip` por jogo com deduplicação) e restauração segura com snapshot automático `Pré-Restauração`.
- **☁ Sincronização na Nuvem Opcional (`Services/CloudSyncService.cs`):**
  - **Modo Convidado** (padrão local), **Pasta Nuvem** (Google Drive Desktop / OneDrive zero-setup) e **Google Drive API (OAuth2 PKCE escopo `drive.file`)** — sincronizando preferências, estatísticas, mods e backups de saves sem nunca enviar senhas ou cookies.
- **🌐 Multi-Idioma Instantâneo (`wwwroot/i18n.js`):**
  - Alternância em tempo real entre **Português (BR)**, **English (US)** e **Español (ES)**.
- **📚 Filtro Combinado na Biblioteca (`Status × Plataforma`) & Xbox Game Pass Unificado:**
  - Combine **`☁ Para Instalar`** (ou **`✓ Instalados`** / **`♥ Favoritos`**) com qualquer plataforma (**Steam, Xbox Game Pass, Epic, GOG, Prime, EA**, etc.) com contadores ao vivo e barrinha dedicada de plataformas.

---

## [v3.1.5] — 2026-12-20

### Layout Auto-Adaptativo por Resolução, Controle 100% na Biblioteca, Captura Automática Epic/GOG, YouTube PIP Cinema & Beta Testers
- **🖥 Detecção Automática de Resolução & Zoom Proporcional das Capas (`wwwroot/app.js`, `wwwroot/styles.css`):**
  - Novo motor responsivo que detecta automaticamente resolução, proporção e escala DPI da tela (`Ultrawide 21:9`, `16:9 1080p/1440p`, `Compact HD 1366×768 / 1536×864 / 1600×900 / 1280×800` e `Narrow / 4:3`).
  - Ajusta automaticamente o **zoom das capas (`--card-w` / `--card-h`)** e a **barra superior fluida** para que menus, botões e capas nunca quebrem nem fiquem desproporcionais em monitores não-widescreen ou notebooks!
- **🕹 Navegação 100% por Controle na Biblioteca & Cabeçalho (`wwwroot/app.js`):**
  - Motor espacial 2D atualizado com suporte por fileiras: usando **Analógico Esquerdo ou D-Pad (`▲`)**, o foco agora sobe suavemente dos cards → filtros → busca → ações rápidas (`+ Emulador / + Recomp / + .exe / ✨ Capas`) → **faixa superior de lojas (`.orbit-store-pill`)** → **barra de abas principal**, sem precisar usar o analógico direito como mouse!
- **📦 Detecção Local Automática + Captura Automática de JSON para Epic, GOG & Heroic (`Services/LibraryScanner.cs`, `Services/StoreAccountsService.cs`, `StoreLoginForm.cs`, `Program.cs`):**
  - **Auto-detecção no boot:** lê automaticamente `catcache.bin`, `LauncherInstalled.dat`, `galaxy-2.0.db`, arquivos `goggame-*.info` em todos os discos e caches do **Heroic Games Launcher / Legendary**, além do botão rápido **`↻`** também para o **GOG**.
  - **Captura automática no login web:** ao fazer login na **Epic**, **GOG** ou **Steam**, o LumeStation agora captura o JSON da biblioteca **automaticamente** (com envio de `x-xsrf-token` na Epic e auto-paginação), sem precisar copiar/colar JSON manualmente.
  - **Conexão direta na Biblioteca:** clicar em qualquer loja zerada na Biblioteca exibe na hora os botões **`🔑 Conectar e Sincronizar`** e **`↻ Detectar Cache Local`**.
- **🎬 Cinema Automático no YouTube PIP (`PipPlayerForm.cs`):**
  - Ao abrir qualquer vídeo ou live do YouTube (`/watch` ou `/live/`) no PIP, o cabeçalho (`Premium BR`, busca, botão `+ Criar`), comentários e barra de rolagem são ocultados automaticamente — exibindo apenas o vídeo puro preenchendo 100% da janela PIP (restaurando a busca ao voltar com `←`).
- **⏻ Botão Sair Direto na Tela Inicial & 🏆 Hall da Fama dos Beta Testers (`wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - Novo botão **`⏻`** de acesso rápido para sair do LumeStation direto no topo da tela inicial.
  - Novo painel de **Agradecimentos Especiais aos Beta Testers** em **Sistema / Configurações**: **JuniorThrash**, **Edu_Barros**, **~[R]afa[XSS]**, **Manobiro** e **MasterDee**!

---

## [v3.1.4] — 2026-12-18

### Sincronização Completa da Biblioteca Xbox PC / Game Pass (+600 Jogos com Capas HD & Instalação Direta)
- **🟢 Catálogo Oficial Xbox PC / Game Pass + EA Play PC (`Services/StoreAccountsService.cs`):**
  - Integração direta com as APIs oficiais da Microsoft (`catalog.gamepass.com` + `displaycatalog.mp.microsoft.com`) com cache local persistente (`Data\xbox-catalog-cache.json`), carregando **+600 jogos** do **PC Game Pass** e **EA Play PC** em ~3s (**0,3s** nas atualizações seguintes) com **capas HD oficiais** (`Poster` / `SuperHeroArt`).
- **📡 Captura Passiva + Auto-Scroll na Janela de Login Xbox (`StoreLoginForm.cs`):**
  - Ativada a interceptação passiva de respostas JSON (`displaycatalog`, `catalog.gamepass`, `collections`, `xboxlive`, `xboxservices`) e leitura automática com rolagem da grade virtualizada **Meus jogos** em `xbox.com/play`, capturando também os seus jogos comprados (*De propriedade*) e sua Gamertag real.
- **⬇ Instalação Direta no App Xbox + Deduplicação Inteligente (`Services/LibraryScanner.cs`):**
  - Clicar em **Instalar** em qualquer jogo do Xbox agora abre diretamente a página exata do jogo no **App Xbox do Windows** (`msxbox://game/?productId=...`), com fallback automático para a **Microsoft Store** (`ms-windows-store://pdp/?productid=...`).
  - Deduplicação por plataforma + título normalizado evita duplicar jogos do Xbox que já estão instalados no PC.
- **↻ Botão de Sincronização Rápida no Card Xbox (`Program.cs`, `wwwroot/app.js`):**
  - Adicionado botão **`↻`** no card **Xbox PC / Game Pass** em **Lojas → Minhas Contas & Biblioteca** para atualizar o catálogo em 1 clique.

---

## [v3.1.3] — 2026-12-17

### Multistream Simultâneo, MFG Invisível, Seletor x2/x3/x4 na Barra Superior & Layout Ultrawide
- **📡 Multistream Simultâneo Pré-Configurável (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Nova seção **Multistream Simultâneo (YouTube + Twitch + Kick + Facebook + Instagram + RTMP)** na aba **Transmitir → Live**: marque as plataformas desejadas (com indicador ao vivo `● Chave pronta` reutilizando suas chaves já salvas) e deixe tudo pré-configurado.
  - Ao iniciar a live, o LumeStation codifica **apenas 1 vez na GPU** (0% de peso extra no jogo) e distribui simultaneamente para todas as plataformas marcadas via relay local zero-copy (`-c copy -f tee` com `onfail=ignore`, funcionando tanto no **Motor OBS Zero-Copy GPU** quanto no motor FFmpeg).
- **👻 Ativação Silenciosa/Invisível do MFG Super Motion (`Services/FrameGenService.cs`):**
  - Ativar o Gerador de Quadros pelo atalho **`Ctrl+Shift+F`**, pelo botão **`⚡ FPS Gen`** no topo ou pela **Barra Rápida Gamer** agora abre o **MFG Super Motion** em segundo plano ocultando automaticamente a janela dele (`SW_HIDE`) — sem abrir tela na frente do jogo! Clicar em **`▶ Abrir App`** na aba Sistema restaura a janela normalmente.
- **⚡ Seletor `x2 / x3 / x4` Direto na Barra Rápida Gamer & Topo (`Overlay/QuickAccessOverlayForm.cs`, `Program.cs`, `wwwroot/app.js`):**
  - Alterne o multiplicador **`x2 → x3 → x4`** do MFG Super Motion em tempo real direto no bloco **Frame Gen (`MFG x2 ▾`)** da Barra Superior via **Botão Direito do Mouse**, **Clique na metade inferior (`MFG x2 ▾`)** ou **Controle (`▲`/`▼` ou `Y` enquanto focado)** — além de **Clique Direito** no botão **`⚡ FPS Gen`** da barra superior na Tela Inicial!
- **🖥 Layout Largo (Full-Width) na Aba Sistema (`wwwroot/styles.css`, `wwwroot/index.html`):**
  - Corrigido o grid da aba **Sistema** em monitores Ultrawide (`21:9` / `3440×1440`) para que os blocos **Ficha Técnica do Hardware** e **Aparência, Skins, FPS & Modo Jogo** aproveitem 100% da largura com sub-grid interno em 2 colunas, seguindo o mesmo padrão visual largo e limpo dos painéis **Gerador de Quadros**, **Limpeza de RAM** e **Modo Console OS**.

---

## [v3.1.2] — 2026-12-16

### Correção de Restauração do Modo Jogo
- **🛡 Correção do erro `WidgetBoard.exe — VCRUNTIME140_1_APP.dll não encontrado` (`Services/GameModeService.cs`):**
  - Ao desativar o **Modo Jogo** ou fechar o LumeStation, o restaurador agora ignora executáveis MSIX/UWP residentes em `WindowsApps\` e `SystemApps\` (`WidgetBoard`, `Widgets`, `PhoneExperienceHost`, `SearchHost`, etc.), pois esses pacotes precisam ser reabertos nativamente pelo próprio Windows dentro de seu container (mantendo o relançamento normal de todos os apps Win32 tradicionais como OneDrive, Wallpaper Engine, etc.).

---

## [v3.1.1] — 2026-12-16

### Acesso Rápido na Tela Inicial
- **⚡ Botões **`🎮 Modo OS`** e **`⚡ FPS Gen`** ao lado de **`🚀 Modo Jogo`** (`wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - Novos botões de 1 clique no topo da tela inicial (e na Central LumeStation `Tab`/`Guide`) com indicadores luminosos ao vivo: **`🎮 Modo OS`** (ciano quando ativo) e **`⚡ FPS Gen`** (roxo exibindo `x2/x3/x4` quando ativo, ou instalando o MFG Super Motion em 1 clique).

---

## [v3.1.0] — 2026-12-16 (Console OS Edition)

### 1. Modo Console OS, Barra Superior Rápida & Atalhos Globais Configuráveis
- **🎮 Barra Superior Rápida Sobreposta estilo Xbox Game Bar (`Overlay/QuickAccessOverlayForm.cs`):**
  - Abre com animação suave no topo da tela por cima de qualquer jogo (sem roubar foco nem minimizar) com **1 toque no botão `Guide` do controle** ou pelo atalho configurável **`Ctrl + Shift + G`**.
  - Navegação total por **Controle (`◀ ▶` / `LB RB` + `Ⓐ` confirmar + `Ⓑ` fechar)** ou **Mouse**, exibindo em tempo real **Live**, **Gravação**, **Modo Jogo**, **FPS HUD**, **Frame Gen (MFG)**, **Limpar RAM**, **Música**, **PIP Ghost**, **LumeStation**, **Fechar Jogo** e **Área de Trabalho do Windows**.
- **⌨ Central de Atalhos Globais 100% Configuráveis (`Services/GlobalHotkeyService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - 11 atalhos globais Win32 (`RegisterHotKey`, 0% CPU, compatível com anti-cheats) configuráveis com gravador interativo na aba **Sistema**, detecção de conflitos em tempo real e retorno seguro de emergência ao Windows (**`Ctrl + Alt + Shift + D`**).
- **🖥 Modo Console OS (`Services/ConsoleOsService.cs`):**
  - Foco total em Big Picture tela cheia acima da barra do Windows, **Iniciar com o Windows** (`--console-os`), **Ativar Modo Jogo no Boot** e **Voltar automaticamente ao Console ao fechar um jogo**.

### 2. Otimizador Interno de RAM (Standby List / ISLC) & Limpador de Cache + Modo Jogo Extremo
- **🧹 Otimizador Interno Nativo (`Services/SystemOptimizerService.cs`):**
  - Telemetria real de RAM e **Standby/System Cache**, limpeza de Working Sets + **purga da Standby Memory List do Windows** (técnica ISLC via `NtSetSystemInformation`), **Auto-ISLC configurável em segundo plano** e **Limpador Seguro de Cache** em 6 categorias (`%TEMP%`, `Windows\Temp`, CrashDumps/WER, Cache HTTP do LumeStation sem apagar logins, Lixeira opcional e Shader Cache GPU separado com aviso).
- **🔥 Modo Jogo Extremo 100% Reversível (`Services/GameModeService.cs`):**
  - Perfis **`⚖ Equilibrado`** e **`🔥 Extremo (Agressivo)`** com opções de fechar navegadores, purgar Standby RAM ao ativar, **suspender `explorer.exe`** (restaurado automaticamente ao sair ou em `Ctrl+Alt+Shift+D`, com recuperação *crash-safe*), pausar serviços extras (`wuauserv`, `BITS`, `DoSvc`, `Themes` como Admin) e **lista customizada de processos** protegida por whitelist blindada de anti-cheats e OBS/Apollo.

### 3. Gerador de Quadros Embutido — MFG Super Motion
- **⚡ Integração Oficial NODIX-TECH MFG SUPER MOTION (`Services/FrameGenService.cs`):**
  - Instalação oficial em 1 clique com consentimento direto do GitHub (sem redistribuir binários, respeitando a licença PolyForm Strict) ou localização manual do `.exe`.
  - Sincronização direta com `preferences.json` oficial: **Motor (`SMAI` / `SMFG` / `DLSS MFG` / `XeSS MFG`)**, **Multiplicador (`x2` / `x3` / `x4`)**, **Upscaler (`SMSR` / `FSR` / `Anime4K`)**, **API (`WGC` / `DXGI`)**, **Baixa Latência** e **VRR**.
  - **Ativação ao vivo dentro do jogo** pelo atalho global **`Ctrl + Shift + F`** ou pela **Barra Superior**, além de **⚡ Frame Gen Automático por jogo** direto na Ficha do Jogo (botão **X**)!

---

## [v3.0.4] — 2026-12-16

### Motor Estúdio OBS Embutido (Zero-Copy GPU) — 60 FPS Cravados sem Travadas
- **🎬 OBS Studio Portable Absorvido Invisivelmente no LumeStation (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Integrado o motor **OBS Studio Portable oficial** (`Data\tools\obs\`, 100% isolado via `portable_mode.txt`, sem instalador nem popups) diretamente no **Modo Console Integrado** e na **Gravação Local**, controlado de forma transparente via **OBS WebSocket v5** (porta dedicada `4458`)!
  - **100% Zero-Copy dentro da VRAM da GPU:** captura jogos DirectX/Vulkan em tela cheia (`game_capture` automático) e área de trabalho (`monitor_capture` WGC com vinculação dinâmica automática ao monitor principal), aplica conversão **Ultrawide 21:9 → 16:9 com bordas pretas** por shader na própria GPU (zero achatamento!) e codifica em **NVENC / AMF / QuickSync** sem copiar quadros pela RAM/CPU — eliminando definitivamente as travadas em `1080p60` e `1440p60`!
  - **Instalação 1-Clique com Consentimento:** baixa o `.zip` portátil oficial do OBS no GitHub, extrai em `Data\tools\obs`, gera automaticamente perfil, cenas (`LumeStation Gameplay`), áudio **WASAPI Sistema + Microfone** sincronizado ao vivo com os sliders do LumeStation e encerra o processo automaticamente quando a live/gravação termina ou o app fecha.
  - **💡 Aviso Inteligente na Interface:** dica clara nas abas de **Live** e **Gravação** orientando o usuário a escolher o **Motor Estúdio OBS Embutido (Zero-Copy GPU)** caso a transmissão ou gravação apresente engasgos, com botão rápido **`⚡ Usar Motor OBS`** quando outro motor estiver ativo.
  - **Motores Alternativos Preservados:** mantém `WGC Nativo` (`Services/WgcScreenCapture.cs`), `DXGI (ddagrab)` e `GDI` disponíveis no seletor de Motor de Captura.

---

## [v3.0.3] — 2026-12-14

### Novidades
- **⏹ Encerrar Qualquer Jogo Direto pelo LumeStation (`Services/LibraryScanner.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Detecção universal do executável real em execução para jogos **Steam, Xbox PC/Game Pass, Epic Games, GOG, EA App, Prime Gaming, Emuladores, Recomps e jogos manuais** (via PID, pasta de instalação com `QueryFullProcessImageName` e catálogo de emuladores — sem nunca fechar launchers nem o LumeStation).
  - Novo botão **`■ Encerrar`** direto no indicador `Jogando` no topo da tela e controles completos na **Central LumeStation (`Tab` ou botão `Guide` do controle)**: **`▶ Voltar ao Jogo`** e **`⏹ Encerrar Jogo`** (envia fechamento gracioso `WM_CLOSE` para salvar progresso e só força o encerramento da árvore de processos se o jogo não responder).
- **🔑 Conectar Conta, Captura Automática de Chave & Auto-Configuração por Serviço de Transmissão (`BroadcastAccountForm.cs`, `Services/LiveBroadcastService.cs`, `Program.cs`, `wwwroot/app.js`):**
  - Novo botão **`🔑 Conectar Conta & Capturar Chave`** para **YouTube Live, Twitch, Kick, Facebook Gaming e Instagram Live**: abre o painel oficial dentro do LumeStation (com login salvo no perfil e suporte a Google/2FA), detecta e captura automaticamente a **Chave de Transmissão e URL RTMP** (pelo DOM/Shadow DOM ou ao clicar em Copiar) e já aplica automaticamente a melhor configuração para o seu PC e para aquela plataforma!
  - **Chaves salvas separadamente por serviço** (`PlatformStreamKeys` / `PlatformServerUrls`) com indicador verde **`●`** nas plataformas conectadas — trocar entre YouTube, Twitch e Kick nunca mais apaga a chave anterior!
  - Novos botões **`📺 Painel ao Vivo`** (abre o YouTube Studio / Twitch Dashboard para ver preview e chat) e **`🩺 Testar`** (valida a conexão RTMP em 2 segundos antes de entrar ao vivo).

### Correções Críticas de Gravação & Live
- **🎥 Correção Definitiva de Tela Congelada na Gravação / Live em Jogos Tela Cheia (`Services/LiveBroadcastService.cs`, `Services/WasapiLoopbackCapture.cs`):**
  - Adicionado seletor **`Motor de Captura`** (tanto na Live quanto na Gravação): **`🛡 Padrão Seguro (GDI — Nunca congela em Tela Cheia)`** como padrão (evitando congelamento do `ddagrab` quando jogos DirectX entram em Tela Cheia Exclusiva) e **`⚡ DXGI GPU 60 FPS`** para jogos em **Janela Sem Bordas (Borderless)**.
  - Corrigido gargalo de ritmo (`0.62x`) no `WasapiLoopbackCapture` usando `timeBeginPeriod(1)` + compensação exata de silêncio até 100ms, garantindo velocidade **`1.00x`** estável sem travar o FFmpeg nem gerar buffering no YouTube!

---

## [v3.0.2] — 2026-12-13

### Correções & Otimizações de Live / Gravação (Anti-Engasgo 60 FPS Reais)
- **⚡ Motor de Captura Atualizado para DXGI Desktop Duplication GPU (`ddagrab`) (`Services/LiveBroadcastService.cs`):**
  - Substituída a captura primária `gdigrab` (CPU GDI, que gargalava em ~18–26 FPS e engasgava quando jogos 3D DirectX/Vulkan entravam em partida em monitores ultrawide `3440×1440`) por **`ddagrab` via DXGI Desktop Duplication na GPU** (a mesma API do OBS Studio!) — saltando para **60.0 FPS cravados** com ~5% de CPU (com fallback automático para `gdigrab` em PCs sem suporte a DXGI).
  - Adicionado **`-fps_mode cfr -r {fps}`** e **`-max_muxing_queue_size 2048`** garantindo framerate constante (desbloqueando `1080p60` suave no YouTube/Twitch sem engasgos).
  - Ajustado NVENC para transmissão (`-rc cbr -rc-lookahead 0 -spatial-aq 1 -bufsize {kbps}k`, presets `p4/p5 -tune ll`) e prioridade automática **`AboveNormal`** no processo FFmpeg para nunca disputar CPU/fila com o jogo.
- **🔊 Sincronização Anti-Drift para Lives Longas (`Services/WasapiLoopbackCapture.cs`, `Services/LiveBroadcastService.cs`):**
  - Adicionado `aresample=async=1000:min_hard_comp=0.100:first_pts=0` no mixer de áudio e re-ancoragem contínua do relógio de silêncio no `WasapiLoopbackCapture`, eliminando dessincronização e engasgos após vários minutos de transmissão.

---

## [v3.0.1] — 2026-12-13

### Novidades & Correções
- **🖥 Correção do Modo Big Picture acima da Barra de Tarefas do Windows (`Program.cs`):**
  - Corrigida a ordem de entrada em tela cheia sem bordas (`WindowState = Normal` antes de `FormBorderStyle.None`) com posicionamento Win32 `SetWindowPos(HWND_TOP)` e registro nativo no Shell via **`ITaskbarList2.MarkFullscreenWindow(Handle, true)`** (reforçado em `Shown` e `Activated`). Agora o Modo Big Picture ocupa **100% da tela física cobrindo totalmente a barra do Windows**, sem cortar a barra de atalhos inferior (e mantendo PiP e Player Flutuante por cima!).
- **🎮 Mouse Nativo no Analógico Direito para Navegação Full Controle (`Native/XInputBridge.cs`, `Program.cs`, `wwwroot/app.js`):**
  - **Analógico Direito (`RS`)**: move o ponteiro do mouse a 60Hz com curva quadrática suave (precisão em toques leves, velocidade rápida em monitores ultrawide/4K), exibindo o cursor automaticamente mesmo no Modo Big Picture.
  - **Clique no Analógico Direito (`R3`) ou Gatilho Direito (`RT`)**: clique esquerdo (com suporte a segurar/arrastar sliders, players e janelas).
  - **Gatilho Esquerdo (`LT`)**: clique direito (abre menus de contexto dos jogos — trocar capa, abrir pasta, renomear, estojo 3D — 100% pelo controle!).
  - **Segurar `L3` + Analógico Direito Cima/Baixo**: rolagem suave (scroll do mouse).
  - **Proteção total em jogos:** o mouse virtual só atua enquanto o LumeStation (ou suas janelas de Streamings/Lojas/PiP) está em primeiro plano — nunca interfere dentro dos jogos!

---

## [v3.0.0] — 2026-12-13 — BIG PICTURE EDITION

### Novidades Principais
- **🎮 Modo Big Picture Global Universal para TODAS as Skins (`Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - **Alternância instantânea Modo Desktop ↔ Modo Big Picture:** botão dedicado **`🎮 Big Picture`** no cabeçalho, atalho **`Alt + Enter`** e acesso na Central Rápida — entra e sai de **tela cheia sem bordas (Borderless Fullscreen)** com escala de TV 10-foot, **barras de rolagem ocultas** e **ocultação automática do cursor do mouse** após 2,4s de inatividade ou ao usar o controle.
  - **Motor Real de Navegação Espacial 2D (D-Pad / Analógico / Setas):** navegação geométrica inteligente (Cima / Baixo / Esquerda / Direita) entre cards, menus, filtros e modais em todas as telas, com **destaque visual adaptado à skin ativa** (brilho azul/branco PS5, aura verde Xbox, moldura pulsante ciano Switch, neon verde Orbit).
  - **Mapeamento Padrão de Console + Barra de Atalhos Dinâmica:** Confirmar (`A/✕`), Voltar (`B/○`), Detalhes + Sinopse (`X/□`), Trocar Abas (`LB/RB` ou `L1/R1`), Menu Rápido (`Start/Options`), Seletor de Skins (`Select/View` ou `Y` no Big Picture) — com barra inferior que adapta automaticamente os ícones dos botões para PS5, Xbox ou Switch!
  - **Seletor Rápido de Skins em Tempo Real com Preservação de Foco (`#bp-skin-switcher`):** navegue com `◀ ▶` entre **PS5, Orbit, Xbox Series, Nintendo Switch, LUME Hub, Shelf 3D, Sidebar e Cinema** com pré-visualização ao vivo e **mantendo o foco exatamente no jogo selecionado**!
  - **Motor de Efeitos Sonoros por Skin + Sistema de Hooks (`SFX` / `window.LumeSfxHooks`):** perfis sonoros Web Audio dedicados para **PS5** (cristalino), **Xbox** (grave tátil), **Switch** (clique ágil estilo marimba) e **Orbit** (synth futurista), com ganchos extensíveis para `move`, `confirm`, `back`, `tab`, `drawer`, `skinSwitch`, `bigPictureEnter` e `bigPictureExit`.
- **📺 Novo IPTV Cinema com Categorias na Vertical, Auto-Carregamento & Favoritos (`Services/IptvService.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - **Carregamento automático da última lista escolhida:** ao iniciar o LumeStation, a última lista IPTV selecionada é carregada automaticamente em segundo plano; com múltiplas listas cadastradas, o seletor no topo permite trocar quando quiser e memoriza a última escolhida.
  - **Tela inicial **`📺 IPTV`** (estilo Cinema):** banners em destaque, **Continuar assistindo** para filmes e episódios de séries retomando exatamente de onde parou (salvando também ao fechar o player), **Top 10 Filmes**, **Top 10 Séries** e **Ao vivo em destaque**.
  - **Categorias na vertical com TODAS as divisões da lista:** barra lateral esquerda com busca de categorias, atalhos (**`★ Favoritos`**, **`🕒 Recentes`**, **`⊞ Todos`**) e **100% das divisões presentes na lista** com contagem exata de itens (sem limite artificial), exibindo lista de canais estilizada em **Ao vivo** e grade de pôsteres em **Filmes** e **Séries**.
  - **Favoritos (`★`) & `🔖 Minha lista` ordenada:** estrela de favorito em todos os canais, filmes e séries; a aba **Minha lista** agrupa todos os favoritos na ordem **`📡 Ao vivo` → `🎬 Filmes` → `📺 Séries`**.
  - **Agrupamento automático de Séries em listas M3U/M3U8:** episódios como `Doctor Who S01E01..S04E06` e `Os Simpsons S01 E01..S38` são agrupados em **1 único card por série** (`X temp · Y ep`); ao clicar, abre o modal estilo Cinema com botão **`▶ Assistir` / `▶ Continuar`**, **`★ Favorito`**, seletor horizontal de temporadas (**`T1` `T2` `T3`...**) e lista limpa de episódios com miniatura e **`🪟 PIP`**!
- **🪟 PiP Sempre por Cima dos Jogos (`PipPlayerForm.cs`):**
  - Reforço nativo Win32 (`WS_EX_TOPMOST` + `WS_EX_TOOLWINDOW` + pulso periódico `SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE)` sem roubar o foco do jogo) mantendo o PiP sempre visível por cima de jogos em tela sem bordas / janela.
  - Novo botão **`📌 Sempre no Topo`** (ativo por padrão) e **`👻 Modo Fantasma (Click-Through)`** na barra flutuante do PiP (e atalho global **`Ctrl+Shift+P`**) para os cliques passarem direto para o jogo enquanto o vídeo continua flutuando — basta encostar o mouse na borda superior do PiP para voltar a controlar!
- **🎵 Nova Aba `Áudio` em Multimídia (`AudioServiceForm.cs`, `Services/LocalAudioPlayerService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Integração dedicada para **Spotify**, **YouTube Music**, **Bandcamp** e **Qobuz** com sessão salva no perfil e botão **`🎮 Tocar em Segundo Plano`** (oculta a janela mantendo a música tocando enquanto você joga!).
  - **📂 Player Local de MP3 / FLAC / WAV / M4A / OGG do PC** nativo em C# (`Windows.Media.Playback.MediaPlayer`): adicione pastas ou arquivos avulsos, filtre faixas, use **Aleatório (🔀)** e **Repetir (🔁 Tudo / 1 Faixa)** — continua tocando perfeitamente mesmo quando o LumeStation hiberna o WebView2 durante o jogo!
- **✨ Player Flutuante Quadrado com Arte do Álbum & Transparência nos Jogos (`Overlay/AudioOverlayForm.cs`):**
  - Novo design quadrado (`236×236`) exibindo a **arte do álbum em tela cheia com transparência ajustável (30%–95%)**, **texto rolante suave (marquee)** para o nome da música e artista, **halo de luz ambiente na cor dominante da capa** quando dentro do LumeStation, botões de voltar/play-pause/avançar, barra de progresso, volume independente, **4 posições rápidas de canto** (além de arraste livre), **Modo Compacto**, **Modo Fantasma (Click-Through)** e atalho global **`Ctrl+Shift+F10`**.
  - **Voltar em 1 clique para a tela em 2º plano:** clique no botão **`↗`**, no nome do serviço (`SPOTIFY`/`YT MUSIC`/`BANDCAMP`/`QOBUZ`) ou dê duplo clique no player (ou use **`↩ Voltar p/ Áudio`** em Multimídia → Áudio) para restaurar instantaneamente a janela sem recarregar nem pausar a música!
  - **Reativação inteligente:** se esconder o player sobreposto (`✕`), basta clicar no mini player dentro do LumeStation para reativar a sobreposição transparente automaticamente.
- **🧹 Player Limpo ao Iniciar:**
  - Removidos os nomes e botões fixos de serviços que apareciam no player flutuante ao iniciar o LumeStation; quando tocando, o badge exibe sempre em 1 linha o nome exato do serviço ativo (`SPOTIFY`, `YT MUSIC`, `BANDCAMP`, `QOBUZ`, `MP3 PC`, etc.) com a cor do serviço.
- **🎨 Multimídia Instantânea, Logos Oficiais & Correção DRM do Spotify Web (`Services/MemoryOptimizer.cs`, `AudioServiceForm.cs`, `PipPlayerForm.cs`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - **Abertura instantânea em 1 clique:** ao clicar em **Multimídia**, os cards de **Streamings** carregam na hora (0 ms), sem esperar o download da lista IPTV em segundo plano.
  - **Logos SVG oficiais & botões lado a lado:** todos os cards de Streamings (Netflix, Disney+, Prime Video, Max, Crunchyroll, Globoplay, Apple TV+, Twitch, YouTube, Pluto TV) e Áudio (Spotify, YouTube Music, Bandcamp, Qobuz) exibem ícones vetoriais oficiais em 54×54 e botões alinhados lado a lado (`🪟 PIP` + `📺 Janela`).
  - **Detecção automática de login em todos os streamings:** varredura automática das sessões salvas ao abrir Multimídia + detecção em tempo real (cookies e rotas SPA para Netflix, Disney+, Prime Video, Max, Crunchyroll, Globoplay, Apple TV+, Twitch, YouTube, Spotify, YT Music, Bandcamp e Qobuz), trocando **`🔑 Login`** para **`📺 Janela`** automaticamente em todos os serviços já conectados!
  - **Correção definitiva do Spotify Web pulando faixas em `00:01`:** criado ambiente WebView2 dedicado de mídia (`CreateMediaWebViewOptions`) com Widevine CDM DRM semeado automaticamente do Edge/Chrome, permissões de mídia protegida liberadas e sem throttling em segundo plano!
- **🔥 Promoções da Instant Gaming em Reais (R$) & Destaque Aleatório Bem Avaliado na Tela Inicial (`Services/StoreDealsService.cs`, `StoreBrowserForm.cs`, `Services/GameSynopsisService.cs`):**
  - Integração direta das melhores ofertas PC da **Instant Gaming** em **Real Brasileiro (`R$`)** nas abas `Lojas → Ofertas & Comprar`, `Melhores Promoções` e no navegador integrado de lojas (com moeda `BRL` automática, requisições em paralelo e fallback automático para Instant Gaming + Steam Brasil caso alguma API externa oscile).
  - O card **Destaque na sua biblioteca** da tela inicial agora sorteia automaticamente um jogo aleatório com **alta reputação/avaliações positivas** na respectiva plataforma (ex.: `⭐ 95% Extremamente positivas · Steam`) e capa HD — ao clicar, abre direto a ficha do jogo!
- **📺 Conversão Ultrawide → Padrão 16:9 (YouTube/Twitch sem achatar) & Recomendação Inteligente por PC (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Novo botão dedicado **`📺 Padrão YouTube / Twitch (16:9 com bordas pretas — sem achatar)`** na aba de Transmissão ao Vivo: converte automaticamente monitores Ultrawide (`3440×1440` / `2560×1080` 21:9) para uma saída 16:9 padrão (`1920×1080` / `2560×1440`, `setsar=1`) com barras pretas proporcionais em cima e embaixo — eliminando imagem esticada/achatada no YouTube, Twitch, Kick e Facebook!
  - Novo banner fixo **`✨ Melhor Configuração para este PC`** sempre visível na tela de Live, indicando automaticamente a combinação ideal de **GPU/Encoder, Resolução, FPS, Bitrate, Qualidade e Conversão 16:9** conforme o hardware, monitor e plataforma escolhida, com botão **`⚡ Aplicar Melhor Config`** em 1 clique.
- **🚀 Modo Jogo + Transmissão Turbinado com Restauração Automática ao Sair (`Services/GameModeService.cs`, `Program.cs`):**
  - Expandida a lista de processos e serviços extras do Windows pausados com segurança (Widgets, Game Bar/DVR, nuvens em segundo plano, telemetria, indexadores `SearchIndexer`/`SysMain`/`WSearch`/`PcaSvc`/`DPS` etc.), mantendo lista de proteção para jogos, lojas, áudio, rede e motores de live (`FFmpeg`, `OBS`, `Apollo`, `Sunshine`, `Parsec`).
  - Prioriza automaticamente tanto o jogo em execução (`High`) quanto o motor de transmissão/gravação ativo (`AboveNormal`) para zero engasgos na live.
  - **Restauração 100% automática ao fechar o LumeStation (`FormClosing` + `ProcessExit`):** todos os processos, serviços, prioridades, chaves de registro e plano de energia voltam ao estado original sem precisar lembrar de desativar manualmente!

### Correções
- **📡 Correção Definitiva de Transmissão ao Vivo & Gravação Local no FFmpeg 9.1+ (`Services/LiveBroadcastService.cs`, `Services/WasapiLoopbackCapture.cs`):**
  - Removida a flag `-thread_queue_size` dos inputs (`gdigrab`, pipe de áudio WASAPI e microfone DirectShow), que passou a ser rejeitada no **FFmpeg 9.1+** (`Option thread_queue_size cannot be applied to input`), impedindo tanto o início de lives quanto de gravações locais.
  - Adicionado `-probesize 42M` para captura ultrawide/4K sem alertas, `-flvflags no_duration_filesize` para RTMP mais limpo, encerramento gracioso do pipe WASAPI ao parar gravação (finalização rápida do MP4), fallback automático para `x264` se o encoder de GPU falhar, e leitura completa de `stderr` até EOF para exibir o motivo exato caso ocorra qualquer erro de chave/conexão.
  - Substituído `ManualResetEventSlim` por `TaskCompletionSource<bool>` no `WasapiLoopbackCapture` eliminando risco de `ObjectDisposedException` em timeouts.

---

## [v2.7.02] — 2026-12-13

### Novidades
- **🖥 Tela Virtual, Duplicação Automática & Desligar Monitor do PC (`Services/VirtualDisplayService.cs`):**
  - Novo card **`Tela Virtual & Multi-Monitor`** em `Transmitir → Jogo Remoto` com detecção de telas e drivers virtuais (Apollo `SudoVDA` / `Virtual Display Driver`).
  - Instalação oficial sob consentimento do **Virtual Display Driver (VDD)** configurando automaticamente o Windows para **Duplicar Telas** ao finalizar.
  - Controles em 1 clique via Win32 `SetDisplayConfig` / `DisplaySwitch`: **`🪞 Duplicar Telas (Automático)`**, **`🌙 Desligar Monitor do PC`** (alterna para Somente Tela Virtual e apaga fisicamente o monitor do PC enquanto você joga na TV/Xbox/Portátil), **`☀ Restaurar Monitor do PC`** (também restaurado automaticamente ao encerrar o LumeStation) e **`↔ Estender`**.
- **❓ Central de Ajuda Contextual (`F1` / Botão `❓` no topo):**
  - Abre automaticamente o guia da aba em uso, contendo o passo a passo completo do **Moonlight para Smart TV LG (webOS), Samsung (Tizen) e Xbox (Moonlight UWP)**, Tela Virtual, Live/Mixer WASAPI/HandBrake, Skins/Botão X, Lojas BR, Multimídia PIP e Portáteis.
- **🎮 Botão `X` no Controle (e tecla `X`) com Resumo do Jogo (`Services/GameSynopsisService.cs`):**
  - Pressionar **`X`** em qualquer jogo (em todas as skins e na Biblioteca) abre a ficha completa (horas jogadas, troféus, tamanho) acompanhada do card **`📖 Sobre o Jogo`**:
    - **Jogos Steam / PC:** busca a sinopse oficial em Português direto da **Steam Store BR** (com gêneros, desenvolvedora e data de lançamento).
    - **Recomps & Emuladores:** gera um resumo conciso em Português via **IA** (com fallback **Wikipedia PT-BR**) e cache local (`game-synopsis-cache.json`).
- **📱 Otimização para PCs Portáteis (`Services/HandheldOptimizerService.cs`):**
  - Auto-detecção de **Lenovo Legion Go**, **ASUS ROG Ally / Ally X**, **Steam Deck (Windows)**, **MSI Claw**, **Ayaneo**, **GPD** e **OneXPlayer** (com alternância manual em `Sistema` e `Central LumeStation`).
  - Layout otimizado para telas de 7"–8.8" e toque (`body.handheld-mode`), indicador real de **bateria no cabeçalho**, redução automática de blur na bateria para economizar Watts e seletor rápido de **Perfil de Energia (`🍃 Eco` · `⚖ Equilibrado` · `⚡ Turbo`)**.
- **🔄 Pop-in Interno de Atualização Automática (`Services/AutoUpdateService.cs`):**
  - Verifica silenciosamente novas releases no GitHub (`Pegazuswarri0R/LumeStation`) ao iniciar (e sob demanda em `Sistema → Verificar Atualizações`).
  - Exibe pop-in interno com resumo das novidades, barra de progresso de download e aviso claro de reinício automático: baixa e aplica o **pacote Portable `.zip`** (preservando 100% da pasta `Data\` e `portable.flag`) em quem usa Portable, ou o **Instalador `.exe`** em quem usa instalado, reiniciando o LumeStation automaticamente na versão nova!
- **📦 Instalador Oficial para Windows (`LumeStation-v2.7.02-Setup.exe`) + Versão Portable (`LumeStation-v2.7.02-Portable.zip`):**
  - A partir desta versão, todas as releases no GitHub trazem tanto o **Instalador `.exe` para Windows** (com atalhos no Menu Iniciar/Área de Trabalho e desinstalador oficial) quanto o **pacote Portable `.zip`**.

---

## [v2.7.01] — 2026-12-13

### Melhorias & Novidades
- **Suporte Nativo a Proporção Ultrawide `21:9` (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Substituído o alternador simples de formato da tela por seletor completo com **`🖥 Horizontal 16:9`**, **`🖥 Ultrawide 21:9 (Widescreen)`** e **`📱 Vertical 9:16 (Instagram / Shorts)`**, adicionando também resoluções ultrawide **`3440×1440`** e **`2560×1080`**.
  - Pipeline FFmpeg calibrado com preservação automática de proporção (`force_original_aspect_ratio=decrease` + padding centralizado quando necessário), evitando qualquer esticamento ou achatamento em monitores 21:9.
- **Gravação Local 100% Independente da Aba Live (`🎥 Gravação & HandBrake`):**
  - A aba **Gravação & HandBrake** agora possui seus próprios controles independentes (salvos separadamente no perfil): **Resolução da Gravação** (com detecção nativa do monitor), **Formato da Tela (`21:9` / `16:9` / `9:16`)**, **FPS (`60`/`30` padrão, `120`, `48`, `24`)**, **Qualidade CQP**, **Encoder GPU** e **Mixer de Áudio exclusivo** (**Áudio do Sistema + Microfone** com sliders de volume `0%–200%` independentes dos da Live).
- **Polimento Visual em Telas Ultrawide (`wwwroot/styles.css`):**
  - Corrigida a largura dos menus `<select>` dentro de `Transmitir` (`width: 100%; max-width: none`) para exibir os textos completos sem corte.

---

## [v2.7.0] — 2026-12-13

### Novidades — Transmissão, Mixer de Áudio, Gravação Máxima & HandBrake
- **Detecção da Resolução Nativa do Monitor & Seletor de Saída (`Services/LiveBroadcastService.cs`, `wwwroot/index.html`, `wwwroot/app.js`):**
  - Reconhecimento automático da resolução real do monitor principal (exibida como **`Nativa do Monitor`** + badge dedicado) e seletor completo de resolução de saída (`Nativa`, `4K UHD`, `1440p QHD`, `1080p Full HD`, `900p`, `720p HD`, `480p`).
  - Seletor de **Qualidade de Saída** (`Máxima / Ultra HQ`, `Alta`, `Média`, `Leve`) calibrando automaticamente os presets dos encoders GPU (`NVENC`, `AMF`, `QSV`, `x264`) e sugerindo bitrate ideal.
  - Seletor de **FPS de Saída** com **`60 FPS` e `30 FPS` como padrão** (além de opções `120`, `48` e `24 FPS`).
- **Mixer de Áudio Completo com Captura Nativa do Sistema (`Services/WasapiLoopbackCapture.cs`):**
  - Captura nativa do **Áudio do Sistema (Windows WASAPI Loopback)** sem precisar de Stereo Mix ou cabos virtuais, suportando os modos **🔊 Áudio do Sistema + 🎙 Microfone**, **🔊 Somente Áudio do Sistema**, **🎙 Somente Microfone** e **🔇 Sem Áudio**.
  - Controles deslizantes independentes de **altura/volume (`0%–200%`)** para o **Áudio do Sistema** e para o **Microfone**, aplicados simultaneamente via `amix` tanto na transmissão ao vivo quanto na gravação local.
- **Gravação Local em Qualidade Máxima & Compressor HandBrake (`🎥 Gravação & HandBrake`):**
  - Gravação local em pasta escolhida pelo usuário (`📂 Escolher Pasta` + `↗ Abrir Pasta`) usando captura GPU de altíssima fidelidade (`CQP 15` / `CQP 12` / `CQP 19`, áudio `256 kbps`, `.mp4` protegido contra corrupção) + listagem de gravações recentes e selo `REC` no topo.
  - **Integração Oficial com HandBrakeCLI (instalação de terceiro sob consentimento explícito):** baixa `HandBrakeCLI.exe` direto das releases oficiais do GitHub em `Data\tools\handbrake` (100% Portable) e comprime vídeos gravados (ou qualquer vídeo do PC) usando GPU (`H.265/HEVC`, `H.264 Universal` ou `AV1`) com barra de progresso, ETA e cálculo exato da economia de espaço (`MB → MB · %`).

---

## [v2.6.0] — 2026-12-13

### Novidades
- **Central de Transmissão (`Transmitir` — barra superior e Central LUME):**
  - **Jogo Remoto — Apollo (Moonlight + Monitor Virtual) & Parsec Oficial (`Services/RemotePlayService.cs`):**
    - Detecção automática de **Apollo** (recomendado), **Sunshine** (alternativa clássica) e **Parsec (versão oficial)**.
    - **Fluxo com Consentimento Explícito:** antes de baixar/instalar qualquer software de terceiros, exibe modal transparente informando aplicativo, publicador, URL oficial e propósito; só baixa e instala após autorização expressa do usuário.
    - **Auto-Calibração Hardware + Internet:** analisa a GPU (NVIDIA NVENC / AMD AMF / Intel QuickSync), resolução do monitor, IP da rede local, latência e velocidade real de upload para gravar o melhor preset em `sunshine.conf` / `config.txt` (HEVC/AV1, baixa latência, bitrates LAN/WAN) e cadastra automaticamente o **`LumeStation (Console Mode)`** no `apps.json` do Apollo/Sunshine para abrir direto no Moonlight (Smart TV, Xbox, Nintendo Switch desbloqueado, Tablets e Celulares).
    - Controles integrados: Iniciar/Parar host, copiar IP LAN, abrir tela de pareamento PIN do Moonlight e abrir/calibrar Parsec.
  - **Live / Broadcast — 2 Modos Completos (`Services/LiveBroadcastService.cs`):**
    - Suporte a **Twitch**, **YouTube Live**, **Instagram Live** (com suporte a formato **Vertical 9:16**), **Facebook Gaming**, **Kick** e **RTMP Personalizado**, com chaves salvas isoladamente por perfil (`broadcast-config.json`).
    - **Modo 1 — Modo Console Integrado (FFmpeg + GPU):** transmissão em 1 clique com aceleração hardware (`h264_nvenc`, `h264_amf`, `h264_qsv` ou `libx264`), download oficial do FFmpeg sob consentimento na pasta `Data\tools\ffmpeg`, seleção de microfone, auto-otimização por GPU + teste de upload, indicador pulsante **`🔴 AO VIVO`** no cabeçalho e telemetria ao vivo (tempo, FPS, bitrate).
    - **Modo 2 — Modo Estúdio (OBS Studio + OBS WebSocket v5 nativo):** detecção/instalação oficial do OBS Studio sob consentimento, geração automática do perfil otimizado `LumeStation` + ativação do OBS WebSocket v5 local e cliente WebSocket nativo (com autenticação SHA-256) para iniciar/parar live, iniciar/parar gravação, trocar cenas e mutar entradas de áudio direto do LumeStation.
- **Versão atualizada para `v2.6.0`** (selo na tela + metadados do executável).

---

## [v2.5.1] — 2026-12-12

### Novidades
- **Renomear Jogos Fora das Lojas (`Services/SettingsStore.cs`, `Services/LibraryScanner.cs`, `Program.cs`, `wwwroot/index.html`, `wwwroot/app.js`, `wwwroot/styles.css`):**
  - Adicionada opção **`✏️ Renomear Jogo`** no menu de contexto (botão direito) e no modal **Detalhes do Jogo** para todos os títulos instalados fora das lojas oficiais (jogos manuais, jogos encontrados na varredura do PC, **Recomps** e ROMs de emuladores).
  - Novo modal nativo do LumeStation com foco automático no campo, confirmação por `Enter` e cancelamento por `Esc`.
  - Persistência automática em `custom-games.json` e `game-title-overrides.json` (totalmente compatível com o modo **Portable**), atualizando o nome instantaneamente em todas as skins, busca, favoritos e biblioteca.
- **Selo Discreto de Versão & Autoria na Tela (`wwwroot/index.html`, `wwwroot/styles.css`, `wwwroot/app.js`, `LumeConsole.csproj`):**
  - Exibição discreta e translúcida no canto inferior esquerdo com a versão atual do aplicativo e assinatura: **`LumeStation v2.5.1 · Criado por Pegazuswarri0R`**.
  - Metadados do executável (`AssemblyVersion` / `Product` / `Authors`) atualizados para `2.5.1` / `Pegazuswarri0R`.

---

## [v2.5.0] — 2026-12-12

### Correções (2026-12-12)
- **Correção da tela preta intermitente (`Program.cs`, `Services/MemoryOptimizer.cs`):**
  - Resolvido o bug em que o auto-hibernar ocultava o WebView2 (`_web.Visible = false`) após ~12 s sem foco (por exemplo ao usar o PIP, clicar em outro monitor ou em janelas auxiliares) mesmo com a janela principal ainda aberta na tela.
  - A suspensão visual (`_web.Visible = false` + `CoreWebView2.TrySuspendAsync()`) agora ocorre **apenas** quando o LumeStation está minimizado ou quando um jogo entra em primeiro plano (minimizando o launcher). Com a janela aberta em segundo plano, aplica-se apenas o modo econômico leve (`_lightBgMode`), sem nunca apagar a tela.
  - Implementada detecção real de foco via Win32 (`GetForegroundWindow`, `IsChild`, `GetWindowThreadProcessId` + PIDs do WebView2) reconhecendo WebView2, PIP e navegador de lojas como parte ativa do app, além de guarda automática que garante `_web.Visible = true` sempre que a janela não estiver minimizada.
  - Removido o limite rígido `--js-flags=--max-old-space-size=192` para evitar crash do renderer do WebView2 em listas IPTV grandes com buffers HLS/MPEG-TS.
  - Adicionada auto-recuperação (`CoreWebView2.ProcessFailed`) para recarregar automaticamente caso o processo GPU/renderer do Chromium reinicie.
- **Multimídia (`wwwroot/index.html`, `wwwroot/app.js`):**
  - Removido o atalho **`🏠 Início`** da barra de sub-abas de Multimídia; a aba agora abre diretamente em **`🍿 Streamings`** (seguida de `📡 Ao vivo`, `🎬 Filmes`, `📺 Séries` e `🔖 Minha lista`).
  - Busca rápida no topo mantida ativa inclusive a partir da aba `🍿 Streamings`.

### Otimização de Desempenho — CPU, RAM & GPU (2026-12-11)
- **Hibernação Real e Trim Nativo de Memória (`Services/MemoryOptimizer.cs`, `Program.cs`, `LumeConsole.csproj`):**
  - Criado `MemoryOptimizer` com flags enxutas para WebView2 (`MemoryUsageTargetLevel.Low`, cache de disco limitado a 32 MB, desativação de telemetria/sync/updater/recursos ociosos) e coleta de PIDs via `CoreWebView2Environment.GetProcessInfos()` + árvore de processos Win32.
  - Implementado trim de working set com handles de privilégio mínimo (`OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION)` + `SetProcessWorkingSetSizeEx(-1, -1)` + `K32EmptyWorkingSet`) compatível com processos filhos em sandbox do `msedgewebview2.exe`, acompanhado de GC Workstation compactado (`ServerGarbageCollection=false`, `RetainVMGarbageCollection=false`).
  - Redução automática da prioridade do processo para `BelowNormal` durante jogos/hibernação e restauração imediata para `Normal` ao retornar.
  - Eliminada varredura duplicada de jogos no boot e adicionado trim pós-inicialização.
- **Zero Polling em Segundo Plano (`Services/MediaControlService.cs`, `Native/XInputBridge.cs`, `PipPlayerForm.cs`, `StoreBrowserForm.cs`):**
  - `MediaControlService`: pausa total do timer CoreAudio/SMTC enquanto hibernado (0 chamadas COM jogando) e redução do polling em primeiro plano para 4 s.
  - `XInputBridge`: modo econômico durante jogos (escuta apenas o botão Guide a cada 180 ms) e sono de 650 ms quando não há controle conectado.
  - `PipPlayerForm` e `StoreBrowserForm`: ao ocultar/fechar, navegam para `about:blank`, suspendem o WebView2 e liberam memória de toda a árvore de processos.
- **Otimização de Frontend (`wwwroot/styles.css`, `wwwroot/app.js`):**
  - Aplicado `content-visibility: auto` nas grades extensas e renderização progressiva em lotes de 60 cards (`IntersectionObserver`) na Biblioteca e Lojas.
  - Congelamento de animações CSS e timers JS (`clock` / barra do player) quando hibernado; mantido efeito cristal/vidro e fundo desfocado em todas as skins, removendo `-webkit-box-reflect` apenas das grades massivas para economia de VRAM.
- **Benchmarks Reais Medidos (LumeStation + todos os processos WebView2):**
  - **Instalado (`app\LumeStation.exe`):** de ~602 MB para **121,4 MB** ativo e **58,8 MB / 0,0% CPU** minimizado/jogando (`BelowNormal`).
  - **Portable (`LumeStation PORTABLE\LumeStation.exe`):** de ~635 MB para **134,0 MB** ativo e **72,8 MB / 0,03% CPU** minimizado/jogando (`BelowNormal`).

### Identidade Visual, Skins, Lojas BR & Streamings (2026-12-11)
- **Rebrand para LumeStation:** novo logo geométrico esmeralda-lima (`LS`) em SVG (`wwwroot/lume-icon.svg`) e ícone multi-resolução (`assets/lume.ico`).
- **Ordem das Skins & Barra Global:** ordem atualizada para **PS5 (padrão) → Orbit → LUME Hub → Big Picture → Shelf 3D → Xbox → Switch → Sidebar**; barra global no topo presente em todas as skins exceto `Switch`; fundo suave desfocado do jogo selecionado e efeito vidro/cristal nas capas instaladas em todas as skins.
- **Player Flutuante Ancorado:** posicionado fixo e alinhado à barra/gaveta Central (`width: 362px; right: 24px; bottom: 92px`), com arraste livre, barra de progresso, volume independente do Windows e atalhos `F5`/`F6`/`F7`/`F10`.
- **Streamings Oficiais & PIP Sem Bordas (`PipPlayerForm.cs`):** hub com Netflix, Disney+, Prime Video, Max, Crunchyroll, Globoplay, Apple TV+, Twitch, YouTube, Pluto TV e sites personalizados; modo **Borda Infinita** por padrão com controles aparecendo apenas ao passar o mouse e volume independente do sistema.
- **Lojas Integradas & Promoções em Reais (`Services/StoreDealsService.cs`, `StoreBrowserForm.cs`):** navegador interno de compras estilo Heroic/Orbit, preços oficiais em **R$ (BRL)** (`cc=br` + câmbio USD→BRL ao vivo) e aba **`🏆 Melhores Promoções (GG.deals BR)`**.
- **Modo Portable Completo:** geração self-contained `win-x64` com `portable.flag` e migração dos perfis, contas, listas IPTV e 373 capas personalizadas para `LumeStation PORTABLE\Data\`.

---

## Histórico Anterior (Resumo)

### [v2.1 – v2.4] — 2026-12-10
- **Modo Jogo Reversível (`Services/GameModeService.cs`):** plano de energia Alto/Máximo Desempenho, timer 1 ms, GameDVR desativado, pausa de apps/indexadores em segundo plano e limpeza de RAM com restauração 100% segura via `gamemode-snapshot.json`.
- **Overlay Benchmarks Estilo RTSS (`Overlay/FpsOverlayForm.cs`, `Services/FpsOverlayService.cs`):** layout inspirado em `overlay maior.ovl` (3 gauges segmentados de 11 blocos, NVML, MAHM/RTSS Shared Memory, PresentMon ETW, gráfico Frametime ao vivo, atalhos `F9` / `Shift+F9`).
- **Central Multimídia & IPTV (`Services/IptvStreamProxy.cs`, `Services/IptvService.cs`):** suporte a Xtream Codes (DNS + login + senha) e M3U/M3U8, proxy HTTP loopback local (`127.0.0.1`) com `hls.min.js` e `mpegts.min.js` embutidos e modo PIP.
- **Player de Música Integrado:** detecção automática de Spotify, YouTube Music, navegadores e apps instalados via Windows SMTC + controle de volume por sessão CoreAudio.
- **Skins & Visual:** temas Xbox, Nintendo Switch, Shelf 3D/Crystal, PS5 e Big Picture; capas estilo cristal com brilho/reflexo; tela inicial destacando apenas jogos instalados e Biblioteca diferenciando instalados vs. não instalados.
- **Capas Automáticas:** download automático de capas ausentes via SteamGridDB com opção de escolha manual por arquivo local e menu de contexto (botão direito) para trocar capa ou abrir pasta do jogo.

### [v1.0 – v2.0] — 2026-12-08 a 2026-12-09
- Arquitetura nativa `.NET 10 WinForms + Microsoft.Web.WebView2`, navegação completa por controle XInput, perfis de usuário independentes, integração com lojas (Steam, Xbox PC, Epic, GOG, Prime/Luna, EA), catálogo **RecompLauncher** (Novos e Mais Bem Avaliados), varredura de jogos no PC, suporte a emuladores e acompanhamento de troféus/conquistas.
