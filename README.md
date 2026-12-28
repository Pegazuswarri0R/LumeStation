# LumeStation

<p align="center">
  <img src="./wwwroot/lume-icon.svg" alt="LumeStation Logo" width="96" />
</p>

<p align="center">
  <strong>Console Launcher completo, ultraleve e personalizável para PC Windows.</strong><br/>
  Transforme seu PC em um console de nova geração com 8 skins, lojas integradas em Reais (R$), Modo Jogo reversível, Overlay Benchmarks, Multimídia/Streamings em PIP sem bordas, Jogo Remoto (Apollo/Parsec) e Live Broadcast (FFmpeg GPU + OBS).
</p>

<p align="center">
  <strong>Versão atual:</strong> <code>v4.1.4</code> · <strong>Criado por:</strong> <code>Pegazuswarri0R</code>
</p>

---

## ⬇ Download para Testers (Instalador Windows & Versão Portable)

Acesse a aba **[Releases](../../releases/latest)** aqui no GitHub e escolha a opção ideal:

1. **💿 Instalador Windows (`LumeStation-v4.1.4-Setup.exe`):** instala no PC com atalho na Área de Trabalho, Menu Iniciar e desinstalador padrão do Windows (salva dados em `%APPDATA%\LumeConsole`).
2. **📦 Versão Portable (`LumeStation-v4.1.4-Portable-win-x64.zip`):** não precisa instalar — extraia em qualquer pasta (ex.: `D:\LumeStation\`) e execute **`LumeStation.exe`** (salva todos os dados dentro da própria pasta `Data\`).
   - Requisito: Windows 10/11 64-bit com **Microsoft Edge WebView2 Runtime** (já vem nativo no Windows 11 e atualizado no Windows 10).

> 💬 **Encontrou algum bug ou tem sugestão de layout?**  
> Abra uma **[Issue](../../issues/new/choose)** escolhendo *Relatar Bug* ou *Sugestão de Layout / Melhoria*!

---

## ✨ Principais Recursos

- **🎮 Modo Big Picture Global (`Alt+Enter`) + 8 Skins de Console:** alterne instantaneamente entre **Modo Desktop** e **Modo Big Picture TV** (tela cheia sem bordas, escala TV, cursor auto-oculto, navegação espacial 2D 100% via controle, seletor rápido de skins preservando o jogo em foco e efeitos sonoros exclusivos por skin) em **PS5, Orbit, Xbox Series, Switch, LUME Hub, Shelf 3D, Sidebar e Cinema**.
- **Integração de Lojas & Biblioteca Unificada:** Steam, Xbox PC / Game Pass, Epic Games, GOG Galaxy, Prime Gaming / Luna, EA App, **RecompLauncher** (Novos & Mais Bem Avaliados), Emuladores/ROMs e varredura de jogos locais no PC, com renomeação livre para jogos fora das lojas e capas automáticas via **SteamGridDB**.
- **Lojas Integradas & Promoções em R$ (BRL):** compre direto dentro do app (estilo Heroic/Orbit) e compare ofertas na aba **Melhores Promoções (GG.deals BR)**.
- **Desempenho Extremo para Jogar:** hibernação automática real do WebView2 (~60–110 MB de RAM e ~0% de CPU em `BelowNormal` enquanto você joga) + **🚀 Modo Jogo 100% reversível** que pausa tarefas desnecessárias do Windows e restaura tudo ao sair.
- **Overlay de FPS & Benchmarks (`F9` / `Shift+F9`):** gauges estilo RTSS (GPU, CPU, RAM, VRAM, temperatura, potência, 1%/0.1% Low e gráfico de Frametime).
- **Multimídia, Streamings Oficiais & PIP Sempre no Topo:** Netflix, Disney+, Prime Video, Max, Crunchyroll, Globoplay, Apple TV+, Twitch, YouTube, Pluto TV e suporte a listas IPTV (Xtream Codes / M3U8) com janela **PIP Borda Infinita sempre por cima dos jogos**, **Modo Fantasma (`Ctrl+Shift+P`)** e volume independente do Windows.
- **🎵 Central de Áudio & Player Flutuante Transparente (`F5`/`F6`/`F7`/`Ctrl+Shift+F10`):** nova aba **Áudio** em Multimídia com **Spotify, YouTube Music, Bandcamp, Qobuz** (em segundo plano) + **Player Local de MP3/FLAC/WAV do PC** e **Player Flutuante Sempre Sobreposto com Transparência** sobre os jogos (sem roubar foco!).
- **📡 Central de Transmissão (`Transmitir`):**
  - **Jogo Remoto:** instalação sob consentimento e auto-calibração GPU/rede de **Apollo (Moonlight + Monitor Virtual)** e **Parsec (Oficial)** para jogar na Smart TV, Xbox, Nintendo Switch desbloqueado, Tablet ou Celular.
  - **Live / Broadcast (2 Modos) & Gravação Local + HandBrake:** **Modo Console Integrado** (FFmpeg acelerado por GPU NVENC/AMF/QSV com detecção da resolução nativa do monitor, seletor de resolução/qualidade/FPS 30-60 padrão e **Mixer de Áudio nativo WASAPI Sistema + Microfone com volumes independentes**), **Modo Estúdio** (OBS Studio + OBS WebSocket v5), **Gravação Local em Qualidade Máxima** em pasta personalizada e **Compressor HandBrakeCLI** (sob consentimento) para reduzir até 75% do tamanho do vídeo.
- **Perfis Múltiplos, Botão `X` com Resumo Steam/IA & Modo Portátil:** navegação completa por controle XInput (aperte **`X`** em qualquer jogo para ver horas jogadas, troféus e resumo automático via **Steam Store BR** ou **IA** para Recomps/Emuladores), **Central de Ajuda contextual (`F1` / `❓`)** e **Otimização Automática para Portáteis** (Legion Go, ASUS ROG Ally, Steam Deck, MSI Claw) com bateria no cabeçalho e perfis **Eco / Equilibrado / Turbo**.
- **🖥 Tela Virtual & Multi-Monitor:** duplique telas automaticamente ou desligue o monitor físico do PC enquanto transmite para Smart TVs (LG/Samsung), Xbox ou Portáteis.

---

## ⌨ Atalhos Rápidos

| Tecla / Botão | Ação |
|---|---|
| `Tab` ou botão **Guide** do controle | Abrir **Central LumeStation** |
| `F5` / `F6` / `F7` | Música: Anterior / Play-Pause / Próxima |
| `F8` | Trocar **Skin** do console |
| `F9` / `Shift+F9` | Ligar/Desligar **Overlay FPS** / Alternar estilo **Benchmarks** |
| `F10` | Minimizar/Expandir **Player de Música** |
| `F11` | Alternar **Tela Cheia** |
| `/` | Pesquisa rápida na Biblioteca |
| **Clique Direito** em qualquer jogo | Trocar capa (SteamGridDB ou PC), Renomear, Abrir Pasta, Estojo 3D, Favoritar |

---

## 🛠 Compilar do Código-Fonte

Requisitos: **.NET 10 SDK** no Windows x64.

```powershell
# Build Release (requer .NET 10 Runtime instalado)
dotnet build LumeConsole.csproj -c Release -o app

# Publicar versão Portable autossuficiente (win-x64)
dotnet publish LumeConsole.csproj -c Release -r win-x64 --self-contained true -o "LumeStation PORTABLE"
```

---

## 📋 Histórico de Atualizações

Consulte todas as novidades, otimizações e correções em **[CHANGELOG.md](./CHANGELOG.md)**.
