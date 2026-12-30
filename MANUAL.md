# 📖 Manual Oficial do LumeStation

Bem-vindo ao **LumeStation** — sua estação gamer inteligente que transforma o Windows em um console completo (criado por **Pegazuswarri0R**).

> 💡 **Dica rápida:** dentro do LumeStation, pressione **`F1`** (ou clique no botão **`❓`** no topo) a qualquer momento para abrir este manual de forma interativa com busca rápida!

---

## 1. Os 3 Botões do Topo (Modo Jogo, Modo OS e FPS Gen)

| Botão | Para que serve | Quando usar |
| :--- | :--- | :--- |
| **🚀 Modo Jogo** | **Desempenho puro:** pausa processos/serviços extras do Windows, purga memória Standby RAM, aplica energia máxima e prioriza o jogo + encoder da live. Restaura tudo automaticamente ao sair. | Sempre que quiser mais FPS e estabilidade em jogos ou lives. |
| **🎮 Modo OS** | **Experiência de Console:** força Big Picture em tela cheia acima da barra do Windows e retorna automaticamente ao LumeStation quando você fecha um jogo. | Quando quiser usar o PC na TV ou com controle sem ver o Desktop. |
| **⚡ FPS Gen** | **Gerador de Quadros (MFG Super Motion):** multiplica os FPS (`x2`, `x3`, `x4`) de jogos sem DLSS/FSR Frame Gen nativo. | Jogos single-player em janela sem bordas (evite em jogos competitivos com anti-cheat de kernel). |

---

## 2. Modo Console OS Real (Estilo Steam Deck) & Tela de Escolha no Boot

Em **`⚙ Sistema → 🎮 Console OS & Controle`**, você encontra duas formas de iniciar com o Windows:

1. **🚀 Iniciar com o Windows (Modo Normal):** o Windows carrega sua Área de Trabalho normalmente e abre o LumeStation logo em seguida.
2. **🔥 Modo Console OS Real (Substituir Área de Trabalho no Boot):** configura apenas o seu usuário (`HKCU\...\Winlogon\Shell`, sem alterar o sistema global nem o dual-boot Win11/Win10) para abrir **direto no LumeStation sem carregar o `explorer.exe`**.
   - **🧭 Tela de Escolha no Boot (5 segundos):** ativada por padrão — ao ligar o PC, aparece uma tela estilo dual-boot navegável pelo **controle ou teclado** para escolher entre **🎮 LumeStation (Console OS)** (padrão em 5s) ou **🖥 Windows (Área de Trabalho)**.
   - **🛡 Proteção Tripla Anti-Tela-Preta:**
     1. Clicar em **`⏻ → 🖥 Ir para o Windows`** ou apertar **`Ctrl + Alt + Shift + D`** carrega o `explorer.exe` na hora.
     2. Ao sair do LumeStation, o `explorer.exe` é restaurado automaticamente.
     3. Em qualquer emergência do Windows, **`Ctrl + Shift + Esc`** abre o Gerenciador de Tarefas → *Executar nova tarefa* → `explorer.exe`.
   - **⚙ Controles sem Desktop:** o botão **`⏻`** no topo (e a Central LUME) reúne **Quick Resume (Hibernar)**, **🎮 Reiniciar em Modo LS (1 vez)**, **Ir para o Windows**, **Sair**, **Suspender**, **Reiniciar**, **Desligar PC**, além de atalhos diretos para **Wi-Fi**, **Bluetooth**, **Som** e **Vídeo**.
   - **🎮 Reiniciar em Modo LS (1 vez — Ideal para PC compartilhado com a família):** disponível direto no menu **`⏻`** sem precisar ativar o Modo Shell permanente. Reinicia o PC direto no LumeStation sem `explorer.exe` **somente para aquela sessão** — a chave do Registro é removida automaticamente no primeiro milissegundo do boot, garantindo que no próximo desligamento/reinício o Windows volte 100% normal na Área de Trabalho!

---

## 2.1. ⚡ Quick Resume Híbrido (Estilo Xbox — Ideal para Portáteis Windows & PCs)

O **Quick Resume** do LumeStation resolve o maior problema dos portáteis Windows (*ROG Ally, Legion Go, MSI Claw, notebooks*) — que drenam bateria na mochila no modo Suspender (S0) — unindo duas funções:

1. **⚡ Quick Resume — Hibernação Real S4 (0% de bateria na mochila):**
   - Acione pelo botão **`⏻ → ⚡ Quick Resume (Hibernar)`**, pela **Central LUME** ou pela **Barra Rápida dentro do jogo (`LB + RB + ▲` no Pad Digital)**.
   - O LumeStation salva o checkpoint das suas horas jogadas, estabiliza suavemente jogos single-player seguros e ativa a **Hibernação S4 do Windows** gravando RAM e estado do jogo no SSD (energia zerada).
   - Ao ligar o aparelho horas ou dias depois, o jogo **permanece pausado com segurança** em uma tela dedicada de Quick Resume aguardando você **reconectar o controle** (re-escaneando o XInput automaticamente). Assim que o controle conecta, basta apertar **`Ⓐ` / `Start`** para despausar e voltar ao jogo com o controle 100% reconhecido!
2. **⏸ Pausa Instantânea (0% CPU sem hibernar):**
   - Congele qualquer jogo single-player na hora (até jogos sem botão de pausa como *Elden Ring / Dark Souls*) para zerar CPU e som enquanto usa o LumeStation ou YouTube, retomando depois no exato frame!
3. **🛡 Proteção Anti-Cheat Automática:**
   - Se detectar anti-cheat de kernel (*EasyAntiCheat, BattlEye, Vanguard, EA AntiCheat, RICOCHET, etc.*), o LumeStation **bloqueia automaticamente o congelamento de processo** para proteger sua conta e faz apenas a hibernação limpa do Windows.
   - Se a Hibernação S4 estiver desativada no seu Windows, basta clicar em **⚡ Ativar Hibernação** em `⚙ Sistema → 🎮 Console OS & Controle`.

---

## 3. Atalhos Essenciais (Teclado e Controle)

| Ação | Teclado | Controle (Xbox / PS / Switch) |
| :--- | :--- | :--- |
| Abrir Barra Rápida sobre o Jogo | `Ctrl + Shift + G` | **`LB + RB + ▲` (Pad Digital)** |
| Trazer LumeStation para Frente | `Ctrl + Alt + Shift + L` | **`LB + RB + Start`** |
| Voltar para o Windows (Emergência) | **`Ctrl + Alt + Shift + D`** | Menu `⏻` → Ir para o Windows |
| Alternar Skin em Tempo Real | `F8` | `View / Select` |
| Alternar Big Picture / Desktop | `Alt + Enter` | Botão Big Picture no topo |
| Ficha Completa do Jogo (Specs/Mods/Saves) | `X` | **`X` / `□`** |
| Capturar Screenshot HD | `Ctrl + Shift + S` | **`Guide + RB`** |
| Overlay de FPS / Benchmarks | `F9` / `Shift + F9` | Central LUME |
| Gerador de Quadros (Ligar / Trocar x2-x4) | `Ctrl + Shift + F` | Barra Rápida |
| Player de Música / Áudio | `F5` · `F6` · `F7` · `F10` | Central LUME |
| Manual Oficial & Ajuda | **`F1`** | Botão `❓` no topo |

*(No Modo Big Picture, o **Analógico Direito** funciona como mouse e **`RT / R3`** faz clique!)*

---

## 4. Transmissão ao Vivo, Multistream & Título Automático

Em **`Transmitir → 🔴 Live / Broadcast`**:
- **Motor Recomendado:** mantenha o **Motor Estúdio OBS Embutido (Zero-Copy GPU)** selecionado para 60 FPS lisos com zero engasgos.
- **Ultrawide 21:9 → 16:9 Padrão:** ative o botão **📺 Converter para 16:9 Padrão** para evitar imagem achatada no YouTube/Twitch.
- **Multistream (0% GPU extra):** marque 2 ou mais plataformas com chaves salvas (ex.: YouTube + Twitch) para transmitir simultaneamente com 1 único encode GPU.
- **🤖 Título, Jogo & Descrição Automáticos:** configure seu modelo de título (ex.: `{jogo} | Ao vivo no LumeStation!`). Ao iniciar a live ou **trocar de jogo no meio da transmissão**, o LumeStation atualiza automaticamente o painel integrado com o nome do jogo, a configuração do seu PC (CPU, GPU, RAM, Windows) e os créditos do LumeStation.
- **Indicador no Topo:** o selo **`AO VIVO`** no cabeçalho mostra exatamente quais plataformas estão no ar e o tempo decorrido.

---

## 5. Jogo Remoto (Smart TV LG / Samsung, Xbox, Switch & Moonlight)

Em **`Transmitir → 📱 Jogo Remoto`**:
1. Instale o **Apollo Host** e clique em **⚡ Auto-Configurar GPU/Rede**.
2. No dispositivo remoto (Smart TV LG/Samsung, Xbox Series/One, Switch desbloqueado, Celular/Tablet), abra o app gratuito **Moonlight**, conecte no IP local mostrado no LumeStation e clique em **🔑 Parear PIN**.
3. Use o card **Tela Virtual** para duplicar telas ou **🌙 Desligar o Monitor do PC** enquanto joga na TV da sala.

---

## 6. Console / Recomp (Emuladores, BIOS e Recompilações Nativas)

Na aba unificada **`Console / Recomp`**:
- **🕹 Consoles & Emuladores:** clique em **⬇ Instalar** para baixar a build oficial de 13 emuladores (PCSX2, DuckStation, RPCS3, PPSSPP, Vita3K, Dolphin, Cemu, Azahar, melonDS, Xenia, xemu, Switch e RetroArch), aponte a pasta em **📂 ROMs** e confira o status no **Verificador de BIOS**.
- **⚡ Recomps & Ports Nativos:** catálogo oficial do *RecompLauncher* com download direto e vínculo de `.exe` local.

---

## 7. Capas Multi-Fonte, Horas Jogadas, Saves & Nuvem

- **🎨 Capas Ausentes:** busca em cascata no **SteamGridDB**, **loja original do jogo** (Steam, Epic Games Store, GOG, XBOX, Libretro) e **RAWG.io**. Se algum jogo ainda ficar sem capa, abre automaticamente uma **janelinha com miniaturas da Web/Google** para você escolher em 1 clique!
- **⏱ Horas Jogadas (`Perfil → 📊 Meus Números`):** importa automaticamente as horas oficiais da **Steam (`localconfig.vdf`)**, emuladores (**PCSX2** `playtime.dat`, **RetroArch** `.lrtl`), **saves de Recomps/jogos locais** e grava suas partidas ao vivo com checkpoint automático a cada 45s.
- **💾 Saves, Nuvem & Crash Doctor (`⚙ Sistema → ☁ Saves, Nuvem & Saúde`):** backups versionados automáticos ao fechar jogos, sincronização opcional via pasta na nuvem ou Google Drive, e diagnóstico **Crash Doctor** (Visual C++, DirectX, Vulkan, BIOS e integridade).

---

## 8. 🧠 Memória Virtual (Pagefile) & Otimizador VRAM / FPS de Recomps

Em **`⚙ Sistema → ⚡ Desempenho & FPS`**, o LumeStation traz duas ferramentas essenciais para Recomps pesados (como *Larp / VODKA / StivenLVDK*), emuladores e jogos AAA DirectStorage/UE5:

- **🧠 Gerenciador de Memória Virtual (Pagefile / Commit Charge):**
  - Exibe ao vivo **Commit Virtual (`Usado / Limite`)**, **Commit Livre**, **Pagefile Ativo** e diagnóstico automático de risco de crash.
  - Escolha o SSD desejado e aplique em **1 clique** o perfil **⚡ Recomp Seguro (16–32 GB)**, **🚀 Recomp Pesado (24–48 GB)** ou **🪟 Windows Automático** (com validação automática de espaço livre no disco).
- **🎮 Otimizador de VRAM & FPS para Recomps (`Larp / VODKA / StivenLVDK`):**
  - Detecta automaticamente instalações de Recomps no seu PC (ou qualquer pasta selecionada em **📂 Escolher Pasta**).
  - Aplica em 1 clique perfis otimizados (**✨ Otimizar Qualidade + FPS** ou **🚀 Ultra Leve 6–8 GB VRAM**): ajusta `DLSS/FSR Qualidade`, `VRS ON`, `LARP_COPY_SLAB_BUDGET=1`, `LARP_COPY_SLAB_BINS=1` e `stream_budget` ideal para a VRAM da sua GPU — sempre salvando backup original em `backup-lume-antes\` com botão **↩ Restaurar Original**.

---

## 9. 📊 Overlay FPS Zero-Injeção & 💿 Leitor Digital de CDs / Auto-Tagger 5 Fontes

- **📊 Overlay de FPS sem MSI Afterburner / RivaTuner (`⚙ Sistema → ⚡ Desempenho & FPS`):**
  - Clique uma única vez em **`🔑 Liberar FPS (ETW)`** para autorizar sua conta Windows no grupo *Performance Log Users* e ativar a medição de FPS / Frametime via **Intel PresentMon (ETW — zero injeção)** sem precisar rodar como Administrador e sem conflitar com Recomps ou anti-cheats.
  - Ajuste em tempo real o **Tamanho (`60%–160%`)** e a **Transparência (`30%–100%`)** do overlay, com detecção automática de GPU (NVIDIA/AMD/Intel) e **RAM Usada / Total GB**.
- **💿 Leitor Digital de CDs de Áudio (`CD-DA`), Auto-Tagger 5 Fontes & Letras (`Multimídia → 🎵 Áudio`):**
  - Insira um CD no drive (interno ou USB) e clique em **`💿 Ler CD (Auto-Tag)`**: o LumeStation identifica automaticamente artista, álbum, faixas e capa via **MusicBrainz (DiscID + TOC)** e **GnuDB / FreeDB (CDDBP 8880)** e toca o áudio digital PCM direto no nosso **Player Flutuante / Overlay Transparente**!
  - Clique em **`🔍 Buscar Banda / Álbum`** (para CDs) ou **`🏷️ Auto-Tagger (5 Fontes)`** (para pastas de MP3/FLAC/WAV/M4A/OGG) para pesquisar — **inclusive por nome parcial do álbum** — em **iTunes, Deezer, MusicBrainz, AudioDB e GnuDB**, gravando tags **ID3v2.3 + capa HD**.
  - Use **`💾 Ripar FLAC / MP3 / WAV`** para digitalizar seus CDs em 1 clique e **`🎤 Letra`** para acompanhar letras sincronizadas via **LRCLIB**.
- **⚡ Switcher Nativo `Alt + Tab` (Incluso no Modo Console OS sem Explorer):**
  - Pressione **`Alt + Tab`** para transitar instantaneamente entre o **Jogo em execução** e o **LumeStation** (mesmo no Modo OS Real sem `explorer.exe`!), ou segure **`Alt`** e aperte **`Tab` / `Shift + Tab`** para escolher qualquer janela aberta no card translúcido nativo (**`Esc`** cancela).

---

*LumeStation — Criado por Pegazuswarri0R · https://github.com/Pegazuswarri0R/LumeStation*
