// LUME CONSOLE — Renderer & Native Bridge
(() => {
  const pending = new Map();
  let reqSeq = 0;

  // WebView2 IPC Bridge (mirrors Electron preload/contextBridge pattern)
  const hasNative = !!(window.chrome && window.chrome.webview);

  const LONG_CMDS = new Set([
    'store:login', 'store:sync', 'scan:pc', 'recomp:download', 'recomp:link',
    'trophies:sync', 'game:add-custom', 'covers:pick-local', 'covers:auto-fetch',
    'fps:install-presentmon', 'fps:grant-etw', 'emu:pick-exe', 'emu:pick-roms',
    'iptv:add-source', 'iptv:load', 'iptv:pick-m3u', 'iptv:series-info',
    'gamemode:enable', 'gamemode:disable', 'store:deals', 'store:deals-br', 'store:deal-detail',
    'optimizer:clean-ram', 'optimizer:scan-cache', 'optimizer:clean-cache',
    'vmem:apply-pagefile', 'recomp-opt:scan', 'recomp-opt:pick-folder', 'recomp-opt:apply', 'recomp-opt:restore',
    'framegen:install', 'framegen:toggle-motion',
    'audiocd:scan', 'audiocd:rip', 'tagger:search', 'tagger:pick-folder', 'tagger:apply-folder', 'lyrics:fetch'
  ]);

  function invoke(cmd, payload = {}) {
    if (!hasNative) return Promise.resolve({ ok: false, error: 'Preview mode' });
    const id = `r${++reqSeq}`;
    return new Promise((resolve) => {
      pending.set(id, resolve);
      window.chrome.webview.postMessage({ id, cmd, payload });
      if (!LONG_CMDS.has(cmd)) {
        setTimeout(() => {
          if (pending.has(id)) {
            pending.delete(id);
            resolve({ ok: false, error: 'timeout' });
          }
        }, 20000);
      }
    });
  }

  const eventListeners = new Map();
  function onEvent(name, cb) {
    if (!eventListeners.has(name)) eventListeners.set(name, new Set());
    eventListeners.get(name).add(cb);
  }

  if (hasNative) {
    window.chrome.webview.addEventListener('message', (ev) => {
      const msg = ev.data;
      if (!msg) return;
      if (msg.type === 'response' && msg.id && pending.has(msg.id)) {
        const fn = pending.get(msg.id);
        pending.delete(msg.id);
        fn(msg.data);
      } else if (msg.type === 'event' && msg.name) {
        const set = eventListeners.get(msg.name);
        if (set) set.forEach((cb) => cb(msg.data));
      }
    });
  }

  // Procedural Web Audio Console SFX — Skin-Aware Profiles + Extensible Hook System (v3.0.0)
  const SFX = (() => {
    let ctx = null;
    const hooks = {};
    const ensure = () => {
      if (!state.prefs.sounds) return null;
      if (!ctx) ctx = new (window.AudioContext || window.webkitAudioContext)();
      if (ctx.state === 'suspended') ctx.resume().catch(() => {});
      return ctx;
    };
    const tone = (freq, dur, type = 'sine', gain = 0.04, slideTo = null, delayMs = 0) => {
      const run = () => {
        const c = ensure();
        if (!c) return;
        const now = c.currentTime;
        const osc = c.createOscillator();
        const g = c.createGain();
        osc.type = type;
        osc.frequency.setValueAtTime(freq, now);
        if (slideTo) osc.frequency.exponentialRampToValueAtTime(slideTo, now + dur);
        g.gain.setValueAtTime(gain, now);
        g.gain.exponentialRampToValueAtTime(0.0001, now + dur);
        osc.connect(g).connect(c.destination);
        osc.start(now);
        osc.stop(now + dur);
      };
      if (delayMs > 0) setTimeout(run, delayMs);
      else run();
    };

    const getProfile = () => (state?.prefs?.skin || 'ps5').toLowerCase();

    const emit = (eventName, payload = {}) => {
      const list = hooks[eventName];
      if (Array.isArray(list)) {
        list.forEach((fn) => { try { fn({ event: eventName, skin: getProfile(), ...payload }); } catch {} });
      }
    };

    const play = {
      move: () => {
        const p = getProfile();
        if (p === 'switch') {
          tone(760, 0.032, 'triangle', 0.036, 980);
        } else if (p === 'xbox') {
          tone(210, 0.048, 'sine', 0.045, 310);
          tone(540, 0.03, 'triangle', 0.02, 620, 12);
        } else if (p === 'orbit') {
          tone(520, 0.042, 'sine', 0.03, 680);
        } else if (p === 'xmb') {
          tone(1180, 0.028, 'sine', 0.032, 1480);
          tone(2360, 0.018, 'triangle', 0.014, 2100, 8);
        } else if (p === 'ps5') {
          tone(460, 0.065, 'sine', 0.028, 540);
          tone(920, 0.055, 'sine', 0.012, 1080, 10);
        } else {
          tone(420, 0.055, 'triangle', 0.032, 520);
        }
        emit('move');
      },
      confirm: () => {
        const p = getProfile();
        if (p === 'switch') {
          tone(680, 0.055, 'triangle', 0.048, 880);
          tone(1046.5, 0.09, 'sine', 0.042, 1175, 45);
        } else if (p === 'xbox') {
          tone(260, 0.075, 'sine', 0.055, 390);
          tone(520, 0.11, 'triangle', 0.04, 660, 48);
        } else if (p === 'orbit') {
          tone(587.3, 0.07, 'sine', 0.042, 740);
          tone(880, 0.12, 'sine', 0.038, 1046, 52);
        } else if (p === 'xmb') {
          tone(880, 0.065, 'sine', 0.036, 1174.6);
          tone(1318.5, 0.12, 'sine', 0.028, 1760, 42);
        } else if (p === 'ps5') {
          tone(523.25, 0.10, 'sine', 0.042, 659.25);
          tone(783.99, 0.15, 'sine', 0.035, 1046.5, 58);
        } else {
          tone(523.25, 0.09, 'sine', 0.05, 659.25);
          tone(783.99, 0.14, 'sine', 0.045, null, 60);
        }
        emit('confirm');
      },
      back: () => {
        const p = getProfile();
        if (p === 'switch') {
          tone(520, 0.05, 'triangle', 0.04, 340);
        } else if (p === 'xbox') {
          tone(310, 0.075, 'sine', 0.045, 170);
        } else if (p === 'ps5') {
          tone(410, 0.095, 'sine', 0.035, 240);
        } else {
          tone(360, 0.09, 'sine', 0.04, 210);
        }
        emit('back');
      },
      tab: () => {
        const p = getProfile();
        if (p === 'switch') tone(620, 0.045, 'triangle', 0.035, 820);
        else if (p === 'xbox') tone(280, 0.06, 'sine', 0.04, 420);
        else tone(480, 0.06, 'sine', 0.032, 640);
        emit('tab');
      },
      drawer: () => {
        const p = getProfile();
        if (p === 'ps5') { tone(320, 0.12, 'sine', 0.038, 560); tone(640, 0.11, 'sine', 0.018, 860, 35); }
        else tone(290, 0.12, 'triangle', 0.045, 520);
        emit('drawer');
      },
      skinSwitch: (skinName) => {
        tone(392, 0.07, 'sine', 0.04, 587.3);
        tone(783.99, 0.12, 'sine', 0.035, 987.7, 55);
        emit('skinSwitch', { targetSkin: skinName });
      },
      bigPictureEnter: () => {
        tone(261.6, 0.14, 'sine', 0.045, 392);
        tone(523.25, 0.18, 'sine', 0.04, 783.99, 75);
        tone(1046.5, 0.24, 'sine', 0.025, null, 155);
        emit('bigPictureEnter');
      },
      bigPictureExit: () => {
        tone(523.25, 0.11, 'sine', 0.04, 329.6);
        tone(329.6, 0.14, 'sine', 0.035, 220, 65);
        emit('bigPictureExit');
      },
      xmbIntro: () => {
        tone(220, 0.45, 'sine', 0.032, 329.6);
        tone(440, 0.50, 'sine', 0.025, 659.25, 70);
        tone(880, 0.55, 'triangle', 0.018, 1318.5, 160);
        emit('xmbIntro');
      },
      registerHook: (eventName, fn) => {
        if (!eventName || typeof fn !== 'function') return () => {};
        (hooks[eventName] ||= []).push(fn);
        return () => { hooks[eventName] = (hooks[eventName] || []).filter((x) => x !== fn); };
      }
    };

    window.LumeSfxHooks = { on: play.registerHook };
    return play;
  })();

  // State
  const TABS = ['inicio', 'trofeus', 'consoles', 'lojas', 'biblioteca', 'multimidia', 'transmitir', 'sistema'];
  const THEMES = ['aurora', 'obsidian', 'solar', 'mint'];
  const SKINS = ['ps5', 'xmb', 'orbit', 'lume', 'bigpicture', 'shelf3d', 'xbox', 'switch', 'sidebar'];
  const CUSTOM_HOME_SKINS = new Set(['lume', 'xmb', 'orbit', 'bigpicture', 'shelf3d', 'xbox', 'switch', 'sidebar']);

  const state = {
    games: [],
    emulators: [],
    fps: { enabled: false, style: 'lume', corner: 'tl', presentMonInstalled: false },
    padFocusIdx: -1,
    skinIndex: 0,
    xmbCatIndex: 0,
    xmbGameIndex: 0,
    xmbIntroPlayed: false,
    epicFree: [],
    prevRunningName: null,
    bpWideFirst: false,
    orbitFilter: 'all',
    sidebarFilter: 'all',
    shelfFilter: 'all',
    detailsGame: null,
    inspect3DGame: null,
    inspect3DOpened: false,
    inspect3DFlipped: false,
    rows: [],
    dockGames: [],
    dockIndex: 0, // 0 = Welcome Hub, 1..N = dock game tiles
    homeZone: 'dock', // 'dock' | 'rows'
    rowIndex: 0,
    colIndex: 0,
    selectedGame: null,
    activeTab: 'inicio',
    crSubTab: 'consoles',
    sysSubTab: 'appearance',
    libFilter: 'all',
    libStatus: 'all',
    libPlatform: 'all',
    searchQuery: '',
    centralOpen: false,
    biosOpen: true,
    fullscreen: true,
    running: { running: false },
    gameMode: { active: false, isAdmin: false },
    portable: false,
    sysinfo: null,
    storage: null,
    trophies: { totalPlatinum: 0, totalGold: 0, totalSilver: 0, totalBronze: 0, totalUnlocked: 0, totalAvailable: 0, completionPct: 0, games: [] },
    selectedTrophyGameId: null,
    activeProfile: { id: 'default', name: 'Jogador 1', avatarColor: '#7c5cff', avatarIcon: '⚡' },
    profiles: [],
    askProfileOnStartup: false,
    newProfileIcon: '🎮',
    newProfileColor: '#7c5cff',
    artColors: {},
    backdropSlot: 'a',
    backdropUrl: '',
    recompLoaded: false,
    recompOrigin: 'all',
    recompSort: 'popular',
    recompSearch: '',
    recompItems: [],
    recompOrigins: [],
    recompTotal: 0,
    scanCandidates: [],
    scanSelected: new Set(),
    coversGame: null,
    coversKind: 'grid',
    coversSearchResults: [],
    coversSelectedProvider: null,
    accounts: {},
    selectedStorePanel: 'all',
    storesTab: 'deals',
    dealsStore: 'all',
    dealsSort: 'dealrating',
    dealsSearch: '',
    dealsLoaded: false,
    dealsItems: [],
    brDealsLoaded: false,
    brDealsItems: [],
    currentDealBestUrl: '',
    currentDealBestTab: 'steam',
    storeLibFilter: 'all',
    storeLibSearch: '',
    ctxGame: null,
    prefs: {
      theme: 'aurora',
      skin: 'ps5',
      bigPicture: false,
      coverStyle: 'poster',
      sounds: true,
      fullscreen: true,
      bootBios: true,
      dynamicCoverGlow: true,
      clock24h: true,
      fpsOverlayEnabled: false,
      fpsOverlayStyle: 'lume',
      fpsOverlayCorner: 'tl',
      fpsOverlayScale: 1.0,
      fpsOverlayOpacity: 0.94,
      nativeToastsEnabled: true,
      autoPerformanceMode: true,
      steamGridDbApiKey: '',
      favorites: [],
      recent: [],
      playCounts: {},
      lastPlayed: {}
    }
  };

  const $ = (sel) => document.querySelector(sel);
  const $$ = (sel) => Array.from(document.querySelectorAll(sel));

  function formatBytes(b) {
    if (!b || b <= 0) return '';
    const gb = b / (1024 ** 3);
    return gb >= 1 ? `${gb.toFixed(1)} GB` : `${Math.round(b / (1024 ** 2))} MB`;
  }

  function showToast(title, body = '') {
    const stack = $('#toast-stack');
    const el = document.createElement('div');
    el.className = 'toast';
    el.innerHTML = `<strong>${escapeHtml(title)}</strong>${body ? `<span>${escapeHtml(body)}</span>` : ''}`;
    stack.appendChild(el);
    setTimeout(() => {
      el.style.opacity = '0';
      el.style.transform = 'translateX(24px)';
      el.style.transition = 'all 0.25s ease';
      setTimeout(() => el.remove(), 260);
    }, 3200);
  }

  function escapeHtml(s) {
    return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  // Clock & Date
  function updateClock() {
    const now = new Date();
    const opts = state.prefs.clock24h
      ? { hour: '2-digit', minute: '2-digit', hour12: false }
      : { hour: 'numeric', minute: '2-digit', hour12: true };
    $('#clock').textContent = now.toLocaleTimeString('pt-BR', opts);
    const dateEl = $('#date-label');
    if (dateEl) {
      const wd = now.toLocaleDateString('pt-BR', { weekday: 'short' }).replace('.', '');
      const dm = now.toLocaleDateString('pt-BR', { day: 'numeric', month: 'short' }).replace('.', '');
      dateEl.textContent = `${wd}, ${dm}`;
    }
    const skinClock = $('#skin-clock');
    if (skinClock) skinClock.textContent = $('#clock').textContent;
  }
  setInterval(() => {
    if (document.hidden || window.__lumeHibernated) return;
    updateClock();
  }, 5000);

  function fmtCompactNum(n) {
    const num = Number(n || 0);
    if (num >= 1000) return `${(num / 1000).toFixed(1).replace('.', ',')}k`;
    return String(num);
  }

  // Apply Visual Preferences
  function applyPrefs() {
    document.body.dataset.theme = state.prefs.theme || 'aurora';
    document.body.dataset.skin = state.prefs.skin || 'lume';
    document.body.dataset.bigpicture = state.prefs.bigPicture ? 'true' : 'false';
    document.body.classList.toggle('bp-mode', !!state.prefs.bigPicture);
    document.body.dataset.cover = state.prefs.coverStyle || 'poster';
    syncBigPictureChrome();
    if (typeof applyAdaptiveDisplayLayout === 'function') applyAdaptiveDisplayLayout();

    $$('#skin-picker button').forEach((b) => b.classList.toggle('active', b.dataset.skinOpt === (state.prefs.skin || 'lume')));
    $$('#theme-picker button').forEach((b) => b.classList.toggle('active', b.dataset.themeOpt === state.prefs.theme));
    $$('#cover-picker button').forEach((b) => b.classList.toggle('active', b.dataset.coverOpt === state.prefs.coverStyle));
    $$('#fps-style-picker button').forEach((b) => b.classList.toggle('active', b.dataset.fstyle === (state.prefs.fpsOverlayStyle || 'lume')));
    $$('#fps-corner-picker button').forEach((b) => b.classList.toggle('active', b.dataset.fcorner === (state.prefs.fpsOverlayCorner || 'tl')));
    const scPct = Math.round((Number(state.prefs.fpsOverlayScale) || 1.0) * 100);
    const opPct = Math.round((Number(state.prefs.fpsOverlayOpacity) || 0.94) * 100);
    if ($('#fps-scale-range')) $('#fps-scale-range').value = String(scPct);
    if ($('#fps-scale-val')) $('#fps-scale-val').textContent = `${scPct}%`;
    if ($('#fps-opacity-range')) $('#fps-opacity-range').value = String(opPct);
    if ($('#fps-opacity-val')) $('#fps-opacity-val').textContent = `${opPct}%`;

    const setToggle = (id, on, onTxt = 'Ligado', offTxt = 'Desligado') => {
      const btn = $(id);
      if (!btn) return;
      btn.classList.toggle('on', !!on);
      btn.textContent = on ? onTxt : offTxt;
    };

    setToggle('#toggle-bigpicture', state.prefs.bigPicture);
    setToggle('#toggle-dynamic-glow', state.prefs.dynamicCoverGlow !== false);
    setToggle('#toggle-ask-profile', state.askProfileOnStartup);
    setToggle('#toggle-fps-overlay', state.fps.enabled);
    setToggle('#toggle-native-toasts', state.prefs.nativeToastsEnabled !== false);
    setToggle('#toggle-auto-perf', state.prefs.autoPerformanceMode !== false);
    setToggle('#toggle-sounds', state.prefs.sounds);
    setToggle('#toggle-xmb-ambient', state.prefs.xmbAmbientAudio !== false);
    setToggle('#toggle-auto-save-backup', state.prefs.autoSaveBackup !== false);
    setToggle('#toggle-bios', state.prefs.bootBios);
    window.LumeI18n?.applyLanguage(state.prefs.language || 'pt-BR');
    setToggle('#toggle-fullscreen', state.fullscreen);
    setToggle('#toggle-clock', state.prefs.clock24h, '24h', '12h');
    $('#q-sounds')?.classList.toggle('active', state.prefs.sounds);
    $('#q-fullscreen')?.classList.toggle('active', state.fullscreen);
    $('#q-fps')?.classList.toggle('active', state.fps.enabled);
    $('#q-benchmarks')?.classList.toggle('active', state.fps.enabled && state.fps.style === 'benchmarks');
    $('#q-bigpicture')?.classList.toggle('active', !!state.prefs.bigPicture);

    if ($('#presentmon-status')) {
      $('#presentmon-status').textContent = state.fps.presentMonInstalled
        ? (state.fps.hasEtwPermission
            ? '● Intel PresentMon 2.6.0 (ETW) liberado — mede FPS sem Admin e sem RivaTuner!'
            : '⚠️ PresentMon instalado — clique em "🔑 Liberar FPS (ETW)" uma única vez para medir FPS sem RivaTuner')
        : 'Intel PresentMon ETW não baixado (exibindo CPU/RAM; clique para ativar FPS real sem RivaTuner)';
    }
    if ($('#btn-install-presentmon')) {
      $('#btn-install-presentmon').textContent = state.fps.presentMonInstalled ? '✓ PresentMon OK' : '⬇ PresentMon';
      $('#btn-install-presentmon').classList.toggle('on', !!state.fps.presentMonInstalled);
    }
    if ($('#btn-grant-etw')) {
      const hasEtw = !!state.fps.hasEtwPermission;
      $('#btn-grant-etw').textContent = hasEtw ? '✓ ETW Liberado' : '🔑 Liberar FPS (ETW)';
      $('#btn-grant-etw').classList.toggle('on', hasEtw);
    }

    if ($('#sys-sgdb-key')) $('#sys-sgdb-key').value = state.prefs.steamGridDbApiKey || '';
    if ($('#sys-rawg-key')) $('#sys-rawg-key').value = state.prefs.rawgApiKey || '';
    if ($('#covers-api-key')) $('#covers-api-key').value = state.prefs.steamGridDbApiKey || '';
    updateCoverSourceBadge();
    renderHeaderProfile();
    syncCustomHomeChrome();
    applyDynamicAccent(state.selectedGame);
    updateClock();
  }

  function isCustomHomeSkinActive() {
    return state.activeTab === 'inicio' && CUSTOM_HOME_SKINS.has(state.prefs.skin || 'lume');
  }

  function syncCustomHomeChrome() {
    const active = isCustomHomeSkinActive();
    document.body.classList.toggle('custom-home-active', active);
    $('#skin-stage')?.classList.toggle('hidden', !active);
    $('#default-home-wrap')?.classList.toggle('hidden', active);
  }

  function renderGamepadStatus(connected, slot, battery) {
    const ind = $('#pad-indicator');
    if (!ind) return;
    ind.classList.toggle('connected', !!connected);
    $('#pad-label').textContent = connected ? `Controle #${(slot ?? 0) + 1}` : 'Teclado';
    const batEl = $('#pad-battery');
    if (batEl) {
      if (!connected) batEl.textContent = '';
      else {
        const iconMap = { wired: '🔌', full: '🔋100%', medium: '🔋65%', low: '🪫25%', empty: '🪫!' };
        batEl.textContent = iconMap[battery] || '';
      }
    }
  }

  function renderHeaderProfile() {
    const p = state.activeProfile || { name: 'Perfil', avatarColor: '#7c5cff', avatarIcon: '⚡' };
    const av = $('#hdr-avatar');
    if (av) {
      av.textContent = p.avatarIcon || '⚡';
      av.style.background = p.avatarColor || '#7c5cff';
    }
    if ($('#hdr-profile-name')) $('#hdr-profile-name').textContent = p.name || 'Perfil';
    if ($('#stores-profile-label')) $('#stores-profile-label').textContent = p.name || 'Perfil';
  }

  function updateCoverSourceBadge() {
    const b = $('#covers-source-badge');
    if (!b) return;
    const hasKey = !!(state.prefs.steamGridDbApiKey && state.prefs.steamGridDbApiKey.trim());
    b.textContent = hasKey ? 'STEAMGRIDDB API v2' : 'MODO PÚBLICO (STEAM)';
  }

  function hexToRgbStr(hex) {
    const clean = String(hex || '').replace('#', '');
    if (clean.length !== 6) return '124, 92, 255';
    const n = parseInt(clean, 16);
    return `${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}`;
  }

  function getGameColor(game) {
    if (!game) return null;
    const cached = state.artColors[game.id];
    if (cached && cached.hex) return cached;
    if (game.accentHue) {
      return {
        hex: game.accentHue,
        secondaryHex: game.accentHue,
        rgb: hexToRgbStr(game.accentHue)
      };
    }
    return null;
  }

  function applyCardColor(gameId, color) {
    if (!color || !color.hex) return;
    $$(`.game-card[data-game-id="${CSS.escape(gameId)}"]`).forEach((card) => {
      card.style.setProperty('--card-accent', color.hex);
      card.style.setProperty('--card-rgb', color.rgb || hexToRgbStr(color.hex));
    });
  }

  function applyDynamicAccent(game) {
    const root = document.body.style;
    if (state.prefs.dynamicCoverGlow === false || !game) {
      root.removeProperty('--active-accent');
      root.removeProperty('--active-accent-2');
      root.removeProperty('--active-rgb');
      return;
    }
    const color = getGameColor(game);
    if (!color) return;
    root.setProperty('--active-accent', color.hex);
    root.setProperty('--active-accent-2', color.secondaryHex || color.hex);
    root.setProperty('--active-rgb', color.rgb || hexToRgbStr(color.hex));
  }

  async function ensureGameColor(game) {
    if (!game || state.artColors[game.id]) return;
    const artUrl = game.coverUrl || game.headerUrl || game.heroUrl;
    if (!artUrl) return;
    const res = await invoke('art:color', { id: game.id, url: artUrl });
    if (res && res.ok && res.color) {
      state.artColors[game.id] = res.color;
      applyCardColor(game.id, res.color);
      if (state.selectedGame && state.selectedGame.id === game.id) {
        applyDynamicAccent(game);
      }
    }
  }

  function setBackdropImage(url) {
    const nextUrl = url || '';
    if (nextUrl === state.backdropUrl) return;
    state.backdropUrl = nextUrl;

    const layerA = $('#backdrop-a');
    const layerB = $('#backdrop-b');
    if (!layerA || !layerB) return;

    if (!nextUrl) {
      layerA.classList.remove('visible');
      layerB.classList.remove('visible');
      return;
    }

    const incoming = state.backdropSlot === 'a' ? layerB : layerA;
    const outgoing = state.backdropSlot === 'a' ? layerA : layerB;
    state.backdropSlot = state.backdropSlot === 'a' ? 'b' : 'a';

    const probe = new Image();
    probe.onload = () => {
      if (state.backdropUrl !== nextUrl) return;
      incoming.style.backgroundImage = `url("${nextUrl}")`;
      requestAnimationFrame(() => {
        incoming.classList.add('visible');
        outgoing.classList.remove('visible');
      });
    };
    probe.onerror = () => {
      if (state.backdropUrl !== nextUrl) return;
      outgoing.classList.remove('visible');
    };
    probe.src = nextUrl;
  }

  async function savePrefs() {
    applyPrefs();
    await invoke('prefs:save', state.prefs);
  }

  // Build Home Rows
  function buildRows() {
    // Home screen displays ONLY installed games; non-installed games remain organized in Biblioteca & Lojas
    const installedGames = state.games.filter((g) => g.installed !== false);
    const byId = new Map(installedGames.map((g) => [g.id, g]));
    const favGames = (state.prefs.favorites || []).map((id) => byId.get(id)).filter(Boolean);
    const recentGames = (state.prefs.recent || []).map((id) => byId.get(id)).filter(Boolean);
    const steamGames = installedGames.filter((g) => g.platform === 'steam');
    const xboxGames = installedGames.filter((g) => g.platform === 'xbox');
    const epicGames = installedGames.filter((g) => g.platform === 'epic');
    const gogGames = installedGames.filter((g) => g.platform === 'gog');
    const primeGames = installedGames.filter((g) => g.platform === 'prime');
    const recompGames = installedGames.filter((g) => g.platform === 'recomp');
    const emuGames = installedGames.filter((g) => g.platform === 'emulator');
    const eaGames = installedGames.filter((g) => g.platform === 'ea');
    const customGames = installedGames.filter((g) => g.platform === 'custom');

    const rows = [];
    if (favGames.length) rows.push({ id: 'favs', title: 'Favoritos', games: favGames });
    if (recentGames.length) rows.push({ id: 'recent', title: 'Jogados Recentemente', games: recentGames });
    if (installedGames.length) rows.push({ id: 'installed', title: 'Instalados no PC', games: installedGames });
    if (emuGames.length) rows.push({ id: 'emulator', title: 'Consoles Clássicos (Emuladores)', games: emuGames });
    if (recompGames.length) rows.push({ id: 'recomp', title: 'Recompilações Nativas (RecompLauncher)', games: recompGames });
    if (steamGames.length && steamGames.length !== installedGames.length) rows.push({ id: 'steam', title: 'Steam', games: steamGames });
    if (xboxGames.length) rows.push({ id: 'xbox', title: 'XBOX', games: xboxGames });
    if (epicGames.length) rows.push({ id: 'epic', title: 'Epic Games', games: epicGames });
    if (gogGames.length) rows.push({ id: 'gog', title: 'GOG Galaxy', games: gogGames });
    if (primeGames.length) rows.push({ id: 'prime', title: 'Prime Gaming / Amazon Luna', games: primeGames });
    if (eaGames.length) rows.push({ id: 'ea', title: 'EA App', games: eaGames });
    if (customGames.length) rows.push({ id: 'custom', title: 'Adicionados Localmente', games: customGames });

    state.rows = rows;
    if (state.rowIndex >= rows.length) state.rowIndex = Math.max(0, rows.length - 1);
    const curRow = rows[state.rowIndex];
    if (curRow && state.colIndex >= curRow.games.length) state.colIndex = Math.max(0, curRow.games.length - 1);
  }

  function createGameCard(game, onFocus, onLaunch) {
    const card = document.createElement('div');
    const isInstalled = game.installed !== false;
    card.className = 'game-card ' + (isInstalled ? 'is-installed' : 'not-installed');
    card.dataset.gameId = game.id;

    const initColor = getGameColor(game);
    if (initColor) {
      card.style.setProperty('--card-accent', initColor.hex);
      card.style.setProperty('--card-rgb', initColor.rgb || hexToRgbStr(initColor.hex));
    }

    const monogram = (game.name || 'L').split(/\s+/).slice(0, 2).map((w) => w[0] || '').join('').toUpperCase();
    const isFav = (state.prefs.favorites || []).includes(game.id);

    card.innerHTML = `
      <div class="card-fallback" style="background: linear-gradient(155deg, ${game.accentHue}38 0%, #0d1018 75%);">
        <span class="card-fallback-monogram">${escapeHtml(monogram)}</span>
      </div>
      ${game.coverUrl ? `<img src="${escapeHtml(game.coverUrl)}" alt="${escapeHtml(game.name)}" loading="lazy" />` : ''}
      <div class="card-overlay">
        <div class="card-top">
          <span class="card-plat">${escapeHtml(game.platformLabel)}</span>
          ${!isInstalled
            ? '<span class="card-cloud-badge">☁ INSTALAR</span>'
            : `<span class="card-installed-badge">${isFav ? '♥ ' : '● '}PRONTO</span>`}
        </div>
        <div class="card-name">${escapeHtml(game.name)}</div>
      </div>
    `;

    const img = card.querySelector('img');
    if (img) {
      img.addEventListener('error', () => {
        if (!img.dataset.fallbackTried && game.platform === 'steam' && game.appId) {
          img.dataset.fallbackTried = '1';
          img.src = `https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/${game.appId}/header.jpg`;
          return;
        }
        img.remove();
      });
    }

    card.addEventListener('mouseenter', () => onFocus(card));
    card.addEventListener('click', () => {
      closeContextMenu();
      if (state.selectedGame && state.selectedGame.id === game.id) {
        onLaunch(game);
      } else {
        onFocus(card);
        SFX.move();
      }
    });
    card.addEventListener('dblclick', () => onLaunch(game));
    card.addEventListener('contextmenu', (e) => {
      e.preventDefault();
      e.stopPropagation();
      onFocus(card);
      openContextMenu(e, game);
    });
    return card;
  }

  function renderHome() {
    syncCustomHomeChrome();
    if (isCustomHomeSkinActive()) {
      renderCustomSkinHome();
      return;
    }

    buildRows();
    renderHomeDock();
    renderWelcomeHub();

    const container = $('#rows-container');
    container.innerHTML = '';

    if (!state.rows.length) {
      container.innerHTML = `
        <div class="empty-state">
          <h3>Nenhum jogo detectado automaticamente</h3>
          <p style="margin: 10px 0 18px;">Clique em <strong>Adicionar jogos</strong> ou <strong>Varrer PC</strong> acima para trazer sua biblioteca para o LUME CONSOLE.</p>
          <button class="btn-primary" id="empty-add-btn">＋ Adicionar Primeiro Jogo</button>
        </div>
      `;
      $('#empty-add-btn')?.addEventListener('click', addCustomGame);
    } else {
      state.rows.forEach((row, rIdx) => {
        const sec = document.createElement('div');
        sec.className = 'row-section';
        sec.dataset.row = String(rIdx);
        sec.innerHTML = `
          <div class="row-header">
            <h3 class="row-title">${escapeHtml(row.title)}</h3>
            <span class="row-count">${row.games.length} ${row.games.length === 1 ? 'título' : 'títulos'}</span>
          </div>
          <div class="row-track"></div>
        `;
        const track = sec.querySelector('.row-track');
        row.games.forEach((game, cIdx) => {
          const card = createGameCard(
            game,
            () => { state.homeZone = 'rows'; setHomeFocus(rIdx, cIdx, false); },
            (g) => launchGame(g)
          );
          track.appendChild(card);
        });
        container.appendChild(sec);
      });
    }

    if (state.homeZone === 'dock') {
      setDockFocus(state.dockIndex, false);
    } else {
      setHomeFocus(state.rowIndex, state.colIndex, false);
    }
  }

  function renderHomeDock() {
    const dock = $('#home-dock');
    if (!dock) return;

    // Home top dock shows ONLY installed games (recent -> favorites -> installed)
    const installedOnly = state.games.filter((g) => g.installed !== false);
    const byId = new Map(installedOnly.map((g) => [g.id, g]));
    const ordered = [];
    const seen = new Set();
    const pushIf = (g) => { if (g && g.installed !== false && !seen.has(g.id)) { seen.add(g.id); ordered.push(g); } };

    (state.prefs.recent || []).forEach((id) => pushIf(byId.get(id)));
    (state.prefs.favorites || []).forEach((id) => pushIf(byId.get(id)));
    installedOnly.forEach(pushIf);
    state.dockGames = ordered.slice(0, 14);

    if (state.dockIndex > state.dockGames.length) state.dockIndex = 0;

    dock.innerHTML = '';

    // Tile #0: LUME Welcome Hub
    const wWrap = document.createElement('div');
    wWrap.className = 'dock-tile-wrap';
    wWrap.dataset.dockIdx = '0';
    wWrap.innerHTML = `
      <div class="dock-tile welcome-tile" title="Bem-vindo ao LUME CONSOLE">
        <img src="./lume-icon.svg" alt="LUME" />
      </div>
      <span class="dock-label">Bem-vindo, ${escapeHtml(state.activeProfile?.name || 'Jogador')}</span>
    `;
    wWrap.addEventListener('click', () => { state.homeZone = 'dock'; setDockFocus(0, true); });
    dock.appendChild(wWrap);

    // Tiles #1..N: Game Icons
    state.dockGames.forEach((game, i) => {
      const idx = i + 1;
      const wrap = document.createElement('div');
      wrap.className = 'dock-tile-wrap';
      wrap.dataset.dockIdx = String(idx);
      const col = getGameColor(game);
      const monogram = (game.name || 'L').slice(0, 2).toUpperCase();
      wrap.innerHTML = `
        <div class="dock-tile" style="${col ? `--card-accent:${col.hex};--card-rgb:${col.rgb};` : ''}">
          ${game.coverUrl
            ? `<img src="${escapeHtml(game.coverUrl)}" alt="${escapeHtml(game.name)}" />`
            : `<span style="font-weight:800;font-size:1.1rem;opacity:.65;">${escapeHtml(monogram)}</span>`}
        </div>
        <span class="dock-label">${escapeHtml(game.name)}</span>
      `;
      const img = wrap.querySelector('img');
      if (img) img.addEventListener('error', () => img.remove());

      wrap.addEventListener('click', () => {
        closeContextMenu();
        if (state.homeZone === 'dock' && state.dockIndex === idx) {
          launchGame(game);
        } else {
          state.homeZone = 'dock';
          setDockFocus(idx, true);
        }
      });
      wrap.addEventListener('dblclick', () => launchGame(game));
      wrap.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        e.stopPropagation();
        state.homeZone = 'dock';
        setDockFocus(idx, false);
        openContextMenu(e, game);
      });
      dock.appendChild(wrap);
    });
  }

  function setDockFocus(idx, playSound = true) {
    const maxIdx = state.dockGames.length;
    idx = Math.max(0, Math.min(maxIdx, idx));
    state.dockIndex = idx;
    state.homeZone = 'dock';

    $$('#rows-container .game-card.focused').forEach((el) => el.classList.remove('focused'));
    $$('#home-dock .dock-tile-wrap').forEach((w) => {
      const isMe = Number(w.dataset.dockIdx) === idx;
      w.classList.toggle('focused', isMe);
      w.querySelector('.dock-tile')?.classList.toggle('focused', isMe);
      if (isMe) w.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
    });

    if (playSound) SFX.move();

    if (idx === 0) {
      $('#welcome-hub')?.classList.remove('hidden');
      $('#hero-panel')?.classList.add('hidden');
      // Ambient backdrop from most recent game or first game with hero art
      const bgGame = getPrimaryRecentGame() || state.games.find((g) => g.heroUrl || g.coverUrl) || null;
      state.selectedGame = bgGame;
      setBackdropImage(bgGame ? (bgGame.heroUrl || bgGame.headerUrl || bgGame.coverUrl) : '');
      applyDynamicAccent(bgGame);
    } else {
      $('#welcome-hub')?.classList.add('hidden');
      $('#hero-panel')?.classList.remove('hidden');
      updateHero(state.dockGames[idx - 1]);
    }
  }

  function getPrimaryRecentGame() {
    const byId = new Map(state.games.map((g) => [g.id, g]));
    for (const id of (state.prefs.recent || [])) {
      if (byId.has(id)) return byId.get(id);
    }
    return state.games.find((g) => g.installed !== false) || state.games[0] || null;
  }

  function renderWelcomeHub() {
    // 1. Trophies Widget
    const t = state.trophies || {};
    $('#w-trophy-pct').textContent = `${t.completionPct ?? 0}%`;
    $('#w-plat').textContent = fmtCompactNum(t.totalPlatinum || 0);
    $('#w-gold').textContent = fmtCompactNum(t.totalGold || 0);
    $('#w-silver').textContent = fmtCompactNum(t.totalSilver || 0);
    $('#w-bronze').textContent = fmtCompactNum(t.totalBronze || 0);

    // 2. Storage Widget
    const st = state.storage;
    if (st) {
      if (st.totalFreeTb >= 1) {
        $('#w-storage-free').textContent = Number(st.totalFreeTb).toFixed(2).replace('.', ',');
        $('#w-storage-unit').textContent = 'TB livres';
      } else {
        $('#w-storage-free').textContent = Math.round(st.totalFreeGb || 0);
        $('#w-storage-unit').textContent = 'GB livres';
      }

      const drivesBox = $('#w-storage-drives');
      drivesBox.innerHTML = (st.drives || []).slice(0, 4).map((d) => {
        const gPct = Math.max(0, Math.min(100, d.gamesPct || 0));
        const lumePct = d.letter === 'C:' ? 1.5 : 0;
        const oPct = Math.max(0, Math.min(100 - gPct - lumePct, d.otherPct || 0));
        const freeLabel = d.freeGb >= 1000 ? `${(d.freeGb / 1024).toFixed(2).replace('.', ',')} TB` : `${Math.round(d.freeGb)} GB`;
        return `
          <div class="sdrive-row">
            <strong>${escapeHtml(d.letter)}</strong>
            <div class="sdrive-track">
              <div class="sdrive-seg-games" style="width:${gPct}%"></div>
              <div class="sdrive-seg-lume" style="width:${lumePct}%"></div>
              <div class="sdrive-seg-other" style="width:${oPct}%"></div>
            </div>
            <span>${freeLabel}</span>
          </div>
        `;
      }).join('');
    }

    // 3. Featured Widget (Always a random high-reputation game with artwork — never alphabetical #1!)
    renderFeaturedWidget();

    // 4. Recently Played Widget
    const recent = getPrimaryRecentGame();
    if (recent) {
      const tr = (state.trophies?.games || []).find((x) => x.GameId === recent.id || x.gameId === recent.id);
      const lastTs = state.prefs.lastPlayed?.[recent.id];
      const when = lastTs
        ? new Date(lastTs).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' })
        : (recent.installed === false ? 'Na conta' : 'Pronto');
      const plays = state.prefs.playCounts?.[recent.id] || 0;
      const mins = recent.playtimeMinutes || 0;
      const timeTxt = mins >= 60
        ? `⏱ ${(mins / 60).toFixed(1)} h`
        : mins > 0
          ? `⏱ ${mins} min`
          : plays > 0 ? `▶ ${plays}x jogado` : 'Pronto para iniciar';

      $('#w-recent-when').textContent = when;
      $('#w-recent-title').textContent = recent.name;
      $('#w-recent-time').textContent = timeTxt;
      $('#w-recent-trophy').textContent = tr ? `🏆 ${tr.unlocked}/${tr.total}` : `🏷 ${recent.platformLabel}`;
      $('#w-recent-bar').style.width = `${tr ? tr.percent : (plays > 0 ? 18 : 0)}%`;
      $('#w-recent-play').textContent = recent.installed === false ? '⬇ Instalar' : '▶ Jogar';
      $('#w-recent-play').onclick = () => launchGame(recent);

      const rArt = recent.heroUrl || recent.headerUrl || recent.coverUrl;
      $('#w-recent-bg').style.backgroundImage = rArt ? `url("${rArt}")` : 'none';

      const thumbs = $('#w-recent-thumbs');
      const byId = new Map(state.games.map((g) => [g.id, g]));
      const others = (state.prefs.recent || []).map((id) => byId.get(id)).filter((g) => g && g.id !== recent.id).slice(0, 3);
      thumbs.innerHTML = '';
      others.forEach((og) => {
        const div = document.createElement('div');
        div.className = 'recent-thumb';
        div.title = og.name;
        div.innerHTML = og.coverUrl ? `<img src="${escapeHtml(og.coverUrl)}" alt="${escapeHtml(og.name)}" />` : '';
        div.addEventListener('click', () => launchGame(og));
        thumbs.appendChild(div);
      });
    }
  }

  function setHomeFocus(rIdx, cIdx, playSound = true) {
    if (!state.rows.length) return;
    rIdx = Math.max(0, Math.min(state.rows.length - 1, rIdx));
    const row = state.rows[rIdx];
    cIdx = Math.max(0, Math.min(row.games.length - 1, cIdx));

    state.homeZone = 'rows';
    state.rowIndex = rIdx;
    state.colIndex = cIdx;
    const game = row.games[cIdx];

    $$('#home-dock .dock-tile-wrap.focused').forEach((w) => {
      w.classList.remove('focused');
      w.querySelector('.dock-tile')?.classList.remove('focused');
    });
    $('#welcome-hub')?.classList.add('hidden');
    $('#hero-panel')?.classList.remove('hidden');

    $$('#rows-container .game-card.focused').forEach((el) => el.classList.remove('focused'));
    const sec = $(`#rows-container .row-section[data-row="${rIdx}"]`);
    const card = sec?.querySelectorAll('.game-card')[cIdx];
    if (card) {
      card.classList.add('focused');
      card.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
    }

    if (playSound) SFX.move();
    updateHero(game);
  }

  function updateHero(game) {
    const changed = state.selectedGame?.id !== game?.id;
    state.selectedGame = game;
    if (!game) {
      $('#hero-platform').textContent = 'LUME';
      $('#hero-size').textContent = '';
      $('#hero-plays').textContent = '';
      $('#hero-title').textContent = 'Sua Central de Jogos no PC';
      $('#hero-sub').textContent = 'Adicione jogos locais ou instale títulos na Steam/Epic para aparecerem automaticamente.';
      setBackdropImage('');
      applyDynamicAccent(null);
      $('#btn-remove').classList.add('hidden');
      return;
    }

    if (changed) {
      const hero = $('#hero-panel');
      hero.classList.remove('swapping');
      void hero.offsetWidth;
      hero.classList.add('swapping');
    }

    const plays = state.prefs.playCounts?.[game.id] || 0;
    const isFav = (state.prefs.favorites || []).includes(game.id);
    const isInstalled = game.installed !== false;
    const hrs = game.playtimeMinutes ? `${(game.playtimeMinutes / 60).toFixed(1)}h jogadas` : '';

    $('#hero-platform').textContent = game.platformLabel + (isInstalled ? '' : ' · NA CONTA');
    $('#hero-size').textContent = isInstalled ? formatBytes(game.sizeBytes) : 'Não instalado no PC';
    $('#hero-plays').textContent = hrs || (plays > 0 ? `${plays}x iniciado` : (isInstalled ? 'Pronto para jogar' : 'Disponível para instalar'));
    const tr = (state.trophies?.games || []).find((x) => x.gameId === game.id);
    if ($('#hero-trophy-chip')) {
      $('#hero-trophy-chip').textContent = tr ? `🏆 ${tr.unlocked}/${tr.total} (${tr.percent}%)` : '';
    }
    $('#hero-title').textContent = game.name;
    $('#hero-sub').textContent = isInstalled
      ? (game.installDir || game.exePath || game.launchUri || 'Biblioteca detectada automaticamente')
      : `Jogo presente na sua conta ${game.platformLabel}. Clique em Instalar para baixar direto pelo LUME CONSOLE.`;
    $('#btn-play').textContent = isInstalled ? '▶ Jogar' : '⬇ Instalar';
    $('#btn-fav').textContent = isFav ? '♥ Favorito' : '♡ Favoritar';
    $('#btn-folder').classList.toggle('hidden', !isInstalled || (!game.installDir && !game.exePath));
    $('#btn-remove').classList.toggle('hidden', !game.isCustom);

    const art = game.heroUrl || game.headerUrl || game.coverUrl;
    setBackdropImage(art);
    applyDynamicAccent(game);
    ensureGameColor(game);
  }

  const LIB_STATUS_FILTERS = new Set(['all', 'installed', 'not-installed', 'recent-acquired', 'favs']);

  function getGamesMatchingLibStatus() {
    const favSet = new Set(state.prefs.favorites || []);
    return state.games.filter((g) => {
      if (state.libStatus === 'favs') return favSet.has(g.id);
      if (state.libStatus === 'installed') return g.installed !== false;
      if (state.libStatus === 'not-installed') return g.installed === false;
      return true;
    });
  }

  function syncLibFilterPillsUi() {
    $$('#filter-pills .pill').forEach((p) => {
      const f = p.dataset.filter;
      if (f === 'all') {
        p.classList.toggle('active', state.libStatus === 'all' && state.libPlatform === 'all');
      } else if (LIB_STATUS_FILTERS.has(f)) {
        p.classList.toggle('active', state.libStatus === f);
      } else {
        p.classList.toggle('active', state.libPlatform === f);
      }
    });
  }

  function renderLibStorePills() {
    const bar = $('#lib-store-pills');
    if (!bar) return;
    const statusPool = getGamesMatchingLibStatus();
    const countOf = (id) => id === 'all' ? statusPool.length : statusPool.filter((g) => g.platform === id).length;
    const defs = [
      { id: 'all', icon: '✦', label: 'Todos' },
      { id: 'steam', icon: '🎮', label: 'Steam' },
      { id: 'epic', icon: '⬛', label: 'Epic' },
      { id: 'gog', icon: '🟣', label: 'GOG' },
      { id: 'xbox', icon: '🟢', label: 'XBOX' },
      { id: 'prime', icon: '👑', label: 'Prime' },
      { id: 'ea', icon: '🔺', label: 'EA' },
      { id: 'emulator', icon: '🕹', label: 'Emuladores' },
      { id: 'recomp', icon: '⚡', label: 'Recomps' },
      { id: 'custom', icon: '💻', label: 'PC Local' }
    ];
    bar.innerHTML = defs.map((d) => `
      <button class="orbit-store-pill ${state.libPlatform === d.id ? 'active' : ''}" data-lsp="${d.id}">
        <span>${d.icon}</span>
        <span>${d.label}</span>
        <span class="osp-cnt">${countOf(d.id)}</span>
      </button>
    `).join('');
    bar.querySelectorAll('[data-lsp]').forEach((b) => b.addEventListener('click', () => {
      state.libPlatform = b.dataset.lsp;
      state.libFilter = state.libPlatform !== 'all' ? state.libPlatform : state.libStatus;
      syncLibFilterPillsUi();
      SFX.move();
      renderLibrary();
    }));

    // Dedicated sub-bar when filtering "Para Instalar", "Instalados" or "Favoritos" so user can pick exact platform cleanly!
    const subBar = $('#lib-status-plat-bar');
    if (subBar) {
      if (state.libStatus === 'all') {
        subBar.classList.add('hidden');
      } else {
        const statusMeta = {
          'not-installed': '☁ Não instalados por plataforma:',
          'recent-acquired': '🆕 Adquiridos recentemente por plataforma:',
          installed: '✓ Instalados por plataforma:',
          favs: '♥ Favoritos por plataforma:'
        }[state.libStatus] || 'Filtrar por plataforma:';
        const platDefs = defs.filter((d) => d.id === 'all' || countOf(d.id) > 0 || state.libPlatform === d.id);
        subBar.innerHTML = `
          <span>${statusMeta}</span>
          ${platDefs.map((d) => `
            <button class="pill ${state.libPlatform === d.id ? 'active' : ''}" data-sub-plat="${d.id}">
              ${d.id === 'all' ? 'Todas' : d.label} <strong>(${countOf(d.id)})</strong>
            </button>`).join('')}
          <button class="pill" data-sub-plat="reset" style="margin-left:auto;">✕ Limpar</button>
        `;
        subBar.classList.remove('hidden');
        subBar.querySelectorAll('[data-sub-plat]').forEach((btn) => btn.addEventListener('click', () => {
          const val = btn.dataset.subPlat;
          if (val === 'reset') {
            state.libStatus = 'all';
            state.libPlatform = 'all';
            state.libFilter = 'all';
          } else {
            state.libPlatform = val;
            state.libFilter = val !== 'all' ? val : state.libStatus;
          }
          syncLibFilterPillsUi();
          SFX.move();
          renderLibrary();
        }));
      }
    }
  }

  const gridObservers = new WeakMap();
  function renderCardGridChunked(grid, list, onFocus, onLaunch, batchSize = 60) {
    const prevObs = gridObservers.get(grid);
    if (prevObs) { try { prevObs.disconnect(); } catch {} gridObservers.delete(grid); }

    grid.innerHTML = '';
    let rendered = 0;

    function appendNextBatch() {
      const sentinel = grid.querySelector('.grid-load-sentinel');
      if (sentinel) sentinel.remove();

      const frag = document.createDocumentFragment();
      const end = Math.min(list.length, rendered + batchSize);
      for (let i = rendered; i < end; i++) {
        const game = list[i];
        const card = createGameCard(game, (el) => onFocus(el, game), onLaunch);
        if (rendered === 0 && i < 18) {
          card.style.setProperty('--ripple-i', String(i));
          card.classList.add('ripple-in');
        }
        frag.appendChild(card);
      }
      rendered = end;
      grid.appendChild(frag);

      if (rendered < list.length) {
        const s = document.createElement('div');
        s.className = 'grid-load-sentinel';
        s.style.cssText = 'grid-column:1/-1;height:28px;text-align:center;font-size:0.78rem;color:var(--muted);padding:4px;';
        s.textContent = `Mostrando ${rendered} de ${list.length} jogos...`;
        grid.appendChild(s);

        if ('IntersectionObserver' in window) {
          const obs = new IntersectionObserver((entries) => {
            if (entries.some((e) => e.isIntersecting)) {
              obs.disconnect();
              appendNextBatch();
            }
          }, { rootMargin: '400px' });
          obs.observe(s);
          gridObservers.set(grid, obs);
        }
      }
    }

    appendNextBatch();
  }

  function renderLibrary() {
    syncLibFilterPillsUi();
    renderLibStorePills();
    const grid = $('#library-grid');
    $('#lib-recomp-bar')?.classList.toggle('hidden', state.libPlatform !== 'recomp');
    const q = state.searchQuery.trim().toLowerCase();
    const favSet = new Set(state.prefs.favorites || []);

    const filtered = state.games.filter((g) => {
      if (state.libStatus === 'favs' && !favSet.has(g.id)) return false;
      if (state.libStatus === 'installed' && g.installed === false) return false;
      if (state.libStatus === 'not-installed' && g.installed !== false) return false;
      if (state.libPlatform !== 'all' && g.platform !== state.libPlatform) return false;
      if (q && !g.name.toLowerCase().includes(q) && !g.platformLabel.toLowerCase().includes(q)) return false;
      return true;
    });

    if (state.libStatus === 'recent-acquired') {
      filtered.sort((a, b) => (b.acquiredAt || 0) - (a.acquiredAt || 0));
    }

    if (!filtered.length) {
      const storeLabels = {
        steam: 'Steam', xbox: 'XBOX', epic: 'Epic Games',
        gog: 'GOG Galaxy', prime: 'Prime Gaming / Luna', ea: 'EA App'
      };
      const stLabel = storeLabels[state.libPlatform];
      if (stLabel && !q && state.libStatus === 'all') {
        const canQuick = ['steam', 'xbox', 'epic', 'gog'].includes(state.libPlatform);
        grid.innerHTML = `
          <div class="empty-state" style="grid-column: 1 / -1; display:flex; flex-direction:column; align-items:center; gap:12px; padding:28px 18px;">
            <div style="font-size:1.05rem; font-weight:700;">Nenhum jogo de <strong>${stLabel}</strong> carregado ainda</div>
            <div style="color:var(--muted); font-size:0.86rem; max-width:560px; text-align:center;">
              Clique abaixo para fazer login e capturar sua biblioteca <strong>automaticamente</strong> (instalados e para instalar) ou detectar caches locais do launcher no PC.
            </div>
            <div style="display:flex; gap:10px; flex-wrap:wrap; justify-content:center; margin-top:4px;">
              <button id="btn-lib-empty-login" class="btn-primary">🔑 Conectar e Sincronizar ${stLabel}</button>
              ${canQuick ? `<button id="btn-lib-empty-quick" class="btn-ghost">↻ Detectar Cache Local</button>` : ''}
              <button id="btn-lib-empty-stores" class="btn-ghost">🏬 Ir para Lojas &amp; Contas</button>
            </div>
          </div>`;
        $('#btn-lib-empty-login')?.addEventListener('click', () => loginStore(state.libPlatform));
        $('#btn-lib-empty-quick')?.addEventListener('click', () => syncStore(state.libPlatform));
        $('#btn-lib-empty-stores')?.addEventListener('click', () => { switchTab('lojas'); applyStoresSubTab('accounts'); });
      } else {
        grid.innerHTML = `<div class="empty-state" style="grid-column: 1 / -1;">Nenhum jogo encontrado com a combinação de filtros atual.</div>`;
      }
      return;
    }

    renderCardGridChunked(
      grid,
      filtered,
      (el, game) => {
        $$('#library-grid .game-card.focused').forEach((c) => c.classList.remove('focused'));
        el.classList.add('focused');
        updateHero(game);
      },
      (g) => launchGame(g)
    );
  }

  function renderStores() {
    const defs = [
      { id: 'steam', name: 'Steam', supportsLogin: true, supportsQuickSync: true, desc: 'Leitura local (VDF/ACF) + login para sincronizar toda a biblioteca da conta e instalar via steam://install.' },
      { id: 'xbox', name: 'XBOX', supportsLogin: true, supportsQuickSync: true, desc: 'Detecção local + biblioteca XBOX no PC com capas HD e instalação direta pelo app Xbox.' },
      { id: 'epic', name: 'Epic Games', supportsLogin: true, supportsQuickSync: true, desc: 'Detecção automática (Manifests, LauncherInstalled, catcache & Heroic) + captura automática via login.' },
      { id: 'gog', name: 'GOG Galaxy', supportsLogin: true, supportsQuickSync: true, desc: 'Detecção automática (Registro, goggame-*.info, Galaxy DB & Heroic) + captura automática via login.' },
      { id: 'prime', name: 'Prime Gaming / Luna', supportsLogin: true, supportsQuickSync: false, desc: 'Biblioteca Amazon Games local + login Prime Gaming e acesso rápido ao Amazon Luna.' },
      { id: 'recomp', name: 'Recomps (RecompLauncher)', supportsLogin: false, supportsQuickSync: false, desc: 'Base viva de +2.400 recompilações e ports nativos de PC vindos de recomplauncher.com.' },
      { id: 'ea', name: 'EA App', supportsLogin: true, supportsQuickSync: false, desc: 'Detecção de instalações locais + login na conta EA para sincronizar e instalar seus jogos.' },
      { id: 'custom', name: 'PC Local (+ Jogos)', supportsLogin: false, supportsQuickSync: false, desc: 'Executáveis (.exe), atalhos ou jogos descobertos pela varredura do PC.' }
    ];

    const grid = $('#stores-grid');
    grid.innerHTML = defs.map((d) => {
      const storeGames = state.games.filter((g) => g.platform === d.id);
      const installedCount = storeGames.filter((g) => g.installed !== false).length;
      const cloudCount = storeGames.filter((g) => g.installed === false).length;
      const acc = state.accounts?.[d.id];
      const connected = !!(acc && acc.connected);

      const statusHtml = (d.supportsLogin || d.catalogToggle)
        ? `<div class="store-status ${connected ? 'connected' : ''}">${connected ? `● ${escapeHtml(acc.displayName || 'Ativo')}` : (d.catalogToggle ? '○ Oculto' : '○ Não conectado')}</div>`
        : '';

      const primaryBtn = d.id === 'custom'
        ? `<button class="btn-ghost" data-open-store="custom">＋ Adicionar .exe</button>`
        : d.id === 'recomp'
          ? `<button class="btn-ghost" data-open-store="recomp">Abrir Catálogo Recomps</button>`
          : `<button class="btn-ghost" data-open-store="${d.id}">Ver Biblioteca</button>`;

      const shoppableStores = new Set(['steam', 'epic', 'gog', 'xbox', 'prime', 'ea']);
      const shopBtn = shoppableStores.has(d.id)
        ? `<button class="btn-ghost" style="padding:8px 12px; font-size:0.82rem;" data-store-shop="${d.id}" title="Abrir loja dentro do app para comprar ou resgatar jogos">🛒 Loja</button>`
        : '';

      const loginBtns = d.catalogToggle ? `
        <button class="btn-primary" style="padding:8px 14px; font-size:0.82rem;" data-store-sync="${d.id}">${connected ? '↻ Atualizar Game Pass' : '❎ Carregar Game Pass'}</button>
        ${connected ? `<button class="btn-ghost danger" style="padding:8px 12px; font-size:0.82rem;" data-store-disconnect="${d.id}">Ocultar</button>` : ''}
      ` : (d.supportsLogin ? `
        <button class="btn-primary" style="padding:8px 14px; font-size:0.82rem;" data-store-login="${d.id}">${connected ? '🔑 Conta / Sincronizar' : '🔑 Fazer Login'}</button>
        ${shopBtn}
        ${d.supportsQuickSync ? `<button class="btn-ghost" style="padding:8px 12px; font-size:0.82rem;" data-store-sync="${d.id}" title="Sincronizar biblioteca agora">↻</button>` : ''}
        ${connected ? `<button class="btn-ghost danger" style="padding:8px 12px; font-size:0.82rem;" data-store-disconnect="${d.id}">Sair</button>` : ''}
      ` : `${shopBtn}`);

      return `
        <div class="store-card ${state.selectedStorePanel === d.id ? 'active-store' : ''}" data-select-store="${d.id}" style="cursor:pointer;">
          <div style="display:flex; justify-content:space-between; align-items:center; gap:8px; flex-wrap:wrap;">
            <h3>${d.name}</h3>
            ${statusHtml}
          </div>
          <div class="store-stats-row">
            <div class="store-count">${installedCount}</div>
            <span class="store-subcount">instalado(s)${cloudCount > 0 ? ` · <strong>+${cloudCount} não instalado(s)</strong>` : ''}</span>
          </div>
          <p style="color: var(--muted); font-size: 0.85rem;">${d.desc}</p>
          <div style="margin-top: auto; padding-top: 10px; display:flex; gap:8px; flex-wrap:wrap;">
            ${loginBtns}
            ${primaryBtn}
          </div>
        </div>
      `;
    }).join('');

    grid.querySelectorAll('.store-card').forEach((card) => {
      card.addEventListener('click', (e) => {
        if (e.target.closest('button')) return;
        const id = card.dataset.selectStore;
        if (id && id !== 'recomp') {
          state.selectedStorePanel = state.selectedStorePanel === id ? 'all' : id;
          renderStores();
        }
      });
    });

    grid.querySelectorAll('[data-open-store]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const id = btn.dataset.openStore;
        if (id === 'custom') addCustomGame();
        else if (id === 'recomp') switchTab('recomps');
        else {
          state.selectedStorePanel = id;
          state.storeLibFilter = 'all';
          $$('#store-lib-status-pills .pill').forEach((p) => p.classList.toggle('active', p.dataset.stFilter === 'all'));
          renderStores();
          $('#store-library-section')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
        }
      });
    });

    grid.querySelectorAll('[data-store-login]').forEach((btn) => {
      btn.addEventListener('click', () => loginStore(btn.dataset.storeLogin));
    });
    grid.querySelectorAll('[data-store-shop]').forEach((btn) => {
      btn.addEventListener('click', () => {
        SFX.confirm();
        invoke('store:open-browser', { store: btn.dataset.storeShop });
        showToast('Loja Integrada 🛒', `Abrindo ${btn.dataset.storeShop.toUpperCase()} dentro do launcher...`);
      });
    });
    grid.querySelectorAll('[data-store-sync]').forEach((btn) => {
      btn.addEventListener('click', () => syncStore(btn.dataset.storeSync));
    });
    grid.querySelectorAll('[data-store-disconnect]').forEach((btn) => {
      btn.addEventListener('click', () => disconnectStore(btn.dataset.storeDisconnect));
    });

    renderStoreLibraryGrid();
  }

  function renderStoreLibraryGrid() {
    const grid = $('#store-library-grid');
    if (!grid) return;

    const storeNames = {
      all: 'Todas as Lojas Conectadas',
      steam: 'Steam',
      xbox: 'XBOX',
      epic: 'Epic Games',
      gog: 'GOG Galaxy',
      prime: 'Prime Gaming / Luna',
      ea: 'EA App',
      custom: 'PC Local'
    };

    const q = (state.storeLibSearch || '').trim().toLowerCase();
    const list = state.games.filter((g) => {
      if (state.selectedStorePanel !== 'all' && g.platform !== state.selectedStorePanel) return false;
      if (state.storeLibFilter === 'installed' && g.installed === false) return false;
      if (state.storeLibFilter === 'not-installed' && g.installed !== false) return false;
      if (q && !g.name.toLowerCase().includes(q)) return false;
      return true;
    });

    if (state.storeLibFilter === 'recent-acquired') {
      list.sort((a, b) => (b.acquiredAt || 0) - (a.acquiredAt || 0));
    }

    const inst = list.filter((g) => g.installed !== false).length;
    const cloud = list.filter((g) => g.installed === false).length;
    $('#store-lib-title').textContent = `📚 ${storeNames[state.selectedStorePanel] || state.selectedStorePanel.toUpperCase()} (${list.length})`;
    $('#store-lib-sub').textContent = `${inst} instalado(s) · ${cloud} não instalado(s) disponíveis para instalar direto pelo LUME CONSOLE.`;

    grid.innerHTML = '';
    if (!list.length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Nenhum jogo listado nesta seleção. Clique em <strong>🔑 Fazer Login</strong> na loja desejada e depois em <strong>✓ Sincronizar Biblioteca</strong> para carregar seus jogos instalados e não instalados.</div>`;
      return;
    }

    renderCardGridChunked(
      grid,
      list,
      (el, game) => {
        $$('#store-library-grid .game-card.focused').forEach((c) => c.classList.remove('focused'));
        el.classList.add('focused');
        state.selectedGame = game;
      },
      (g) => launchGame(g)
    );
  }

  async function loginStore(store) {
    SFX.confirm();
    showToast(`Login ${store.toUpperCase()}`, 'Abrindo janela de login — clique em "Sincronizar Biblioteca" ao concluir.');
    const res = await invoke('store:login', { store });
    if (res) {
      if (res.accounts) state.accounts = res.accounts;
      if (res.storage) state.storage = res.storage;
      if (res.games) state.games = res.games;
      state.selectedStorePanel = store;
      state.storeLibFilter = 'all';
      $$('#store-lib-status-pills .pill').forEach((p) => p.classList.toggle('active', p.dataset.stFilter === 'all'));
      renderHome();
      renderLibrary();
      renderStores();
      if (res.ok) {
        SFX.confirm();
        $('#store-library-section')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
      }
      showToast(res.ok ? 'Biblioteca sincronizada!' : 'Login da loja', res.message || '');
    }
  }

  async function syncStore(store) {
    showToast(`Sincronizando ${store.toUpperCase()}...`, 'Buscando jogos da sua conta.');
    const res = await invoke('store:sync', { store });
    if (res) {
      if (res.accounts) state.accounts = res.accounts;
      if (res.games) state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      if (res.ok) SFX.confirm();
      showToast(res.ok ? 'Biblioteca sincronizada!' : 'Sincronização', res.message || '');
    }
  }

  async function disconnectStore(store) {
    const res = await invoke('store:disconnect', { store });
    if (res && res.ok) {
      if (res.accounts) state.accounts = res.accounts;
      if (res.games) state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      SFX.back();
      showToast('Conta desconectada', res.message || '');
    }
  }

  // ── Non-Store Game Check (manual, PC deep-scan, recomps, emulators/ROMs) ──
  const STORE_PLATFORMS = new Set(['steam', 'xbox', 'gamepass', 'epic', 'gog', 'prime', 'ea']);
  function isNonStoreGame(game) {
    if (!game) return false;
    const plat = (game.platform || '').toLowerCase();
    return !!game.isCustom || !STORE_PLATFORMS.has(plat);
  }

  function openRenameGameModal(game) {
    if (!game || !isNonStoreGame(game)) return;
    state.renameGame = game;
    const modal = $('#rename-game-modal');
    const input = $('#rename-game-input');
    const sub = $('#rename-modal-sub');
    if (!modal || !input) return;
    if (sub) sub.textContent = `${game.platformLabel || 'Jogo Local'} · Alterar nome de exibição na biblioteca.`;
    input.value = game.name || '';
    modal.classList.remove('hidden');
    SFX.drawer();
    setTimeout(() => {
      input.focus();
      input.select();
    }, 30);
  }

  function closeRenameGameModal() {
    $('#rename-game-modal')?.classList.add('hidden');
    state.renameGame = null;
  }

  async function saveRenameGame() {
    const game = state.renameGame;
    const input = $('#rename-game-input');
    if (!game || !input) return;
    const newName = (input.value || '').trim();
    if (!newName) {
      showToast('Nome inválido', 'Digite um nome para o jogo.');
      input.focus();
      return;
    }
    const res = await invoke('game:rename', { id: game.id, name: newName });
    if (res && res.ok) {
      if (Array.isArray(res.games)) state.games = res.games;
      const updated = state.games.find((x) => x.id === game.id) || { ...game, name: newName };
      if (state.selectedGame?.id === game.id) state.selectedGame = updated;
      closeRenameGameModal();
      renderHome();
      renderLibrary();
      renderStores();
      renderConsolesView();
      if (state.detailsGame?.id === game.id && !$('#details-modal')?.classList.contains('hidden')) {
        openDetailsModal(updated);
      }
      SFX.confirm();
      showToast('Jogo renomeado', updated.name);
    } else {
      showToast('Erro ao renomear', res?.message || 'Não foi possível salvar o novo nome.');
    }
  }

  // ── Right-Click Context Menu for Game Cards ──
  function openContextMenu(ev, game) {
    const menu = $('#game-context-menu');
    if (!menu || !game) return;
    state.ctxGame = game;

    const isInstalled = game.installed !== false;
    const isFav = (state.prefs.favorites || []).includes(game.id);
    const hasFolder = isInstalled && !!(game.installDir || game.exePath);
    const canRename = isNonStoreGame(game);

    $('#ctx-header').textContent = game.name;
    $('#ctx-primary').textContent = isInstalled ? '▶ Jogar' : '⬇ Instalar pelo LUME';
    const renameBtn = $('#ctx-rename');
    if (renameBtn) renameBtn.classList.toggle('hidden', !canRename);
    const folderBtn = $('#ctx-folder');
    folderBtn.disabled = !hasFolder;
    folderBtn.textContent = hasFolder ? '📁 Abrir Pasta de Instalação' : '📁 Pasta indisponível (não instalado)';
    $('#ctx-fav').textContent = isFav ? '♥ Remover dos Favoritos' : '♡ Favoritar';
    $('#ctx-remove').classList.toggle('hidden', !game.isCustom);

    menu.classList.remove('hidden');
    const rect = menu.getBoundingClientRect();
    const x = Math.min(ev.clientX, window.innerWidth - rect.width - 12);
    const y = Math.min(ev.clientY, window.innerHeight - rect.height - 12);
    menu.style.left = `${Math.max(8, x)}px`;
    menu.style.top = `${Math.max(8, y)}px`;
    SFX.move();
  }

  function closeContextMenu() {
    $('#game-context-menu')?.classList.add('hidden');
    state.ctxGame = null;
  }

  // ── RecompLauncher Catalog ──
  async function loadRecompCatalog(force = false) {
    const grid = $('#recomp-grid');
    if (!state.recompLoaded || force) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Carregando base de dados oficial do RecompLauncher...</div>`;
    }
    const res = await invoke('recomp:catalog', {
      force,
      search: state.recompSearch,
      origin: state.recompOrigin,
      sort: state.recompSort,
      limit: 72
    });
    if (!res || !res.ok) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Não foi possível carregar o catálogo: ${escapeHtml(res?.error || 'sem conexão')}.</div>`;
      return;
    }
    state.recompLoaded = true;
    state.recompItems = res.items || [];
    state.recompOrigins = res.origins || [];
    state.recompTotal = res.total || state.recompItems.length;
    $('#recomp-meta').textContent = `Base oficial RecompLauncher · ${state.recompTotal} recompilações/ports Windows catalogados${res.updated ? ` (atualizado em ${res.updated.slice(0, 10)})` : ''}.`;
    renderRecompOrigins();
    renderRecomps();
  }

  function renderRecompOrigins() {
    const bar = $('#recomp-origins');
    if (!bar) return;
    const basePills = [
      { id: 'all', label: 'Todos' },
      { id: 'installed', label: 'Instalados' },
      ...state.recompOrigins.map((o) => ({ id: o, label: o.toUpperCase() }))
    ];
    bar.innerHTML = basePills
      .map((p) => `<button class="pill ${state.recompOrigin === p.id ? 'active' : ''}" data-origin="${escapeHtml(p.id)}">${escapeHtml(p.label)}</button>`)
      .join('');
    bar.querySelectorAll('.pill').forEach((btn) => {
      btn.addEventListener('click', () => {
        state.recompOrigin = btn.dataset.origin;
        SFX.move();
        loadRecompCatalog(false);
      });
    });
  }

  function renderRecomps() {
    const grid = $('#recomp-grid');
    if (!state.recompItems.length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Nenhuma recompilação encontrada para esse filtro.</div>`;
      return;
    }

    grid.innerHTML = state.recompItems.map((r) => `
      <div class="recomp-card" data-recomp-id="${escapeHtml(r.id)}">
        <div class="recomp-media">
          ${r.hero || r.cover ? `<img src="${escapeHtml(r.hero || r.cover)}" alt="${escapeHtml(r.name)}" loading="lazy" />` : ''}
          <div class="recomp-media-overlay">
            <div style="display:flex; gap:6px; flex-wrap:wrap;">
              <span class="card-plat">${escapeHtml((r.origin || 'PC').toUpperCase())}</span>
              ${r.isNew ? '<span class="card-cloud-badge">✨ NOVO</span>' : ''}
              ${r.rating > 0 ? `<span class="card-plat" style="color:#fbbf24;">★ ${Math.round(r.rating)}</span>` : ''}
            </div>
            ${r.installed ? '<span class="badge-good">INSTALADO</span>' : (r.version ? `<span class="card-plat">v${escapeHtml(r.version)}</span>` : '')}
          </div>
        </div>
        <div class="recomp-body">
          <div class="recomp-title">${escapeHtml(r.name)}</div>
          <div class="recomp-sub">${escapeHtml(r.game)}${r.downloads ? ` · ${Number(r.downloads).toLocaleString('pt-BR')} downloads` : ''}${r.added && state.recompSort === 'new' ? ` · Adicionado ${escapeHtml(r.added)}` : (r.size ? ` · ${escapeHtml(r.size)}` : '')}</div>
          <div class="recomp-blurb">${escapeHtml(r.blurb || r.needs || 'Port/recompilação nativa para PC.')}</div>
          <div class="recomp-actions">
            ${r.installed
              ? `<button class="btn-primary" data-rc-play="${escapeHtml(r.installedGameId)}">▶ Jogar</button>`
              : `<button class="btn-primary" data-rc-dl="${escapeHtml(r.id)}">⬇ Instalar</button>`}
            <button class="btn-ghost" data-rc-link="${escapeHtml(r.id)}">🔗 Vincular .exe</button>
            <button class="btn-ghost" data-rc-gh="${escapeHtml(r.id)}">↗ GitHub</button>
          </div>
        </div>
      </div>
    `).join('');

    grid.querySelectorAll('img').forEach((img) => img.addEventListener('error', () => img.remove()));
    grid.querySelectorAll('[data-rc-play]').forEach((b) => b.addEventListener('click', () => {
      const g = state.games.find((x) => x.id === b.dataset.rcPlay);
      if (g) launchGame(g);
    }));
    grid.querySelectorAll('[data-rc-dl]').forEach((b) => b.addEventListener('click', () => downloadRecomp(b.dataset.rcDl)));
    grid.querySelectorAll('[data-rc-link]').forEach((b) => b.addEventListener('click', () => linkRecomp(b.dataset.rcLink)));
    grid.querySelectorAll('[data-rc-gh]').forEach((b) => b.addEventListener('click', () => invoke('recomp:open-releases', { id: b.dataset.rcGh })));
  }

  async function downloadRecomp(recompId) {
    const bar = $('#recomp-progress');
    bar.classList.remove('hidden');
    $('#recomp-progress-label').textContent = 'Iniciando download do GitHub Releases...';
    $('#recomp-progress-pct').textContent = '5%';
    $('#recomp-progress-fill').style.width = '5%';

    const res = await invoke('recomp:download', { id: recompId });
    setTimeout(() => bar.classList.add('hidden'), 1800);

    if (res && res.ok) {
      if (res.games) {
        state.games = res.games;
        renderHome();
        renderLibrary();
        renderStores();
      }
      SFX.confirm();
      showToast('Recomp instalado!', res.message || '');
      loadRecompCatalog(false);
    } else {
      showToast('RecompLauncher', res?.message || 'Não foi possível instalar automaticamente.');
    }
  }

  async function linkRecomp(recompId) {
    const res = await invoke('recomp:link', { id: recompId });
    if (res && res.ok) {
      if (res.games) {
        state.games = res.games;
        renderHome();
        renderLibrary();
        renderStores();
      }
      SFX.confirm();
      showToast('Recomp vinculado!', res.message || '');
      loadRecompCatalog(false);
    }
  }

  // ── Deep PC Game Scanner Modal ──
  function openScanModal(autoStart = false, pickFolder = false) {
    $('#scan-modal').classList.remove('hidden');
    SFX.drawer();
    if (autoStart || pickFolder) runPcScan(pickFolder);
  }

  function closeScanModal() {
    $('#scan-modal').classList.add('hidden');
  }

  async function runPcScan(pickFolder) {
    const bar = $('#scan-progress');
    const box = $('#scan-results');
    bar.classList.remove('hidden');
    $('#scan-progress-label').textContent = pickFolder ? 'Escolha a pasta para varrer...' : 'Varrendo discos fixos...';
    $('#scan-progress-pct').textContent = '10%';
    $('#scan-progress-fill').style.width = '10%';

    const res = await invoke('scan:pc', { pickFolder });
    if (res?.cancelled) {
      bar.classList.add('hidden');
      return;
    }

    setTimeout(() => bar.classList.add('hidden'), 1200);
    state.scanCandidates = res?.candidates || [];
    state.scanSelected = new Set(state.scanCandidates.map((c) => c.exePath));
    renderScanResults();
  }

  function renderScanResults() {
    const box = $('#scan-results');
    const selBtn = $('#btn-scan-select-all');
    if (!state.scanCandidates.length) {
      box.innerHTML = `<div class="empty-state">Nenhum jogo novo encontrado nessa varredura. Tente clicar em <strong>📂 Escolher Pasta...</strong> e selecionar diretamente a pasta dos seus jogos.</div>`;
      selBtn.classList.add('hidden');
      updateScanFooter();
      return;
    }

    selBtn.classList.remove('hidden');
    box.innerHTML = state.scanCandidates.map((c, idx) => `
      <label class="scan-row">
        <input type="checkbox" data-scan-idx="${idx}" ${state.scanSelected.has(c.exePath) ? 'checked' : ''} />
        <div class="scan-row-info">
          <strong>${escapeHtml(c.name)}</strong>
          <small>${escapeHtml(c.exePath)}</small>
        </div>
        <span class="meta-chip">${formatBytes(c.exeSizeBytes)}</span>
      </label>
    `).join('');

    box.querySelectorAll('input[type="checkbox"]').forEach((chk) => {
      chk.addEventListener('change', () => {
        const item = state.scanCandidates[Number(chk.dataset.scanIdx)];
        if (!item) return;
        if (chk.checked) state.scanSelected.add(item.exePath);
        else state.scanSelected.delete(item.exePath);
        updateScanFooter();
      });
    });
    updateScanFooter();
  }

  function updateScanFooter() {
    const count = state.scanSelected.size;
    $('#scan-count').textContent = `${count} selecionado(s)`;
    $('#btn-scan-import').disabled = count === 0;
  }

  async function importScannedGames() {
    const items = state.scanCandidates.filter((c) => state.scanSelected.has(c.exePath));
    if (!items.length) return;
    const res = await invoke('scan:import', { items });
    if (res && res.ok) {
      if (res.games) {
        state.games = res.games;
        renderHome();
        renderLibrary();
        renderStores();
      }
      SFX.confirm();
      showToast('Jogos importados!', `${res.addedCount} jogo(s) adicionado(s) à biblioteca.`);
      closeScanModal();
    }
  }

  // ── SteamGridDB Cover Finder Modal ──
  function openCoversModal(game, initialKind = 'grid') {
    if (!game) {
      showToast('Selecione um jogo primeiro', 'Foque um jogo para trocar a capa ou o fundo.');
      return;
    }
    state.coversGame = game;
    state.coversKind = initialKind === 'hero' ? 'hero' : 'grid';
    state.coversProvider = 'all';
    state.coversSearchResults = [];
    state.coversSelectedProvider = null;

    $('#covers-target-label').textContent = `Editando arte de: ${game.name}`;
    $('#covers-query').value = game.name;
    $('#covers-api-key').value = state.prefs.steamGridDbApiKey || '';
    updateCoverSourceBadge();
    $$('#covers-kind-picker button').forEach((b) => b.classList.toggle('active', b.dataset.kind === state.coversKind));
    $$('#covers-provider-picker button').forEach((b) => b.classList.toggle('active', b.dataset.cprov === 'all'));
    $('#covers-assets-grid').classList.toggle('hero-mode', state.coversKind === 'hero');
    $('#covers-modal').classList.remove('hidden');
    SFX.drawer();
    searchCovers();
  }

  function closeCoversModal() {
    $('#covers-modal').classList.add('hidden');
  }

  async function saveSteamGridDbKey(key) {
    const res = await invoke('covers:save-key', { apiKey: key });
    if (res && res.ok) {
      state.prefs.steamGridDbApiKey = key.trim();
      applyPrefs();
      SFX.confirm();
      showToast('SteamGridDB atualizado', res.hasKey ? 'API Key salva! Buscando direto na SteamGridDB v2.' : 'Chave removida (usando modo público).');
      if (!$('#covers-modal').classList.contains('hidden')) searchCovers();
    }
  }

  async function saveRawgApiKey(key) {
    const res = await invoke('covers:save-key', { rawgApiKey: key });
    if (res && res.ok) {
      state.prefs.rawgApiKey = key.trim();
      applyPrefs();
      SFX.confirm();
      showToast('RAWG.io atualizado', res.hasRawgKey ? 'API Key RAWG.io salva e ativa na busca multi-fonte!' : 'Chave RAWG removida.');
    }
  }

  async function searchCovers() {
    const query = $('#covers-query').value.trim();
    if (!query) return;
    const row = $('#covers-games-row');
    const grid = $('#covers-assets-grid');
    row.innerHTML = '';
    const prov = state.coversProvider || 'all';
    grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Buscando "${escapeHtml(query)}" em ${prov === 'all' ? 'SteamGridDB + Libretro + GOG + XBOX + Steam' : prov.toUpperCase()}...</div>`;

    const hint = state.coversGame && ['emulator', 'recomp'].includes(state.coversGame.platform)
      ? (state.coversGame.appId || state.coversGame.platformLabel || state.coversGame.platform)
      : null;

    const res = await invoke('covers:search', { query, source: prov, platformHint: hint });
    if (!res || !res.ok) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">${escapeHtml(res?.error || 'Erro ao buscar capas.')}</div>`;
      return;
    }

    state.coversSearchResults = res.games || [];
    if (!state.coversSearchResults.length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Nenhum jogo encontrado para "${escapeHtml(query)}". Tente simplificar o nome, trocar a fonte acima ou usar <strong>📂 Escolher do PC</strong>.</div>`;
      return;
    }

    row.innerHTML = state.coversSearchResults.map((g, i) => `
      <button class="cover-game-chip ${i === 0 ? 'active' : ''}" data-cg-idx="${i}">
        <span>${escapeHtml(g.name)}</span>
        <small style="opacity:0.68; margin-left:5px; font-weight:700;">· ${escapeHtml(g.sourceLabel || g.source)}</small>
      </button>
    `).join('');

    row.querySelectorAll('.cover-game-chip').forEach((btn) => {
      btn.addEventListener('click', () => {
        row.querySelectorAll('.cover-game-chip').forEach((x) => x.classList.remove('active'));
        btn.classList.add('active');
        loadCoverAssets(state.coversSearchResults[Number(btn.dataset.cgIdx)]);
      });
    });

    loadCoverAssets(state.coversSearchResults[0]);
  }

  async function loadCoverAssets(providerGame) {
    if (!providerGame) return;
    state.coversSelectedProvider = providerGame;
    const grid = $('#covers-assets-grid');
    grid.classList.toggle('hero-mode', state.coversKind === 'hero');
    grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Carregando ${state.coversKind === 'hero' ? 'fundos (Hero)' : 'capas (Grid)'} de ${escapeHtml(providerGame.name)}...</div>`;

    const res = await invoke('covers:assets', {
      providerId: providerGame.id,
      source: providerGame.source,
      kind: state.coversKind
    });

    if (!res || !res.ok || !(res.assets || []).length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Nenhuma arte encontrada nesta categoria.</div>`;
      return;
    }

    grid.innerHTML = res.assets.map((a, i) => `
      <div class="cover-asset-tile" data-asset-idx="${i}" title="Clique para aplicar">
        <img src="${escapeHtml(a.thumb || a.url)}" alt="Arte ${i + 1}" loading="lazy" />
        <div class="cover-asset-meta">
          <span>${a.width && a.height ? `${a.width}×${a.height}` : escapeHtml(a.style || 'HD')}</span>
          <span>${escapeHtml(a.author || a.style || '')}</span>
        </div>
      </div>
    `).join('');

    grid.querySelectorAll('.cover-asset-tile').forEach((tile) => {
      tile.addEventListener('click', () => applyCoverAsset(res.assets[Number(tile.dataset.assetIdx)]));
    });
  }

  async function applyCoverAsset(asset) {
    if (!asset || !state.coversGame) return;
    showToast('Aplicando arte...', state.coversGame.name);
    const res = await invoke('covers:apply', {
      gameId: state.coversGame.id,
      kind: state.coversKind,
      url: asset.url
    });
    handleCoverApplied(res);
  }

  async function pickLocalCover() {
    if (!state.coversGame) return;
    const res = await invoke('covers:pick-local', {
      gameId: state.coversGame.id,
      kind: state.coversKind
    });
    if (!res?.cancelled) handleCoverApplied(res);
  }

  function handleCoverApplied(res) {
    if (!res || !res.ok) {
      showToast('Erro ao aplicar arte', res?.error || 'Tente outra imagem.');
      return;
    }
    if (res.color && state.coversGame) {
      state.artColors[state.coversGame.id] = res.color;
    }
    if (res.games) {
      state.games = res.games;
      const updated = state.games.find((g) => g.id === state.coversGame.id);
      renderHome();
      renderLibrary();
      renderStores();
      if (updated) updateHero(updated);
    }
    SFX.confirm();
    showToast('Arte aplicada!', state.coversKind === 'hero' ? 'Fundo (Hero) atualizado.' : 'Capa e cor do aro atualizadas!');
    closeCoversModal();
  }

  let autoCoversRunning = false;
  async function runAutoCoversDownload() {
    if (autoCoversRunning) {
      showToast('Download de capas em andamento', 'Acompanhe o progresso na barra inferior.');
      return;
    }
    autoCoversRunning = true;
    SFX.confirm();

    const banner = $('#auto-covers-float');
    banner?.classList.remove('hidden');
    if ($('#acf-title')) $('#acf-title').textContent = '✨ Baixando capas ausentes...';
    if ($('#acf-sub')) $('#acf-sub').textContent = 'Mantendo capas existentes e buscando apenas as faltantes...';
    if ($('#acf-pct')) $('#acf-pct').textContent = '0%';
    if ($('#acf-fill')) $('#acf-fill').style.width = '0%';

    const res = await invoke('covers:auto-fetch', {});
    autoCoversRunning = false;
    banner?.classList.add('hidden');

    if (!res || !res.ok) {
      showToast('Capas automáticas', res?.message || 'Não foi possível concluir o download.');
      return;
    }

    if (res.artColors) state.artColors = { ...state.artColors, ...res.artColors };
    if (res.games) {
      state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      if (state.activeTab === 'consoles') renderConsolesView();
    }

    SFX.confirm();
    const unresolved = Array.isArray(res.unresolvedGames) ? res.unresolvedGames : [];
    if (res.total === 0) {
      showToast('Tudo já organizado! ✨', 'Todos os seus jogos já possuem capa e fundo.');
    } else if (res.cancelled) {
      showToast('Download cancelado', `${res.updated || 0} capa(s) salva(s) até o momento.`);
    } else if (unresolved.length > 0) {
      showToast(
        'Capas atualizadas + Busca Web 🌐',
        `${res.updated || 0} baixada(s) automaticamente · ${unresolved.length} sem capa — abrindo miniaturas da Web para você escolher!`
      );
      openGoogleCoverPickerQueue(unresolved);
    } else {
      showToast('Biblioteca organizada! ✨', `${res.updated || 0} capa(s)/fundo(s) HD baixados e cores atualizadas!`);
    }
  }

  // ─── COMPACT GOOGLE / WEB COVER THUMBNAIL PICKER (FALLBACK QUEUE) ───
  const gcpState = { queue: [], index: 0 };

  function closeGoogleCoverPicker() {
    $('#google-cover-picker-modal')?.classList.add('hidden');
    gcpState.queue = [];
    gcpState.index = 0;
  }

  function openGoogleCoverPickerQueue(gamesList) {
    if (!Array.isArray(gamesList) || !gamesList.length) return;
    gcpState.queue = gamesList.slice();
    gcpState.index = 0;
    $('#google-cover-picker-modal')?.classList.remove('hidden');
    loadCurrentGoogleCoverTarget();
  }

  async function loadCurrentGoogleCoverTarget(customQuery) {
    const cur = gcpState.queue[gcpState.index];
    if (!cur) {
      closeGoogleCoverPicker();
      showToast('Capas concluídas! ✨', 'Todas as capas pendentes foram revisadas.');
      return;
    }
    const q = (customQuery ?? cur.name ?? '').trim();
    if ($('#gcp-counter')) $('#gcp-counter').textContent = `${gcpState.index + 1} / ${gcpState.queue.length}`;
    if ($('#gcp-platform')) $('#gcp-platform').textContent = cur.platformLabel || cur.platform || 'PC';
    if ($('#gcp-game-title')) $('#gcp-game-title').textContent = cur.name || 'Jogo';
    if ($('#gcp-query') && customQuery == null) $('#gcp-query').value = cur.name || '';
    if ($('#gcp-status')) $('#gcp-status').textContent = `Buscando miniaturas de capa na Web/Google para "${q}"...`;
    const grid = $('#gcp-grid');
    if (grid) grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1; padding:20px;">🔍 Buscando capas na Web...</div>`;

    const res = await invoke('covers:web-search', {
      query: q,
      platformLabel: cur.platformLabel || cur.platform || '',
      kind: 'grid'
    });
    const assets = (res && res.ok && Array.isArray(res.assets)) ? res.assets : [];
    if (!assets.length) {
      if ($('#gcp-status')) $('#gcp-status').textContent = 'Nenhuma miniatura encontrada. Refine o termo acima, escolha do PC ou pule.';
      if (grid) grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1; padding:20px;">Sem resultados para "${escapeHtml(q)}". Tente simplificar o nome do jogo acima.</div>`;
      return;
    }

    if ($('#gcp-status')) $('#gcp-status').textContent = `${assets.length} miniatura(s) encontrada(s) — clique na capa desejada para aplicar:`;
    if (grid) {
      grid.innerHTML = assets.map((a, idx) => `
        <button class="gcp-thumb-btn" data-gcp-idx="${idx}" title="Clique para aplicar esta capa (${escapeHtml(a.author || 'Web')})">
          <img src="${escapeHtml(a.thumb || a.url)}" alt="" loading="lazy" onerror="this.closest('.gcp-thumb-btn')?.remove()" />
          <span class="gcp-thumb-src">${escapeHtml(a.author || 'Web')}</span>
        </button>`).join('');

      grid.querySelectorAll('[data-gcp-idx]').forEach((btn) => btn.addEventListener('click', async () => {
        const chosen = assets[Number(btn.dataset.gcpIdx)];
        if (!chosen) return;
        if ($('#gcp-status')) $('#gcp-status').textContent = `Aplicando capa selecionada para "${cur.name}"...`;
        const applyRes = await invoke('covers:apply', { gameId: cur.id, kind: 'grid', url: chosen.url });
        if (applyRes && applyRes.ok) {
          if (applyRes.color) state.artColors[cur.id] = applyRes.color;
          if (applyRes.games) {
            state.games = applyRes.games;
            renderHome();
            renderLibrary();
            renderStores();
            if (state.activeTab === 'consoles') renderConsolesView();
          }
          SFX.confirm();
          showToast('Capa aplicada! 🎨', cur.name);
          gcpState.index++;
          loadCurrentGoogleCoverTarget();
        } else {
          showToast('Falha ao baixar imagem', 'Tente outra miniatura da lista (alguns sites bloqueiam download direto).');
          if ($('#gcp-status')) $('#gcp-status').textContent = 'Esta imagem bloqueou o download — clique em outra miniatura:';
        }
      }));
    }
  }

  function cancelAutoCoversDownload() {
    invoke('covers:auto-cancel', {});
    if ($('#acf-title')) $('#acf-title').textContent = 'Cancelando download...';
  }

  function renderSysInfo(info) {
    if (!info) return;
    state.sysinfo = info;

    $('#bios-cpu').textContent = info.cores ? `${info.cpu} (${info.cores}C / ${info.threads}T)` : info.cpu;
    $('#bios-gpu').textContent = info.gpu || 'Não detectada';
    $('#bios-ram').textContent = info.ramGb ? `${info.ramGb} GB` : 'Detectando...';
    $('#bios-board').textContent = info.board || info.machineName;
    $('#bios-disks').textContent = (info.disks || []).map((d) => `${d.letter} ${d.freeGb}GB livres`).join(' · ') || '--';

    $('#sys-hardware').innerHTML = [
      ['Computador', info.machineName],
      ['Sistema Operacional', info.os],
      ['Processador', info.cores ? `${info.cpu} (${info.cores} núcleos / ${info.threads} threads)` : info.cpu],
      ['Placa de Vídeo', info.gpu],
      ['Memória RAM', info.ramGb ? `${info.ramGb} GB` : 'Consultando...'],
      ['Placa-Mãe', info.board || 'N/D']
    ].map(([k, v]) => `<div class="kv-item"><span>${escapeHtml(k)}</span><strong>${escapeHtml(v)}</strong></div>`).join('');

    $('#sys-disks').innerHTML = (info.disks || []).map((d) => {
      const used = Math.max(0, d.totalGb - d.freeGb);
      const pct = d.totalGb > 0 ? Math.min(100, Math.round((used / d.totalGb) * 100)) : 0;
      return `
        <div class="disk-item">
          <div class="disk-top">
            <strong>${escapeHtml(d.letter)} ${escapeHtml(d.label)}</strong>
            <span style="color:var(--muted)">${d.freeGb} GB livres de ${d.totalGb} GB (${pct}%)</span>
          </div>
          <div class="disk-bar"><div class="disk-bar-used" style="width:${pct}%"></div></div>
        </div>
      `;
    }).join('');

    $('#central-sys').innerHTML = `
      <div><strong>CPU:</strong> ${escapeHtml(info.cpu)}</div>
      <div><strong>GPU:</strong> ${escapeHtml(info.gpu)}</div>
      <div><strong>RAM:</strong> ${info.ramGb ? `${info.ramGb} GB` : '--'} · <strong>Jogos:</strong> ${state.games.length}</div>
    `;
  }

  function renderRunning(info) {
    const wasRunningName = state.running?.running ? (state.running.name || null) : null;
    state.running = info || { running: false };
    const pill = $('#running-pill');
    const actions = $('#central-running-actions');
    if (state.running.running) {
      pill.classList.remove('hidden');
      $('#running-pill-name').textContent = state.running.name || 'Jogando';
      $('#central-running-title').textContent = state.running.name || 'Jogo em execução';
      $('#central-running-sub').textContent = `Plataforma: ${state.running.platform || 'PC'}${state.running.pid ? ` · PID ${state.running.pid}` : ''}`;
      actions.classList.remove('hidden');
      if (typeof stopXmbAmbient === 'function') stopXmbAmbient();
    } else {
      pill.classList.add('hidden');
      $('#central-running-title').textContent = 'Nenhum jogo em execução';
      $('#central-running-sub').textContent = 'Inicie qualquer título da sua biblioteca para monitorar aqui.';
      actions.classList.add('hidden');
      if (wasRunningName && typeof showReturnCurtain === 'function') {
        showReturnCurtain(wasRunningName);
      }
      if (typeof syncXmbAmbientAudio === 'function') syncXmbAmbientAudio();
    }
    if (state.quickResume && typeof renderQuickResumeUi === 'function') renderQuickResumeUi(state.quickResume);
  }

  async function stopRunningGameFromUi(force = false) {
    if (!state.running?.running) return;
    const gName = state.running.name || 'o jogo';
    showToast('Encerrando jogo...', `Fechando ${gName} de forma segura...`);
    const res = await invoke('game:close-running', { force });
    if (res?.running) renderRunning(res.running);
    if (res?.ok) {
      SFX.back();
      toggleCentral(false);
    }
    showToast(res?.ok ? '⏹ Jogo Encerrado' : 'Aviso ao Encerrar', res?.message || '');
  }

  // ═══════════════════ MULTI-LAYOUT SKIN RENDERERS (v1.6) ═══════════════════
  function getSkinOrderedGames(filterPlatform = 'all') {
    // Home screen skins display ONLY installed games (uninstalled remain in Biblioteca & Lojas)
    const installedOnly = state.games.filter((g) => g.installed !== false);
    const byId = new Map(installedOnly.map((g) => [g.id, g]));
    const ordered = [];
    const seen = new Set();
    const pushIf = (g) => {
      if (!g || g.installed === false || seen.has(g.id)) return;
      if (filterPlatform !== 'all' && g.platform !== filterPlatform) return;
      seen.add(g.id);
      ordered.push(g);
    };
    (state.prefs.recent || []).forEach((id) => pushIf(byId.get(id)));
    (state.prefs.favorites || []).forEach((id) => pushIf(byId.get(id)));
    installedOnly.forEach(pushIf);
    return ordered;
  }

  function formatPlaytime(game) {
    if (!game) return '0 min';
    const mins = game.playtimeMinutes || 0;
    if (mins >= 60) return `${Math.floor(mins / 60)}h ${mins % 60}m`;
    if (mins > 0) return `${mins} min`;
    const plays = state.prefs.playCounts?.[game.id] || 0;
    return plays > 0 ? `${plays}x iniciado` : 'Novo';
  }

  function renderCustomSkinHome() {
    const skin = state.prefs.skin || 'lume';
    if (skin !== 'xmb') {
      stopXmbEffects();
      state.xmbIntroPlayed = false;
    }
    if (skin !== 'lume' && lumeBannerTimer) {
      clearInterval(lumeBannerTimer);
      lumeBannerTimer = null;
    }
    if (skin === 'lume') renderLumeSkin();
    else if (skin === 'xmb') renderXmbSkin();
    else if (skin === 'orbit') renderOrbitSkin();
    else if (skin === 'bigpicture') renderBigPictureSkin();
    else if (skin === 'shelf3d') renderShelf3DSkin();
    else if (skin === 'xbox') renderXboxSkin();
    else if (skin === 'switch') renderSwitchSkin();
    else if (skin === 'sidebar') renderSidebarSkin();
  }

  // ═══════════════════ SKIN: LUME (v4.0.1 — Editorial Crimson Velvet + Hero Collage + Ranked Rows) ═══════════════════
  let lumeBannerTimer = null;
  const lumeSkinState = { slide: 0 };

  function buildLumeBannerSlides() {
    const installed = getSkinOrderedGames('all');
    const emuGames = state.games.filter((g) => g.platform === 'emulator');
    const recompGames = state.games.filter((g) => g.platform === 'recomp');
    const coverPool = (arr) => arr.map((g) => g.coverUrl || g.headerUrl || g.heroUrl).filter(Boolean);
    const allCovers = coverPool(installed).concat(coverPool(state.games));
    const pickCollage = (pref) => {
      const merged = [...new Set([...coverPool(pref), ...allCovers])];
      const out = [];
      for (let i = 0; i < 8 && merged.length; i++) out.push(merged[i % merged.length]);
      return out;
    };

    const slides = [];
    const lastGame = installed[0] || state.games[0];
    if (lastGame) {
      slides.push({
        id: 'continue',
        title: lastGame.name,
        sub: `${lastGame.platformLabel || 'PC'} · ${formatPlaytime(lastGame)} · Pronto para continuar de onde você parou.`,
        cta: lastGame.installed === false ? '⬇ Instalar agora' : '▶ Jogar agora',
        bg: lastGame.heroUrl || lastGame.headerUrl || lastGame.coverUrl || '',
        collage: pickCollage([lastGame, ...installed.slice(1, 9)]),
        run: () => launchGame(lastGame)
      });
    }
    slides.push({
      id: 'consoles',
      title: 'Emulação & Consoles',
      sub: emuGames.length
        ? `${emuGames.length} clássico(s) na sua biblioteca com o emulador certo e verificador de BIOS.`
        : 'Os jogos de cada console clássico, com instalador oficial em 1 clique e verificador de BIOS.',
      cta: 'Explorar jogos por console',
      bg: '',
      collage: pickCollage(emuGames),
      run: () => switchTab('consoles')
    });
    slides.push({
      id: 'recomps',
      title: 'Recomps & Ports Nativos',
      sub: recompGames.length
        ? `${recompGames.length} recompilação(ões) instalada(s) + catálogo com milhares de ports nativos para PC.`
        : 'Clássicos refeitos nativamente para PC em 4K/120 FPS com mods e texturas HD.',
      cta: 'Explorar Recomps',
      bg: '',
      collage: pickCollage(recompGames),
      run: () => switchTab('recomps')
    });
    slides.push({
      id: 'library',
      title: 'Sua Biblioteca Unificada',
      sub: `${state.games.length} título(s) entre Steam, XBOX, Epic, GOG, Emuladores e PC Local.`,
      cta: 'Abrir Biblioteca Completa',
      bg: '',
      collage: pickCollage(installed),
      run: () => switchTab('biblioteca')
    });
    return slides;
  }

  function renderLumeSkin() {
    const stage = $('#skin-stage');
    if (!stage) return;

    const installed = getSkinOrderedGames('all');
    const slides = buildLumeBannerSlides();
    if (lumeSkinState.slide >= slides.length) lumeSkinState.slide = 0;
    const curSlide = slides[lumeSkinState.slide] || slides[0];

    const byId = new Map(state.games.map((g) => [g.id, g]));
    const recentList = (state.prefs.recent || []).map((id) => byId.get(id)).filter((g) => g && g.installed !== false);
    const continueList = recentList.length ? recentList.slice(0, 12) : installed.slice(0, 8);

    // Wide 16:9 Featured Picks (prefer games with hero/header art)
    const featuredList = [...installed]
      .sort((a, b) => {
        const score = (g) => (g.heroUrl ? 3 : 0) + (g.headerUrl ? 2 : 0) + ((g.playtimeMinutes || 0) > 0 ? 1 : 0);
        return score(b) - score(a);
      })
      .slice(0, 4);

    // Ranked Top Played (#1, #2, #3...)
    const topPlayed = [...installed]
      .sort((a, b) => {
        const sa = (a.playtimeMinutes || 0) * 10 + (state.prefs.playCounts?.[a.id] || 0) * 5;
        const sb = (b.playtimeMinutes || 0) * 10 + (state.prefs.playCounts?.[b.id] || 0) * 5;
        return sb - sa;
      })
      .slice(0, 14);

    const renderPosterCard = (g, rankNum = 0) => {
      const art = g.coverUrl || g.headerUrl || g.heroUrl || './lume-icon.svg';
      const hrs = g.playtimeMinutes >= 60
        ? `${(g.playtimeMinutes / 60).toFixed(1).replace('.', ',')}h`
        : (g.playtimeMinutes > 0 ? `${g.playtimeMinutes}m` : ((state.prefs.playCounts?.[g.id] || 0) > 0 ? `${state.prefs.playCounts[g.id]}x` : ''));
      return `
        <div class="lm-poster-card" data-lm-game="${escapeHtml(g.id)}" tabindex="0">
          <img src="${escapeHtml(art)}" alt="${escapeHtml(g.name)}" loading="lazy" onerror="this.src='./lume-icon.svg'" />
          ${rankNum > 0 ? `<span class="lm-rank-badge">#${rankNum}</span>` : ''}
          <span class="lm-plat-chip">${escapeHtml(g.platformLabel || 'PC')}</span>
          <div class="lm-poster-grad"></div>
          <div class="lm-poster-foot">
            <div class="lm-poster-title">${escapeHtml(g.name)}</div>
            ${hrs ? `<span class="lm-hours-pill">${escapeHtml(hrs)}</span>` : ''}
          </div>
        </div>`;
    };

    const epicFree = state.epicFree || [];

    stage.innerHTML = `
      <div class="lm-page">
        <!-- 1. Editorial Hero Carousel Banner with Tilted 3D Cover Collage -->
        <section class="lm-hero-banner" id="lm-hero-banner">
          ${curSlide.bg ? `<div class="lm-hero-bg" style="background-image:url('${escapeHtml(curSlide.bg)}')"></div>` : ''}
          ${curSlide.collage.length ? `<div class="lm-hero-collage">${curSlide.collage.map((u) => `<img src="${escapeHtml(u)}" alt="" onerror="this.style.opacity='0'" />`).join('')}</div>` : ''}
          <div class="lm-hero-scrim"></div>
          <div class="lm-hero-content">
            <h1 class="lm-hero-title">${escapeHtml(curSlide.title)}</h1>
            <p class="lm-hero-sub">${escapeHtml(curSlide.sub)}</p>
            <div class="lm-hero-actions">
              <button class="lm-cta-white" id="lm-hero-cta">${escapeHtml(curSlide.cta)}</button>
            </div>
            <div class="lm-hero-dots" id="lm-hero-dots">
              ${slides.map((s, i) => `<button class="lm-hero-dot ${i === lumeSkinState.slide ? 'active' : ''}" data-lm-slide="${i}" title="${escapeHtml(s.title)}"></button>`).join('')}
            </div>
          </div>
        </section>

        <!-- 2. Continuar Jogando -->
        <section class="lm-section">
          <div class="lm-sec-head">
            <div class="lm-sec-title-wrap">
              <span class="lm-sec-bar"></span>
              <h2 class="lm-sec-title">Continuar jogando</h2>
              <span class="lm-sec-sub">${continueList.length} jogo(s) recente(s)</span>
            </div>
            <div class="lm-sec-controls">
              <button class="lm-pill-btn" data-lm-scroll="lm-row-cont" data-lm-dir="-1">‹</button>
              <button class="lm-pill-btn" data-lm-scroll="lm-row-cont" data-lm-dir="1">›</button>
            </div>
          </div>
          <div class="lm-row-posters" id="lm-row-cont">
            ${continueList.map((g) => renderPosterCard(g)).join('')}
            <button class="lm-quick-card" id="lm-q-add"><span>＋</span><strong>Adicionar jogos</strong></button>
            <button class="lm-quick-card" id="lm-q-recomps"><span>⚡</span><strong>Explorar Recomps</strong></button>
          </div>
        </section>

        <!-- 3. Destaques (Wide 16:9 Cards) -->
        ${featuredList.length ? `
        <section class="lm-section">
          <div class="lm-sec-head">
            <div class="lm-sec-title-wrap">
              <span class="lm-sec-bar"></span>
              <h2 class="lm-sec-title">Destaques</h2>
              <span class="lm-sec-sub">jogos prontos em destaque na sua coleção</span>
            </div>
            <div class="lm-sec-controls">
              <button class="lm-pill-btn" id="lm-feat-all">⊞ Ver tudo</button>
            </div>
          </div>
          <div class="lm-row-wide">
            ${featuredList.map((g) => {
              const art = g.heroUrl || g.headerUrl || g.coverUrl || './lume-icon.svg';
              return `
                <div class="lm-wide-card" data-lm-game="${escapeHtml(g.id)}" tabindex="0">
                  <img src="${escapeHtml(art)}" alt="${escapeHtml(g.name)}" loading="lazy" onerror="this.src='./lume-icon.svg'" />
                  <div class="lm-wide-overlay">
                    <strong>${escapeHtml(g.name)}</strong>
                    <div class="lm-wide-meta">
                      <span class="lm-wide-tag">${escapeHtml(g.platformLabel || 'PC')}</span>
                      <span>⏱ ${escapeHtml(formatPlaytime(g))}</span>
                    </div>
                  </div>
                </div>`;
            }).join('')}
          </div>
        </section>` : ''}

        <!-- 4. Mais Jogados (#1, #2, #3...) -->
        ${topPlayed.length ? `
        <section class="lm-section">
          <div class="lm-sec-head">
            <div class="lm-sec-title-wrap">
              <span class="lm-sec-bar"></span>
              <h2 class="lm-sec-title">Mais jogados</h2>
              <span class="lm-sec-sub">os favoritos da sua estação</span>
            </div>
            <div class="lm-sec-controls">
              <button class="lm-pill-btn" id="lm-top-stats">📊 Meus Números</button>
              <button class="lm-pill-btn" data-lm-scroll="lm-row-top" data-lm-dir="-1">‹</button>
              <button class="lm-pill-btn" data-lm-scroll="lm-row-top" data-lm-dir="1">›</button>
            </div>
          </div>
          <div class="lm-row-posters" id="lm-row-top">
            ${topPlayed.map((g, i) => renderPosterCard(g, i + 1)).join('')}
          </div>
        </section>` : ''}

        <!-- 5. Grátis da Semana (Epic Games Oficial) -->
        ${epicFree.length ? `
        <section class="lm-section">
          <div class="lm-sec-head">
            <div class="lm-sec-title-wrap">
              <span class="lm-sec-bar"></span>
              <h2 class="lm-sec-title">Grátis da Semana</h2>
              <span class="lm-sec-sub">Epic Games Store Oficial</span>
            </div>
            <div class="lm-sec-controls">
              <button class="lm-pill-btn" id="lm-ef-refresh">↻ Atualizar</button>
            </div>
          </div>
          <div class="ef-grid">
            ${epicFree.slice(0, 4).map((g, idx) => {
              const claimed = g.isCurrent && isEpicFreeClaimed(g);
              const btnCls = claimed ? 'claimed' : (g.isCurrent ? '' : 'soon');
              const btnTxt = claimed ? '✓ Resgatado' : (g.isCurrent ? '🎁 Resgatar' : '👀 Ver');
              return `
              <div class="ef-card" data-lm-ef="${idx}">
                <img class="ef-thumb" src="${escapeHtml(g.thumbUrl || './lume-icon.svg')}" alt="" onerror="this.src='./lume-icon.svg'" />
                <div class="ef-info">
                  <div class="ef-badges">
                    <span class="ef-badge ${g.isCurrent ? 'now' : 'soon'}">${claimed ? '✓ RESGATADO' : (g.isCurrent ? '🟢 GRÁTIS AGORA' : '⏳ EM BREVE')}</span>
                  </div>
                  <div class="ef-title">${escapeHtml(g.title)}</div>
                  <div class="ef-period">${escapeHtml(g.periodLabel || 'Epic Games')}</div>
                </div>
                <button class="ef-claim-btn ${btnCls}">${btnTxt}</button>
              </div>`;
            }).join('')}
          </div>
        </section>` : ''}

        <!-- 6. Na Sua Biblioteca (Instalados) -->
        ${installed.length > 4 ? `
        <section class="lm-section">
          <div class="lm-sec-head">
            <div class="lm-sec-title-wrap">
              <span class="lm-sec-bar"></span>
              <h2 class="lm-sec-title">Na sua biblioteca</h2>
              <span class="lm-sec-sub">${installed.length} jogos instalados</span>
            </div>
            <div class="lm-sec-controls">
              <button class="lm-pill-btn" id="lm-lib-all">⊞ Ver tudo</button>
              <button class="lm-pill-btn" data-lm-scroll="lm-row-lib" data-lm-dir="-1">‹</button>
              <button class="lm-pill-btn" data-lm-scroll="lm-row-lib" data-lm-dir="1">›</button>
            </div>
          </div>
          <div class="lm-row-posters" id="lm-row-lib">
            ${installed.slice(0, 20).map((g) => renderPosterCard(g)).join('')}
          </div>
        </section>` : ''}
      </div>`;

    // Wire Banner CTA & Dots
    $('#lm-hero-cta')?.addEventListener('click', () => { SFX.confirm(); curSlide.run(); });
    stage.querySelectorAll('[data-lm-slide]').forEach((d) => d.addEventListener('click', () => {
      lumeSkinState.slide = Number(d.dataset.lmSlide) || 0;
      SFX.move();
      renderLumeSkin();
    }));

    // Auto-rotate banner slides smoothly every 7.5s while on Lume home
    if (lumeBannerTimer) clearInterval(lumeBannerTimer);
    lumeBannerTimer = setInterval(() => {
      if (state.prefs.skin !== 'lume' || state.activeTab !== 'inicio' || document.hidden) {
        clearInterval(lumeBannerTimer);
        lumeBannerTimer = null;
        return;
      }
      if (!$('#details-modal')?.classList.contains('hidden')) return;
      lumeSkinState.slide = (lumeSkinState.slide + 1) % slides.length;
      renderLumeSkin();
    }, 7500);

    // Wire Row Scroll Buttons & Quick Shortcuts
    stage.querySelectorAll('[data-lm-scroll]').forEach((btn) => btn.addEventListener('click', () => {
      const row = document.getElementById(btn.dataset.lmScroll);
      if (row) row.scrollBy({ left: Number(btn.dataset.lmDir) * 560, behavior: 'smooth' });
      SFX.move();
    }));
    $('#lm-q-add')?.addEventListener('click', addCustomGame);
    $('#lm-q-recomps')?.addEventListener('click', () => switchTab('recomps'));
    $('#lm-feat-all')?.addEventListener('click', () => switchTab('biblioteca'));
    $('#lm-lib-all')?.addEventListener('click', () => switchTab('biblioteca'));
    $('#lm-top-stats')?.addEventListener('click', () => { switchTab('trofeus'); setTrofeusSubTab('stats'); });
    $('#lm-ef-refresh')?.addEventListener('click', () => { SFX.move(); loadEpicFreeGames(true); });

    stage.querySelectorAll('[data-lm-ef]').forEach((card) => {
      const item = epicFree[Number(card.dataset.lmEf)];
      if (!item) return;
      card.addEventListener('click', () => {
        SFX.confirm();
        if (item.isCurrent) markEpicFreeClaimed(item, true);
        invoke('store:open-browser', { store: 'epic', url: item.claimUrl });
        showToast('🎁 Grátis da Semana (Epic)', `Abrindo ${item.title} — marcado como Resgatado!`);
      });
      card.addEventListener('contextmenu', (e) => {
        if (!item.isCurrent) return;
        e.preventDefault();
        const next = !isEpicFreeClaimed(item);
        markEpicFreeClaimed(item, next);
        SFX.move();
      });
    });

    // Wire All Game Cards (Click = Play, Hover/Focus = Select, Right-Click = Context Menu)
    stage.querySelectorAll('[data-lm-game]').forEach((card) => {
      const game = byId.get(card.dataset.lmGame);
      if (!game) return;
      card.addEventListener('click', () => { state.selectedGame = game; launchGame(game); });
      card.addEventListener('mouseenter', () => { state.selectedGame = game; });
      card.addEventListener('focus', () => { state.selectedGame = game; });
      card.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        state.selectedGame = game;
        openGameContextMenu(e.clientX, e.clientY, game);
      });
    });

    if (installed[0]) state.selectedGame = installed[0];
  }

  // ═══════════════════ SKIN: PS3 / PSP XMB (XROSSMEDIABAR) + ANIMATED WAVE + AMBIENT ═══════════════════
  const xmbRuntime = { raf: 0, t: 0, ambCtx: null, ambGain: null, ambOscs: [] };

  function stopXmbWave() {
    if (xmbRuntime.raf) { cancelAnimationFrame(xmbRuntime.raf); xmbRuntime.raf = 0; }
  }

  function stopXmbAmbient() {
    try {
      if (xmbRuntime.ambGain && xmbRuntime.ambCtx) {
        const now = xmbRuntime.ambCtx.currentTime;
        xmbRuntime.ambGain.gain.cancelScheduledValues(now);
        xmbRuntime.ambGain.gain.linearRampToValueAtTime(0.0001, now + 0.25);
      }
      setTimeout(() => {
        xmbRuntime.ambOscs.forEach((o) => { try { o.stop(); } catch {} });
        xmbRuntime.ambOscs = [];
        try { xmbRuntime.ambCtx?.close(); } catch {}
        xmbRuntime.ambCtx = null;
        xmbRuntime.ambGain = null;
      }, 280);
    } catch {}
  }

  function stopXmbEffects() {
    stopXmbWave();
    stopXmbAmbient();
  }

  function syncXmbAmbientAudio() {
    const shouldPlay =
      state.activeTab === 'inicio' &&
      state.prefs.skin === 'xmb' &&
      state.prefs.sounds !== false &&
      state.prefs.xmbAmbientAudio !== false &&
      !document.hidden &&
      !(state.running && state.running.running);

    if (!shouldPlay) {
      if (xmbRuntime.ambCtx) stopXmbAmbient();
      return;
    }
    if (xmbRuntime.ambCtx) return;

    try {
      const AC = window.AudioContext || window.webkitAudioContext;
      if (!AC) return;
      const ctx = new AC();
      const master = ctx.createGain();
      master.gain.setValueAtTime(0.0001, ctx.currentTime);
      master.gain.linearRampToValueAtTime(0.018, ctx.currentTime + 1.4);
      const filter = ctx.createBiquadFilter();
      filter.type = 'lowpass';
      filter.frequency.value = 540;
      filter.connect(master);
      master.connect(ctx.destination);

      const freqs = [130.81, 196.0, 293.66];
      const oscs = freqs.map((f, idx) => {
        const o = ctx.createOscillator();
        const g = ctx.createGain();
        o.type = idx === 2 ? 'triangle' : 'sine';
        o.frequency.value = f;
        g.gain.value = idx === 0 ? 0.45 : (idx === 1 ? 0.35 : 0.20);
        o.connect(g);
        g.connect(filter);
        o.start();
        return o;
      });
      xmbRuntime.ambCtx = ctx;
      xmbRuntime.ambGain = master;
      xmbRuntime.ambOscs = oscs;
    } catch {}
  }

  function startXmbWaveCanvas() {
    stopXmbWave();
    const canvas = $('#xmb-wave-canvas');
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const draw = () => {
      if (state.activeTab !== 'inicio' || state.prefs.skin !== 'xmb' || !document.body.contains(canvas)) {
        xmbRuntime.raf = 0;
        return;
      }
      if (!document.hidden) {
        const w = canvas.clientWidth || 1280;
        const h = canvas.clientHeight || 640;
        if (canvas.width !== w || canvas.height !== h) {
          canvas.width = w;
          canvas.height = h;
        }
        ctx.clearRect(0, 0, w, h);
        xmbRuntime.t += 0.012;
        const t = xmbRuntime.t;

        const rgb = getComputedStyle(document.documentElement).getPropertyValue('--active-rgb').trim() || '56, 189, 248';
        const layers = [
          { amp: h * 0.075, freq: 0.0024, speed: 1.0, yOff: h * 0.48, color: `rgba(${rgb}, 0.55)` },
          { amp: h * 0.055, freq: 0.0032, speed: -0.75, yOff: h * 0.52, color: 'rgba(186, 230, 253, 0.45)' },
          { amp: h * 0.035, freq: 0.0044, speed: 1.35, yOff: h * 0.46, color: 'rgba(255, 255, 255, 0.36)' }
        ];

        for (const l of layers) {
          ctx.save();
          ctx.beginPath();
          for (let x = 0; x <= w; x += 18) {
            const y = l.yOff + Math.sin(x * l.freq + t * l.speed) * l.amp + Math.cos(x * l.freq * 0.6 - t * 0.5) * (l.amp * 0.45);
            if (x === 0) ctx.moveTo(x, y);
            else ctx.lineTo(x, y);
          }
          ctx.lineTo(w, h);
          ctx.lineTo(0, h);
          ctx.closePath();

          const grad = ctx.createLinearGradient(0, l.yOff - l.amp, 0, h);
          grad.addColorStop(0, l.color);
          grad.addColorStop(0.55, `rgba(${rgb}, 0.06)`);
          grad.addColorStop(1, 'rgba(0,0,0,0)');
          ctx.fillStyle = grad;
          ctx.fill();

          ctx.beginPath();
          for (let x = 0; x <= w; x += 18) {
            const y = l.yOff + Math.sin(x * l.freq + t * l.speed) * l.amp + Math.cos(x * l.freq * 0.6 - t * 0.5) * (l.amp * 0.45);
            if (x === 0) ctx.moveTo(x, y);
            else ctx.lineTo(x, y);
          }
          ctx.strokeStyle = l.color;
          ctx.lineWidth = 1.8;
          ctx.stroke();
          ctx.restore();
        }
      }
      xmbRuntime.raf = requestAnimationFrame(draw);
    };
    xmbRuntime.raf = requestAnimationFrame(draw);
  }

  function getXmbCategories() {
    const installed = getSkinOrderedGames('all');
    const favSet = new Set(state.prefs.favorites || []);
    const recIds = state.prefs.recent || [];
    const cats = [
      { id: 'all', icon: '🎮', label: 'Todos', games: installed },
      { id: 'favs', icon: '⭐', label: 'Favoritos', games: installed.filter((g) => favSet.has(g.id)) },
      { id: 'recent', icon: '⏱', label: 'Recentes', games: recIds.map((id) => installed.find((g) => g.id === id)).filter(Boolean) },
      { id: 'steam', icon: '💻', label: 'Steam', games: installed.filter((g) => g.platform === 'steam') },
      { id: 'xbox', icon: '🟢', label: 'Xbox PC', games: installed.filter((g) => g.platform === 'xbox') },
      { id: 'epic', icon: '⬛', label: 'Epic', games: installed.filter((g) => g.platform === 'epic') },
      { id: 'gog', icon: '🟣', label: 'GOG', games: installed.filter((g) => g.platform === 'gog') },
      { id: 'recomp', icon: '⚡', label: 'Recomps', games: installed.filter((g) => g.platform === 'recomp') },
      { id: 'emulator', icon: '🕹', label: 'Consoles', games: installed.filter((g) => g.platform === 'emulator') },
      { id: 'custom', icon: '🖥', label: 'PC Local', games: installed.filter((g) => g.platform === 'custom') },
      { id: 'system', icon: '⚙', label: 'Sistema', isSystem: true, games: [] }
    ];
    return cats.filter((c) => c.id === 'all' || c.isSystem || c.games.length > 0);
  }

  function renderXmbSkin() {
    const stage = $('#skin-stage');
    if (!stage) return;
    const cats = getXmbCategories();
    if (state.xmbCatIndex >= cats.length) state.xmbCatIndex = 0;
    if (state.xmbCatIndex < 0) state.xmbCatIndex = cats.length - 1;
    const activeCat = cats[state.xmbCatIndex] || cats[0];
    const games = activeCat?.games || [];

    if (games.length) {
      state.xmbGameIndex = Math.max(0, Math.min(games.length - 1, state.xmbGameIndex));
      state.selectedGame = games[state.xmbGameIndex];
      applyDynamicAccent(state.selectedGame);
    } else {
      state.xmbGameIndex = 0;
    }

    const cur = games[state.xmbGameIndex] || null;
    const bgArt = cur ? (cur.heroUrl || cur.headerUrl || cur.coverUrl || '') : '';
    const showIntro = !state.xmbIntroPlayed;
    if (showIntro) {
      state.xmbIntroPlayed = true;
      SFX.xmbIntro();
    }

    const systemItems = [
      { id: 'sys-settings', ico: '⚙', title: 'Configurações do Sistema', sub: 'Skins, FPS, Modo Jogo, Gerador de Quadros e RAM', run: () => switchTab('sistema') },
      { id: 'sys-wizard', ico: '🧭', title: 'Assistente de Boas-Vindas', sub: 'Guia de setup, varredura e teste de controle ao vivo', run: () => openOnboardingWizard() },
      { id: 'sys-stores', ico: '🏬', title: 'Lojas & Contas', sub: 'Steam, Xbox Game Pass, Epic, GOG e Promoções', run: () => switchTab('lojas') },
      { id: 'sys-media', ico: '📺', title: 'Multimídia, IPTV & Áudio', sub: 'YouTube PIP, Streamings, Spotify e canais ao vivo', run: () => switchTab('multimidia') },
      { id: 'sys-tx', ico: '📡', title: 'Transmissão & Remote Play', sub: 'OBS Zero-Copy, Multistream, Apollo e Parsec', run: () => switchTab('transmitir') }
    ];

    const colHtml = activeCat.isSystem
      ? systemItems.map((it, idx) => `
          <div class="xmb-game-row ${idx === state.xmbGameIndex ? 'active' : ''}" data-xmb-sys="${idx}">
            <div class="xmb-game-thumb" style="display:flex;align-items:center;justify-content:center;font-size:1.5rem;">${it.ico}</div>
            <div class="xmb-game-meta">
              <strong>${it.title}</strong>
              <small>${it.sub}</small>
            </div>
          </div>`).join('')
      : (games.length
        ? games.map((g, idx) => `
            <div class="xmb-game-row ${idx === state.xmbGameIndex ? 'active' : ''}" data-xmb-game="${idx}">
              <img class="xmb-game-thumb" src="${escapeHtml(g.coverUrl || g.headerUrl || g.heroUrl || './lume-icon.svg')}" alt="" onerror="this.src='./lume-icon.svg'" />
              <div class="xmb-game-meta">
                <strong>${escapeHtml(g.name)}</strong>
                <small>${escapeHtml(g.platformLabel || g.platform)} · ${escapeHtml(formatPlaytime(g))}</small>
              </div>
            </div>`).join('')
        : `<div class="empty-state" style="padding:20px;">Nenhum jogo instalado nesta categoria ainda.</div>`);

    const detailHtml = cur ? `
      <div class="xmb-detail-pane">
        <img class="xmb-detail-cover" src="${escapeHtml(cur.coverUrl || cur.headerUrl || './lume-icon.svg')}" alt="" onerror="this.src='./lume-icon.svg'" />
        <div class="xmb-detail-title">${escapeHtml(cur.name)}</div>
        <div class="xmb-detail-chips">
          <span class="meta-chip">${escapeHtml(cur.platformLabel || 'PC')}</span>
          <span class="meta-chip">⏱ ${escapeHtml(formatPlaytime(cur))}</span>
          ${(state.prefs.favorites || []).includes(cur.id) ? '<span class="meta-chip">⭐ Favorito</span>' : ''}
        </div>
        <div class="xmb-detail-actions">
          <button id="xmb-btn-play" class="btn-primary">▶ Jogar Agora</button>
          <button id="xmb-btn-details" class="btn-ghost">ℹ Ficha &amp; Resumo (X)</button>
        </div>
      </div>` : (activeCat.isSystem ? `
      <div class="xmb-detail-pane">
        <div style="font-size:3rem;">🌊</div>
        <div class="xmb-detail-title">XrossMediaBar · LumeStation</div>
        <p style="color:var(--muted); font-size:0.88rem; line-height:1.5;">Menu clássico de console com categorias na horizontal, jogos na vertical, fita de luz animada e navegação 100% pelo controle.</p>
      </div>` : '');

    stage.innerHTML = `
      <div class="xmb-stage">
        <div class="xmb-bg-art" style="${bgArt ? `background-image:url('${bgArt.replace(/'/g, "\\'")}')` : ''}"></div>
        <div class="xmb-bg-vignette"></div>
        <canvas id="xmb-wave-canvas"></canvas>
        ${showIntro ? '<div class="xmb-intro-ribbon"></div>' : ''}
        <div class="xmb-topbar">
          <div class="xmb-brand">🌊 LUMESTATION · XMB CONSOLE MODE</div>
          <div class="xmb-top-actions">
            <button id="xmb-ambient-btn" class="xmb-ambient-btn ${state.prefs.xmbAmbientAudio !== false ? 'on' : ''}">${state.prefs.xmbAmbientAudio !== false ? '🎵 Ambiente ON' : '🔇 Ambiente OFF'}</button>
            <button id="xmb-skin-btn" class="xmb-ambient-btn">🎨 Trocar Skin (F8)</button>
          </div>
        </div>
        <div class="xmb-crossbar" id="xmb-crossbar">
          ${cats.map((c, idx) => `
            <button class="xmb-cat ${idx === state.xmbCatIndex ? 'active' : ''}" data-xmb-cat="${idx}">
              <span class="xmb-cat-ico">${c.icon}</span>
              <span class="xmb-cat-lbl">${c.label}</span>
              <span class="xmb-cat-cnt">${c.isSystem ? 'Menu' : c.games.length}</span>
            </button>`).join('')}
        </div>
        <div class="xmb-body">
          <div class="xmb-games-col" id="xmb-games-col">${colHtml}</div>
          ${detailHtml}
        </div>
        <div class="xmb-footer-hints">
          <span>◀ ▶ Categorias · ▲ ▼ Jogos · Ⓐ Abrir · Ⓧ Ficha · Ⓨ Trocar Skin</span>
          <span>${activeCat.label} · ${activeCat.isSystem ? systemItems.length + ' atalhos' : games.length + ' jogo(s)'}</span>
        </div>
      </div>`;

    stage.querySelectorAll('[data-xmb-cat]').forEach((b) => b.addEventListener('click', () => {
      state.xmbCatIndex = Number(b.dataset.xmbCat);
      state.xmbGameIndex = 0;
      SFX.move();
      renderXmbSkin();
    }));
    stage.querySelectorAll('[data-xmb-game]').forEach((row) => row.addEventListener('click', () => {
      const idx = Number(row.dataset.xmbGame);
      if (idx === state.xmbGameIndex && games[idx]) launchGame(games[idx]);
      else { state.xmbGameIndex = idx; SFX.move(); renderXmbSkin(); }
    }));
    stage.querySelectorAll('[data-xmb-sys]').forEach((row) => row.addEventListener('click', () => {
      const idx = Number(row.dataset.xmbSys);
      if (idx === state.xmbGameIndex && systemItems[idx]) { SFX.confirm(); systemItems[idx].run(); }
      else { state.xmbGameIndex = idx; SFX.move(); renderXmbSkin(); }
    }));
    $('#xmb-btn-play')?.addEventListener('click', () => cur && launchGame(cur));
    $('#xmb-btn-details')?.addEventListener('click', () => cur && openDetailsModal(cur));
    $('#xmb-skin-btn')?.addEventListener('click', () => openSkinSwitcher());
    $('#xmb-ambient-btn')?.addEventListener('click', () => {
      state.prefs.xmbAmbientAudio = state.prefs.xmbAmbientAudio === false;
      savePrefs();
      applyPrefs();
      syncXmbAmbientAudio();
      renderXmbSkin();
    });

    stage.querySelector('.xmb-game-row.active')?.scrollIntoView({ behavior: 'smooth', block: 'center' });
    startXmbWaveCanvas();
    syncXmbAmbientAudio();
  }

  // 0) ORBIT CONSOLE SKIN (Faithful 08:36 - 11:35 Video Design + LumeStation Identity)
  function getOrbitFilteredGames() {
    const base = getSkinOrderedGames('all');
    const f = state.orbitFilter || 'all';
    if (f === 'favs') return base.filter((g) => (state.prefs.favorites || []).includes(g.id));
    if (f === 'recent') return base.filter((g) => (state.prefs.recent || []).includes(g.id)).concat(base.filter((g) => !(state.prefs.recent || []).includes(g.id))).slice(0, 14);
    if (f === 'steam' || f === 'recomp' || f === 'emulator') return base.filter((g) => g.platform === f);
    return base;
  }

  function renderOrbitSkin() {
    const stage = $('#skin-stage');
    let games = getOrbitFilteredGames();
    if (!games.length && state.orbitFilter !== 'all') {
      games = getSkinOrderedGames('all');
    }
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const tr = cur ? (state.trophies?.games || []).find((x) => x.gameId === cur.id) : null;
    const isFav = cur && (state.prefs.favorites || []).includes(cur.id);
    const clockTxt = $('#clock')?.textContent || '';
    const batTxt = $('#pad-battery')?.textContent || '🎮';
    const gmOn = !!state.gameMode?.active;
    const curCover = cur?.coverUrl || cur?.headerUrl || cur?.heroUrl || '';
    const lastTs = cur ? state.prefs.lastPlayed?.[cur.id] : 0;
    const lastTxt = lastTs ? new Date(lastTs).toLocaleDateString('pt-BR', { day: '2-digit', month: 'short' }) : 'Pronto';

    stage.innerHTML = `
      <div class="orbit-layout">
        <div class="orbit-topbar">
          <div class="orbit-brand-pill" id="orb-profile" title="LumeStation · Trocar perfil">
            <img class="lume-logo small" src="./lume-icon.svg" alt="LumeStation" style="width:26px;height:26px;" />
            <strong style="font-size:0.88rem;letter-spacing:-0.01em;">Lume<span style="color:#65e817;">Station</span></strong>
            <span style="font-size:0.74rem;color:rgba(255,255,255,0.65);">· ${escapeHtml(state.activeProfile?.name || 'Jogador')}</span>
          </div>

          <div class="orbit-nav-pills">
            <button class="orbit-nav-btn active" data-onav="inicio">🏠 Início</button>
            <button class="orbit-nav-btn" data-onav="biblioteca">▤ Biblioteca</button>
            <button class="orbit-nav-btn" data-onav="consoles">🕹 Emuladores</button>
            <button class="orbit-nav-btn" data-onav="recomps">⚡ Recomps</button>
            <button class="orbit-nav-btn" data-onav="lojas">🛒 Lojas &amp; Ofertas</button>
            <button class="orbit-nav-btn" data-onav="multimidia">📺 Multimídia</button>
            <button class="orbit-nav-btn" data-onav="trofeus">🏆 Troféus</button>
            <button class="orbit-nav-btn" data-onav="sistema">⚙</button>
          </div>

          <div class="orbit-top-actions">
            <button class="gamemode-hdr-btn ${gmOn ? 'active' : ''}" id="orb-gm" title="Ativar/Desativar Modo Jogo (100% reversível)">
              <span class="gm-dot"></span>
              <span>${gmOn ? '⚡ Modo Jogo ON' : '🚀 Modo Jogo'}</span>
            </button>
            <button class="util-icon-btn" id="orb-pip" title="YouTube / Streamings / IPTV em PIP sem bordas">📺</button>
            <button class="util-icon-btn" id="orb-skin" title="Alternar Skin (F8)">🎨</button>
            <button class="util-icon-btn" id="orb-central" title="Central LumeStation (Tab)">🖥</button>
            <span style="font-size:0.84rem;opacity:0.8;">${escapeHtml(batTxt)}</span>
            <span id="skin-clock" style="font-weight:800;font-size:0.96rem;">${escapeHtml(clockTxt)}</span>
          </div>
        </div>

        <!-- Center-Left Floating Translucent Game Info Card (08:36 - 11:35) -->
        <div class="orbit-stage-mid">
          <div class="orbit-info-card">
            <div class="orbit-info-head">
              <div class="orbit-mini-thumb">
                ${curCover ? `<img src="${escapeHtml(curCover)}" alt="${escapeHtml(cur?.name || '')}" />` : `<div style="height:100%;display:flex;align-items:center;justify-content:center;font-weight:900;color:#65e817;">LS</div>`}
              </div>
              <div style="min-width:0;flex:1;">
                <div class="orbit-plat-row" style="margin-bottom:6px;">
                  <span class="orbit-installed-pill">● INSTALLED</span>
                  <span class="orbit-plat-tag">${escapeHtml(cur ? cur.platformLabel : 'PC CONSOLE')}</span>
                </div>
                <h1 class="orbit-info-title">${escapeHtml(cur ? cur.name : 'Sua Biblioteca LumeStation')}</h1>
              </div>
            </div>

            <div class="orbit-stats-grid">
              <div class="orbit-stat-box"><span>Tempo Jogado</span><strong>${escapeHtml(formatPlaytime(cur))}</strong></div>
              <div class="orbit-stat-box"><span>Troféus</span><strong>${tr ? `${tr.percent}% (${tr.unlocked}/${tr.total})` : '--'}</strong></div>
              <div class="orbit-stat-box"><span>Tamanho</span><strong>${escapeHtml(cur?.sizeBytes ? formatBytes(cur.sizeBytes) : 'Instalado')}</strong></div>
              <div class="orbit-stat-box"><span>Última Sessão</span><strong>${escapeHtml(lastTxt)}</strong></div>
            </div>

            <div class="orbit-info-actions">
              <button class="orbit-play-btn" id="orb-play">▶ JOGAR</button>
              <button class="btn-ghost compact" id="orb-details">ℹ Detalhes</button>
              <button class="btn-ghost compact" id="orb-cover">🎨 Capa</button>
              <button class="btn-ghost compact" id="orb-fav">${isFav ? '♥ Favorito' : '♡ Favoritar'}</button>
              <button class="btn-ghost compact" id="orb-shop-direct" title="Abrir lojas integradas para comprar jogos">🛒 Comprar Jogos</button>
            </div>
          </div>
        </div>

        <!-- Bottom Horizontal 2:3 Crystal Covers Row (08:36 - 11:35) -->
        <div class="orbit-shelf" id="orb-shelf"></div>

        <div class="orbit-footer">
          <span>LumeStation · Skin Orbit · ${state.skinIndex + 1} / ${Math.max(1, games.length)} jogos instalados</span>
          <div style="display:flex;gap:14px;">
            <span><kbd>←/→</kbd> Navegar</span>
            <span><kbd>Enter / A</kbd> Jogar</span>
            <span><kbd>X</kbd> Detalhes</span>
            <span><kbd>F8</kbd> Trocar Skin</span>
            <span><kbd>Shift+F9</kbd> Benchmarks</span>
          </div>
        </div>
      </div>
    `;

    $('#orb-profile')?.addEventListener('click', openProfileModal);
    $$('.orbit-nav-btn').forEach((b) => b.addEventListener('click', () => {
      if (b.dataset.onav && b.dataset.onav !== 'inicio') switchTab(b.dataset.onav);
    }));
    $('#orb-gm')?.addEventListener('click', () => toggleGameMode().then(() => { if (state.prefs.skin === 'orbit') renderOrbitSkin(); }));
    $('#orb-pip')?.addEventListener('click', () => {
      mmState.subTab = 'streamings';
      $$('#mm-subtabs .mm-tab').forEach((x) => x.classList.toggle('active', x.dataset.mmTab === 'streamings'));
      switchTab('multimidia');
    });
    $('#orb-skin')?.addEventListener('click', cycleSkin);
    $('#orb-central')?.addEventListener('click', () => toggleCentral(true));
    $('#orb-play')?.addEventListener('click', () => cur && launchGame(cur));
    $('#orb-details')?.addEventListener('click', () => cur && openDetailsModal(cur));
    $('#orb-cover')?.addEventListener('click', () => cur && openCoversModal(cur, 'grid'));
    $('#orb-fav')?.addEventListener('click', () => { if (cur) { toggleFavorite(cur); renderOrbitSkin(); } });
    $('#orb-shop-direct')?.addEventListener('click', () => { state.storesTab = 'deals'; switchTab('lojas'); });

    const shelf = $('#orb-shelf');
    games.slice(0, 36).forEach((g, idx) => {
      const card = document.createElement('div');
      card.className = `orbit-card ${idx === state.skinIndex ? 'focused' : ''}`;
      const cover = g.coverUrl || g.headerUrl || g.heroUrl || '';
      card.innerHTML = `
        <span class="orbit-card-badge">INSTALLED</span>
        ${cover ? `<img src="${escapeHtml(cover)}" alt="${escapeHtml(g.name)}" loading="lazy" />` : `<div style="padding:14px;font-weight:800;">${escapeHtml(g.name)}</div>`}
        <div class="orbit-card-tag">${escapeHtml(g.name)}</div>
      `;
      card.addEventListener('click', () => {
        if (state.skinIndex === idx) launchGame(g);
        else { state.skinIndex = idx; SFX.move(); renderOrbitSkin(); }
      });
      card.addEventListener('dblclick', () => launchGame(g));
      card.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        state.skinIndex = idx;
        focusSkinGame(games, idx, false);
        openContextMenu(e, g);
      });
      shelf.appendChild(card);
    });

    shelf.onwheel = (ev) => {
      ev.preventDefault();
      const dir = ev.deltaY > 0 ? 1 : -1;
      const next = Math.max(0, Math.min(games.length - 1, state.skinIndex + dir));
      if (next !== state.skinIndex) {
        state.skinIndex = next;
        SFX.move();
        renderOrbitSkin();
      }
    };
    shelf.querySelector('.orbit-card.focused')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
  }

  function focusSkinGame(games, idx, playSound = false) {
    if (!games.length) {
      state.selectedGame = null;
      setBackdropImage('');
      return;
    }
    state.skinIndex = Math.max(0, Math.min(games.length - 1, idx));
    const g = games[state.skinIndex];
    state.selectedGame = g;
    if (playSound) SFX.move();

    const art = g.heroUrl || g.headerUrl || g.coverUrl || '';
    setBackdropImage(art);
    applyDynamicAccent(g);
    ensureGameColor(g);
  }

  // 1) BIG PICTURE CINEMATIC (Imgs 1-4: Hades II + FFVII Rebirth)
  function renderBigPictureSkin() {
    const stage = $('#skin-stage');
    const games = getSkinOrderedGames('all');
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const tr = cur ? (state.trophies?.games || []).find((x) => x.gameId === cur.id) : null;
    const clockTxt = $('#clock')?.textContent || '';
    const batTxt = $('#pad-battery')?.textContent || '🔋';

    stage.innerHTML = `
      <div class="bp-layout">
        <div class="bp-topbar">
          <div class="bp-store-mark">
            <img class="lume-logo small" src="./lume-icon.svg" alt="LUME" />
            <span>${escapeHtml(cur ? cur.platformLabel : 'LUME BIG PICTURE')}</span>
          </div>
          <div class="bp-top-right">
            <span>${escapeHtml(batTxt)}</span>
            <span id="skin-clock">${escapeHtml(clockTxt)}</span>
            <button class="profile-chip" id="bp-prof-btn">
              <span class="avatar-circle" style="background:${escapeHtml(state.activeProfile?.avatarColor || '#7c5cff')}">${escapeHtml(state.activeProfile?.avatarIcon || '⚡')}</span>
            </button>
          </div>
        </div>

        <div class="bp-mid">
          <div class="bp-title-block">
            <h1>${escapeHtml(cur ? cur.name : 'LUME BIG PICTURE')}</h1>
            <p>${escapeHtml(cur ? (cur.installed === false ? `Disponível na sua conta ${cur.platformLabel} · Pressione Enter para instalar` : `${cur.platformLabel} · ${formatPlaytime(cur)}`) : 'Adicione ou conecte lojas para ver seus jogos.')}</p>
          </div>

          ${cur ? `
          <div class="bp-stats-card">
            <div class="bp-stat-row"><span>🏆</span><span>${tr ? `${tr.unlocked}/${tr.total}` : '--'}</span></div>
            <div class="bp-stat-row"><span>◎</span><span>${tr ? `${tr.percent}%` : (cur.installed === false ? 'Na conta' : 'Pronto')}</span></div>
            <div class="bp-stat-row"><span>⏱</span><span>${escapeHtml(formatPlaytime(cur))}</span></div>
            <div class="bp-stat-row"><span>💾</span><span>${escapeHtml(formatBytes(cur.sizeBytes) || (cur.installed === false ? 'Não instalado' : 'Local'))}</span></div>
            <div class="bp-stat-row"><span>🎮</span><span>${escapeHtml(cur.platformLabel)}</span></div>
          </div>` : ''}
        </div>

        <div>
          <div class="bp-action-strip">
            <button class="bp-strip-btn" id="bp-settings">⚙ Configurações</button>
            <button class="bp-strip-btn" id="bp-central">🖥 Central LUME</button>
            <button class="bp-strip-btn" id="bp-toggle-wide">◫ ${state.bpWideFirst ? 'Cards Quadrados' : 'Card Wide (SteamOS)'}</button>
            <button class="bp-strip-btn" id="bp-details">ℹ Detalhes (X)</button>
            <button class="bp-strip-btn" id="bp-play">${cur?.installed === false ? '⬇ Instalar (Enter)' : '▶ Jogar (Enter)'}</button>
            <button class="bp-strip-btn" id="bp-covers">🎨 Capas</button>
            <button class="bp-strip-btn" id="bp-search">🔍 Buscar (/)</button>
            <button class="bp-strip-btn" id="bp-skin">✦ Skin (F8)</button>
          </div>

          <div class="bp-shelf ${state.bpWideFirst ? 'wide-first' : ''}" id="bp-shelf"></div>
        </div>
      </div>
    `;

    $('#bp-prof-btn')?.addEventListener('click', openProfileModal);
    $('#bp-settings')?.addEventListener('click', () => switchTab('sistema'));
    $('#bp-central')?.addEventListener('click', () => toggleCentral(true));
    $('#bp-toggle-wide')?.addEventListener('click', () => { state.bpWideFirst = !state.bpWideFirst; SFX.move(); renderBigPictureSkin(); });
    $('#bp-details')?.addEventListener('click', () => cur && openDetailsModal(cur));
    $('#bp-play')?.addEventListener('click', () => cur && launchGame(cur));
    $('#bp-covers')?.addEventListener('click', () => cur && openCoversModal(cur, 'grid'));
    $('#bp-search')?.addEventListener('click', () => { switchTab('biblioteca'); setTimeout(() => $('#search-input')?.focus(), 50); });
    $('#bp-skin')?.addEventListener('click', cycleSkin);

    const shelf = $('#bp-shelf');
    games.slice(0, 40).forEach((g, idx) => {
      const card = document.createElement('div');
      card.className = `bp-card ${idx === state.skinIndex ? 'focused' : ''} ${g.installed === false ? 'not-installed' : ''}`;
      const imgSrc = (state.bpWideFirst && idx === state.skinIndex) ? (g.headerUrl || g.heroUrl || g.coverUrl) : (g.coverUrl || g.headerUrl);
      card.innerHTML = `
        ${imgSrc ? `<img src="${escapeHtml(imgSrc)}" alt="${escapeHtml(g.name)}" loading="lazy" />` : `<div style="padding:14px;font-weight:800;">${escapeHtml(g.name)}</div>`}
        ${g.installed === false ? '<span class="bp-dl-badge" title="Disponível para instalar">⬇</span>' : ''}
      `;
      card.addEventListener('click', () => {
        if (state.skinIndex === idx) openDetailsModal(g);
        else { state.skinIndex = idx; SFX.move(); renderBigPictureSkin(); }
      });
      card.addEventListener('dblclick', () => launchGame(g));
      card.addEventListener('contextmenu', (e) => { e.preventDefault(); state.skinIndex = idx; focusSkinGame(games, idx, false); openContextMenu(e, g); });
      shelf.appendChild(card);
    });
    shelf.querySelector('.bp-card.focused')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
  }

  // 2) XBOX SERIES DASHBOARD (Img 6: Green bokeh particles + Big Hero Tile + 4 Action Blocks)
  function renderXboxSkin() {
    const stage = $('#skin-stage');
    const games = getSkinOrderedGames('all');
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const t = state.trophies || {};
    const gamerscore = (t.totalPlatinum || 0) * 100 + (t.totalGold || 0) * 50 + (t.totalSilver || 0) * 25 + (t.totalBronze || 0) * 10;
    const clockTxt = $('#clock')?.textContent || '';
    const batTxt = $('#pad-battery')?.textContent || '🔋';

    stage.innerHTML = `
      <div class="xbox-layout">
        <div class="xbox-topbar">
          <div class="xbox-profile" id="xb-profile-btn" title="Trocar perfil">
            <span class="avatar-circle" style="width:42px;height:42px;font-size:1.25rem;background:${escapeHtml(state.activeProfile?.avatarColor || '#107c10')}">${escapeHtml(state.activeProfile?.avatarIcon || '⚡')}</span>
            <div>
              <div style="font-weight:700;font-size:1rem;">${escapeHtml(state.activeProfile?.name || 'Jogador')}<span class="xbox-ult-tag">LUME</span></div>
              <div class="xbox-gamerscore"><span class="xbox-g-pill">G</span> ${gamerscore.toLocaleString('pt-BR')}</div>
            </div>
          </div>
          <div style="display:flex;align-items:center;gap:16px;font-size:1.15rem;">
            <button class="util-icon-btn" id="xb-central" title="Central LUME">🖥</button>
            <button class="util-icon-btn" id="xb-skin" title="Trocar Skin (F8)">🎨</button>
            <span>${escapeHtml(batTxt)}</span>
            <span id="skin-clock">${escapeHtml(clockTxt)}</span>
          </div>
        </div>

        <div class="xbox-main">
          <div class="xbox-hero-row" id="xb-games-row"></div>
          <div class="xbox-action-blocks">
            <button class="xbox-block" id="xb-my-games">
              <span style="font-size:1.75rem;">▤</span>
              <div><strong>Meus jogos e apps</strong><small>${state.games.length} títulos na biblioteca</small></div>
            </button>
            <button class="xbox-block" id="xb-trophies">
              <span style="font-size:1.5rem;">🏆</span>
              <div><strong>Troféus &amp; Conquistas</strong><small>${t.totalUnlocked || 0} desbloqueadas · ${t.completionPct || 0}%</small></div>
            </button>
            <button class="xbox-block" id="xb-recomps">
              <span style="font-size:1.5rem;">⚡</span>
              <div><strong>Recomps &amp; Consoles</strong><small>+2.400 ports nativos e emuladores</small></div>
            </button>
            <button class="xbox-block green-card" id="xb-stores">
              <span style="font-size:1.5rem;">🛍</span>
              <div><strong>Lojas &amp; Personalizar</strong><small>Steam, Xbox, Epic, GOG, Prime, EA</small></div>
            </button>
          </div>
        </div>

        <div style="display:flex;justify-content:space-between;align-items:center;font-size:0.86rem;color:rgba(255,255,255,0.78);">
          <span>${cur ? `Selecionado: <strong>${escapeHtml(cur.name)}</strong> (${escapeHtml(cur.platformLabel)})` : 'Xbox Series Skin'}</span>
          <div style="display:flex;gap:16px;">
            <span><kbd>Enter</kbd> Jogar</span>
            <span><kbd>X</kbd> Detalhes</span>
            <span><kbd>Y</kbd> Buscar</span>
            <span><kbd>F8</kbd> Skin</span>
          </div>
        </div>
      </div>
    `;

    $('#xb-profile-btn')?.addEventListener('click', openProfileModal);
    $('#xb-central')?.addEventListener('click', () => toggleCentral(true));
    $('#xb-skin')?.addEventListener('click', cycleSkin);
    $('#xb-my-games')?.addEventListener('click', () => switchTab('biblioteca'));
    $('#xb-trophies')?.addEventListener('click', () => switchTab('trofeus'));
    $('#xb-recomps')?.addEventListener('click', () => switchTab('recomps'));
    $('#xb-stores')?.addEventListener('click', () => switchTab('lojas'));

    const row = $('#xb-games-row');
    games.slice(0, 20).forEach((g, idx) => {
      const tile = document.createElement('div');
      tile.className = `xbox-tile ${idx === 0 ? 'hero-big' : ''} ${idx === state.skinIndex ? 'focused' : ''}`;
      tile.innerHTML = `
        ${g.coverUrl ? `<img src="${escapeHtml(g.coverUrl)}" alt="${escapeHtml(g.name)}" loading="lazy" />` : `<div style="padding:14px;font-weight:800;">${escapeHtml(g.name)}</div>`}
        <span class="xbox-tile-badge">${escapeHtml(g.platformLabel)}</span>
      `;
      tile.addEventListener('click', () => {
        if (state.skinIndex === idx) launchGame(g);
        else { state.skinIndex = idx; SFX.move(); renderXboxSkin(); }
      });
      tile.addEventListener('dblclick', () => launchGame(g));
      tile.addEventListener('contextmenu', (e) => { e.preventDefault(); state.skinIndex = idx; focusSkinGame(games, idx, false); openContextMenu(e, g); });
      row.appendChild(tile);
    });
    row.querySelector('.xbox-tile.focused')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
  }

  // 3) NINTENDO SWITCH DARK HOME (Img 7: Profiles top-left, Square Games Row, 7 Circular Icons)
  function renderSwitchSkin() {
    const stage = $('#skin-stage');
    const games = getSkinOrderedGames('all');
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const clockTxt = $('#clock')?.textContent || '';
    const batTxt = $('#pad-battery')?.textContent || '🔋';

    stage.innerHTML = `
      <div class="switch-layout">
        <div class="switch-topbar">
          <div class="switch-profiles" id="sw-profiles"></div>
          <div class="switch-status">
            <button class="util-icon-btn" id="sw-fps-btn" title="Ligar / Desligar Overlay FPS (F9)">📊</button>
            <button class="util-icon-btn" id="sw-skin-btn" title="Trocar Skin (F8)">🎨</button>
            <span id="skin-clock">${escapeHtml(clockTxt)}</span>
            <span>📶</span>
            <span>${escapeHtml(batTxt)}</span>
          </div>
        </div>

        <div class="switch-center">
          <div class="switch-title-bar">${escapeHtml(cur ? cur.name : 'LumeStation')}</div>
          <div class="switch-shelf" id="sw-shelf"></div>

          <div class="switch-circles">
            <div class="switch-circle-wrap"><button class="switch-circle-btn red" data-sw-act="lojas">🛍</button><small>Lojas</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="recomps" style="color:#fb923c;">⚡</button><small>Recomps</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="trofeus" style="color:#fbbf24;">🏆</button><small>Troféus</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="biblioteca" style="color:#38bdf8;">▦</button><small>Biblioteca</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="consoles">🕹</button><small>Consoles</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="multimidia" style="color:#4ade80;">📺</button><small>Multimídia</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="sistema">⚙</button><small>Ajustes</small></div>
            <div class="switch-circle-wrap"><button class="switch-circle-btn" data-sw-act="central">⏻</button><small>Central</small></div>
          </div>
        </div>

        <div class="switch-footer">
          <span>🎮 LumeStation Switch Mode · <kbd>F8</kbd> Trocar Skin</span>
          <span><kbd>X</kbd> Detalhes · <kbd>A / Enter</kbd> OK</span>
        </div>
      </div>
    `;

    // Profiles circles top-left
    const profBox = $('#sw-profiles');
    (state.profiles || []).forEach((p) => {
      const btn = document.createElement('button');
      btn.className = `switch-avatar-btn ${p.id === state.activeProfile?.id ? 'active' : ''}`;
      btn.style.background = p.avatarColor || '#7c5cff';
      btn.title = p.name;
      btn.textContent = p.avatarIcon || '🎮';
      btn.addEventListener('click', () => {
        if (p.id === state.activeProfile?.id) openProfileModal();
        else switchProfile(p.id);
      });
      profBox.appendChild(btn);
    });
    const addProf = document.createElement('button');
    addProf.className = 'switch-avatar-btn';
    addProf.style.background = '#46494e';
    addProf.title = 'Gerenciar / Criar Perfil';
    addProf.textContent = '+';
    addProf.addEventListener('click', openProfileModal);
    profBox.appendChild(addProf);

    $('#sw-skin-btn')?.addEventListener('click', cycleSkin);
    $('#sw-fps-btn')?.addEventListener('click', () => {
      applyFpsConfig({ enabled: !state.fps.enabled });
      showToast('Overlay de FPS', !state.fps.enabled ? 'Ativado (F9)' : 'Desativado');
    });

    const shelf = $('#sw-shelf');
    games.slice(0, 30).forEach((g, idx) => {
      const isFoc = idx === state.skinIndex;
      const wrap = document.createElement('div');
      wrap.className = `switch-case-wrap ${isFoc ? 'is-focused' : ''}`;

      const tile = document.createElement('div');
      tile.className = `switch-tile ${isFoc ? 'focused' : ''}`;
      tile.innerHTML = `
        ${g.coverUrl
          ? `<img src="${escapeHtml(g.coverUrl)}" alt="${escapeHtml(g.name)}" loading="lazy" />`
          : `<div style="padding:18px;font-weight:800;font-size:1.05rem;display:flex;align-items:center;justify-content:center;height:100%;text-align:center;">${escapeHtml(g.name)}</div>`}
        <div class="sw-gloss"></div>
        <div class="sw-ridge"></div>
      `;
      tile.addEventListener('click', () => {
        if (state.skinIndex === idx) launchGame(g);
        else { state.skinIndex = idx; SFX.move(); renderSwitchSkin(); }
      });
      tile.addEventListener('dblclick', () => launchGame(g));
      tile.addEventListener('contextmenu', (e) => { e.preventDefault(); state.skinIndex = idx; focusSkinGame(games, idx, false); openContextMenu(e, g); });
      wrap.appendChild(tile);

      if (g.coverUrl) {
        const refl = document.createElement('div');
        refl.className = 'sw-reflection';
        refl.innerHTML = `<img src="${escapeHtml(g.coverUrl)}" alt="" loading="lazy" />`;
        wrap.appendChild(refl);
      }

      shelf.appendChild(wrap);
    });
    shelf.querySelector('.switch-tile.focused')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });

    stage.querySelectorAll('[data-sw-act]').forEach((b) => {
      b.addEventListener('click', () => {
        const a = b.dataset.swAct;
        if (a === 'central') toggleCentral(true);
        else switchTab(a);
      });
    });
  }

  // 4) SIDEBAR SHOWCASE (Img 5: Assassin's Creed Valhalla left rail + large 2:3 posters)
  function renderSidebarSkin() {
    const stage = $('#skin-stage');
    const games = getSkinOrderedGames(state.sidebarFilter);
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const clockTxt = $('#clock')?.textContent || '';

    const railItems = [
      { id: 'all', icon: '▦', tip: 'Todos os Jogos' },
      { id: 'steam', icon: 'S', tip: 'Steam' },
      { id: 'xbox', icon: 'X', tip: 'Xbox PC' },
      { id: 'epic', icon: 'E', tip: 'Epic Games' },
      { id: 'gog', icon: 'G', tip: 'GOG Galaxy' },
      { id: 'prime', icon: 'P', tip: 'Prime / Luna' },
      { id: 'recomp', icon: '⚡', tip: 'Recomps' },
      { id: 'emulator', icon: '🕹', tip: 'Consoles' },
      { id: 'ea', icon: 'EA', tip: 'EA App' },
      { id: 'custom', icon: '💻', tip: 'PC Local' }
    ];

    stage.innerHTML = `
      <div class="sb-layout">
        <aside class="sb-rail" id="sb-rail">
          ${railItems.map((r) => `<button class="sb-rail-btn ${state.sidebarFilter === r.id ? 'active' : ''}" data-sb-plat="${r.id}" title="${r.tip}">${r.icon}</button>`).join('')}
        </aside>
        <div class="sb-content">
          <div class="sb-header">
            <span class="sb-header-title">Jogos ${state.sidebarFilter !== 'all' ? `· ${state.sidebarFilter.toUpperCase()}` : ''}</span>
            <div style="display:flex;align-items:center;gap:14px;">
              <span id="skin-clock" style="font-size:1.15rem;">${escapeHtml(clockTxt)}</span>
              <button class="util-icon-btn" id="sb-all-tabs" title="Biblioteca">▦</button>
              <button class="util-icon-btn" id="sb-central" title="Central LUME">🖥</button>
              <button class="util-icon-btn" id="sb-settings" title="Configurações">⚙</button>
            </div>
          </div>

          <div class="sb-hero-info">
            <h1>${escapeHtml(cur ? cur.name : 'LUME CONSOLE')}</h1>
            <p>${escapeHtml(cur ? `★ ${cur.platformLabel} · ${formatPlaytime(cur)} · ${cur.installed === false ? 'Disponível na sua conta para instalar' : (cur.installDir || 'Pronto para jogar')}` : 'Nenhum jogo nesta plataforma.')}</p>
          </div>

          <div class="sb-poster-shelf" id="sb-shelf"></div>

          <div style="display:flex;justify-content:space-between;align-items:center;font-size:0.84rem;color:rgba(255,255,255,0.75);padding-top:6px;">
            <span>${games.length} título(s)</span>
            <div style="display:flex;gap:16px;">
              <span><kbd>Enter</kbd> Jogar</span>
              <span><kbd>X</kbd> Detalhes</span>
              <span><kbd>Clique Dir.</kbd> Capas / Pasta</span>
              <span><kbd>F8</kbd> Skin</span>
            </div>
          </div>
        </div>
      </div>
    `;

    $('#sb-all-tabs')?.addEventListener('click', () => switchTab('biblioteca'));
    $('#sb-central')?.addEventListener('click', () => toggleCentral(true));
    $('#sb-settings')?.addEventListener('click', () => switchTab('sistema'));
    stage.querySelectorAll('[data-sb-plat]').forEach((b) => {
      b.addEventListener('click', () => {
        state.sidebarFilter = b.dataset.sbPlat;
        state.skinIndex = 0;
        SFX.move();
        renderSidebarSkin();
      });
    });

    const shelf = $('#sb-shelf');
    games.slice(0, 40).forEach((g, idx) => {
      const card = document.createElement('div');
      card.className = `sb-poster ${idx === state.skinIndex ? 'focused' : ''}`;
      card.innerHTML = g.coverUrl
        ? `<img src="${escapeHtml(g.coverUrl)}" alt="${escapeHtml(g.name)}" loading="lazy" />`
        : `<div style="padding:16px;font-weight:800;">${escapeHtml(g.name)}</div>`;
      card.addEventListener('click', () => {
        if (state.skinIndex === idx) openDetailsModal(g);
        else { state.skinIndex = idx; SFX.move(); renderSidebarSkin(); }
      });
      card.addEventListener('dblclick', () => launchGame(g));
      card.addEventListener('contextmenu', (e) => { e.preventDefault(); state.skinIndex = idx; focusSkinGame(games, idx, false); openContextMenu(e, g); });
      shelf.appendChild(card);
    });
    shelf.querySelector('.sb-poster.focused')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
  }

  // 5) SHELF 3D SHOWROOM (Boxshelf-inspired: 3D physical game cases + gloss sheen + shelf reflection + openable disc case)
  function getCaseColorForPlatform(plat) {
    const map = {
      steam: '#0ea5e9',
      xbox: '#16a34a',
      epic: '#334155',
      gog: '#9333ea',
      prime: '#06b6d4',
      recomp: '#7c5cff',
      emulator: '#e11d48',
      ea: '#ea580c',
      custom: '#2563eb'
    };
    return map[plat] || '#0ea5e9';
  }

  function renderShelf3DSkin() {
    const stage = $('#skin-stage');
    const games = getSkinOrderedGames(state.shelfFilter);
    focusSkinGame(games, state.skinIndex, false);
    const cur = state.selectedGame;
    const tr = cur ? (state.trophies?.games || []).find((x) => x.gameId === cur.id) : null;
    const clockTxt = $('#clock')?.textContent || '';
    const batTxt = $('#pad-battery')?.textContent || '🔋';

    const filters = [
      { id: 'all', label: 'Todos' },
      { id: 'steam', label: 'Steam' },
      { id: 'xbox', label: 'Xbox' },
      { id: 'epic', label: 'Epic' },
      { id: 'gog', label: 'GOG' },
      { id: 'recomp', label: 'Recomps' },
      { id: 'emulator', label: 'Consoles' }
    ];

    stage.innerHTML = `
      <div class="s3d-layout">
        <div class="s3d-topbar">
          <div class="s3d-brand">
            <img class="lume-logo small" src="./lume-icon.svg" alt="LUME" />
            <span>ESTANTE 3D</span>
          </div>

          <div class="s3d-pills">
            ${filters.map((f) => `<button class="s3d-pill ${state.shelfFilter === f.id ? 'active' : ''}" data-s3d-plat="${f.id}">${f.label}</button>`).join('')}
          </div>

          <div style="display:flex;align-items:center;gap:12px;">
            <button class="util-icon-btn" id="s3d-central" title="Central LUME">🖥</button>
            <button class="util-icon-btn" id="s3d-settings" title="Configurações">⚙</button>
            <button class="util-icon-btn" id="s3d-skin" title="Trocar Skin (F8)">🎨</button>
            <span>${escapeHtml(batTxt)}</span>
            <span id="skin-clock" style="font-weight:700;">${escapeHtml(clockTxt)}</span>
          </div>
        </div>

        <div class="s3d-stage" id="s3d-stage">
          <div class="s3d-spotlight"></div>
          <div class="s3d-carousel" id="s3d-carousel"></div>
          <div class="s3d-shelf-deck"></div>
        </div>

        <div class="s3d-bottom">
          <div class="s3d-info">
            <h1>${escapeHtml(cur ? cur.name : 'Sua Estante 3D')}</h1>
            <div class="s3d-meta-row">
              <span>${escapeHtml(cur ? cur.platformLabel : 'LUME CONSOLE')}</span>
              <span>·</span>
              <span>⏱ ${escapeHtml(formatPlaytime(cur))}</span>
              ${tr ? `<span>·</span><span>🏆 ${tr.unlocked}/${tr.total} (${tr.percent}%)</span>` : ''}
              ${cur?.sizeBytes ? `<span>·</span><span>💾 ${escapeHtml(formatBytes(cur.sizeBytes))}</span>` : ''}
              <span>·</span>
              <span>${games.length ? `${state.skinIndex + 1} / ${games.length}` : '0 jogos'}</span>
            </div>
          </div>

          <div class="s3d-actions">
            <button class="btn-primary" id="s3d-play">${cur?.installed === false ? '⬇ Instalar (Enter)' : '▶ Jogar (Enter)'}</button>
            <button class="btn-ghost" id="s3d-open-case">💿 Abrir Estojo (X)</button>
            <button class="btn-ghost" id="s3d-covers">🎨 Capas</button>
            <button class="btn-ghost" id="s3d-lib">▦ Biblioteca</button>
          </div>
        </div>
      </div>
    `;

    $('#s3d-central')?.addEventListener('click', () => toggleCentral(true));
    $('#s3d-settings')?.addEventListener('click', () => switchTab('sistema'));
    $('#s3d-skin')?.addEventListener('click', cycleSkin);
    $('#s3d-play')?.addEventListener('click', () => cur && launchGame(cur));
    $('#s3d-open-case')?.addEventListener('click', () => cur && openShelf3DInspect(cur, true));
    $('#s3d-covers')?.addEventListener('click', () => cur && openCoversModal(cur, 'grid'));
    $('#s3d-lib')?.addEventListener('click', () => switchTab('biblioteca'));

    stage.querySelectorAll('[data-s3d-plat]').forEach((b) => {
      b.addEventListener('click', () => {
        state.shelfFilter = b.dataset.s3dPlat;
        state.skinIndex = 0;
        SFX.move();
        renderShelf3DSkin();
      });
    });

    const carousel = $('#s3d-carousel');
    if (!games.length) {
      carousel.innerHTML = `<div class="empty-state">Nenhum jogo nesta prateleira. Conecte lojas ou escolha "Todos".</div>`;
      return;
    }

    const total = games.length;
    const maxRadius = Math.min(4, Math.floor((total - 1) / 2));
    const renderedIndices = new Set();

    // Circular symmetric CoverFlow: center (d=0) is ALWAYS the selected/most recent game,
    // with other games fanned smoothly on BOTH the left (-maxRadius..-1) and right (+1..+maxRadius)!
    for (let d = -maxRadius; d <= maxRadius; d++) {
      const idx = ((state.skinIndex + d) % total + total) % total;
      if (renderedIndices.has(idx)) continue;
      renderedIndices.add(idx);
      const g = games[idx];
      const abs = Math.abs(d);
      const sign = Math.sign(d);
      const isFocused = d === 0;
      const caseColor = getCaseColorForPlatform(g.platform);
      const imgSrc = g.coverUrl || g.headerUrl || '';

      const tx = isFocused ? 0 : sign * (186 + (abs - 1) * 116);
      const tz = isFocused ? 115 : -68 - (abs - 1) * 58;
      const ry = isFocused ? 0 : -sign * Math.min(56, 36 + (abs - 1) * 8);
      const sc = isFocused ? 1.08 : Math.max(0.74, 0.94 - (abs - 1) * 0.06);
      const op = isFocused ? 1 : Math.max(0.32, 1 - abs * 0.16);

      const item = document.createElement('div');
      item.className = `s3d-item ${isFocused ? 'focused' : ''}`;
      item.style.setProperty('--case-color', caseColor);
      item.style.transform = `translateX(${tx}px) translateZ(${tz}px) rotateY(${ry}deg) scale(${sc})`;
      item.style.opacity = String(op);
      item.style.zIndex = String(20 - abs);

      item.innerHTML = `
        <div class="s3d-case">
          <div class="s3d-spine"><span>${escapeHtml(g.name)}</span></div>
          <div class="s3d-right-edge"></div>
          <div class="s3d-cover">
            <div class="s3d-case-header">
              <span>${escapeHtml(g.platformLabel)}</span>
              <span>${g.installed === false ? '☁' : '●'}</span>
            </div>
            ${imgSrc
              ? `<img src="${escapeHtml(imgSrc)}" alt="${escapeHtml(g.name)}" loading="lazy" />`
              : `<div class="s3d-cover-fallback">${escapeHtml(g.name)}</div>`}
            <div class="s3d-gloss"></div>
            <div class="s3d-edge-sheen"></div>
          </div>
        </div>
        ${imgSrc ? `<div class="s3d-reflection"><img src="${escapeHtml(imgSrc)}" alt="" /></div>` : ''}
      `;

      // Live glossy 3D tilt following pointer on the centered physical case
      if (isFocused) {
        const box = item.querySelector('.s3d-case');
        item.addEventListener('mousemove', (ev) => {
          const rect = item.getBoundingClientRect();
          const px = (ev.clientX - rect.left) / rect.width;
          const py = (ev.clientY - rect.top) / rect.height;
          box.style.setProperty('--tilt-y', `${((px - 0.5) * 22).toFixed(1)}deg`);
          box.style.setProperty('--tilt-x', `${((0.5 - py) * 16).toFixed(1)}deg`);
          box.style.setProperty('--glare-x', `${Math.round(px * 100)}%`);
          box.style.setProperty('--glare-y', `${Math.round(py * 100)}%`);
        });
        item.addEventListener('mouseleave', () => {
          box.style.setProperty('--tilt-y', '0deg');
          box.style.setProperty('--tilt-x', '0deg');
          box.style.setProperty('--glare-x', '30%');
          box.style.setProperty('--glare-y', '22%');
        });
      }

      item.addEventListener('click', () => {
        if (isFocused) openShelf3DInspect(g, true);
        else { state.skinIndex = idx; SFX.move(); renderShelf3DSkin(); }
      });
      item.addEventListener('dblclick', () => launchGame(g));
      item.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        state.skinIndex = idx;
        focusSkinGame(games, idx, false);
        openContextMenu(e, g);
      });
      carousel.appendChild(item);
    }

    // Mouse wheel slides through the 3D shelf smoothly
    const s3dStage = $('#s3d-stage');
    s3dStage.onwheel = (ev) => {
      ev.preventDefault();
      const dir = ev.deltaY > 0 ? 1 : -1;
      const next = Math.max(0, Math.min(games.length - 1, state.skinIndex + dir));
      if (next !== state.skinIndex) {
        state.skinIndex = next;
        SFX.move();
        renderShelf3DSkin();
      }
    };
  }

  // ─── 3D PHYSICAL CASE INSPECTOR (OPEN HINGED CASE + HOLOGRAPHIC DISC + BACK FLIP) ───
  function openShelf3DInspect(game, openImmediately = true) {
    if (!game) return;
    state.inspect3DGame = game;
    state.inspect3DOpened = false;
    state.inspect3DFlipped = false;

    const modal = $('#s3d-inspect-modal');
    const caseEl = $('#s3d-inspect-case');
    const discEl = $('#s3d-disc');
    const caseColor = getCaseColorForPlatform(game.platform);
    const tr = (state.trophies?.games || []).find((x) => x.gameId === game.id);
    const isFav = (state.prefs.favorites || []).includes(game.id);
    const isInst = game.installed !== false;
    const cover = game.coverUrl || game.headerUrl || '';
    const hero = game.heroUrl || game.headerUrl || cover;

    caseEl.style.setProperty('--case-color', caseColor);
    caseEl.classList.remove('opened', 'flipped');
    discEl.classList.remove('launching');

    $('#s3d-ins-plat').textContent = game.platformLabel;
    $('#s3d-ins-title').textContent = game.name;
    $('#s3d-ins-spine-title').textContent = game.name;
    $('#s3d-front-plat').textContent = game.platformLabel;
    $('#s3d-front-img').src = cover;
    $('#s3d-disc-art').src = cover || hero;
    $('#s3d-disc-play').textContent = isInst ? '▶ Carregar Disco & Jogar' : '⬇ Instalar na Loja';

    $('#s3d-man-title').textContent = game.name;
    $('#s3d-man-stats').innerHTML = [
      `🎮 Plataforma: <strong>${escapeHtml(game.platformLabel)}</strong>`,
      `📌 Status: <strong>${isInst ? 'Instalado no PC' : 'Na conta (para instalar)'}</strong>`,
      `⏱ Tempo jogado: <strong>${escapeHtml(formatPlaytime(game))}</strong>`,
      `💾 Tamanho: <strong>${escapeHtml(formatBytes(game.sizeBytes) || 'N/D')}</strong>`,
      `🏆 Troféus: <strong>${tr ? `${tr.unlocked}/${tr.total} (${tr.percent}%)` : 'Nenhum sincronizado'}</strong>`
    ].map((line) => `<div>${line}</div>`).join('');
    $('#s3d-man-fav').textContent = isFav ? '♥ Favoritado' : '♡ Favoritar';
    $('#s3d-man-folder').disabled = !isInst || (!game.installDir && !game.exePath);

    $('#s3d-back-hero').style.backgroundImage = hero ? `url("${hero}")` : 'none';
    $('#s3d-back-plat').textContent = `${game.platformLabel} · EDIÇÃO COLECIONADOR`;
    $('#s3d-back-title').textContent = game.name;
    $('#s3d-back-meta').innerHTML = [
      `• Tempo de jogo registrado: ${escapeHtml(formatPlaytime(game))}`,
      `• Troféus: ${tr ? `${tr.unlocked} de ${tr.total} conquistas (${tr.percent}%)` : 'Compatível com LUME Trophies'}`,
      `• Local: ${escapeHtml(game.installDir || game.launchUri || 'Biblioteca Digital')}`
    ].map((l) => `<div>${l}</div>`).join('');
    $('#s3d-back-code').textContent = `LUME-${String(game.appId || game.platform || 'PC').toUpperCase().slice(0, 12)}`;

    modal.classList.remove('hidden');
    SFX.drawer();

    if (openImmediately) {
      setTimeout(() => {
        if (state.inspect3DGame === game && !modal.classList.contains('hidden')) {
          state.inspect3DOpened = true;
          caseEl.classList.add('opened');
        }
      }, 120);
    }
  }

  function closeShelf3DInspect() {
    $('#s3d-inspect-modal')?.classList.add('hidden');
    $('#s3d-inspect-case')?.classList.remove('opened', 'flipped');
    state.inspect3DGame = null;
    state.inspect3DOpened = false;
    state.inspect3DFlipped = false;
  }

  function toggleShelf3DOpen() {
    const caseEl = $('#s3d-inspect-case');
    if (!caseEl || !state.inspect3DGame) return;
    if (state.inspect3DFlipped) {
      state.inspect3DFlipped = false;
      caseEl.classList.remove('flipped');
    }
    state.inspect3DOpened = !state.inspect3DOpened;
    caseEl.classList.toggle('opened', state.inspect3DOpened);
    SFX.drawer();
  }

  function toggleShelf3DFlip() {
    const caseEl = $('#s3d-inspect-case');
    if (!caseEl || !state.inspect3DGame) return;
    if (state.inspect3DOpened) {
      state.inspect3DOpened = false;
      caseEl.classList.remove('opened');
    }
    state.inspect3DFlipped = !state.inspect3DFlipped;
    caseEl.classList.toggle('flipped', state.inspect3DFlipped);
    SFX.move();
  }

  function launchWithDiscAnim(game) {
    if (!game) return;
    const disc = $('#s3d-disc');
    if (disc) {
      disc.classList.add('launching');
      SFX.confirm();
      setTimeout(() => {
        closeShelf3DInspect();
        launchGame(game);
      }, 520);
    } else {
      closeShelf3DInspect();
      launchGame(game);
    }
  }

  // ─── CINEMATIC GAME DETAILS MODAL (Imgs 3 & 4) ───
  function openDetailsModal(game) {
    if (!game) return;
    state.detailsGame = game;
    const modal = $('#details-modal');
    const tr = (state.trophies?.games || []).find((x) => x.gameId === game.id);
    const t = state.trophies || {};
    const isFav = (state.prefs.favorites || []).includes(game.id);
    const isInst = game.installed !== false;

    const bgArt = game.heroUrl || game.headerUrl || game.coverUrl || '';
    $('#details-bg').style.backgroundImage = bgArt ? `url("${bgArt}")` : 'none';
    $('#det-avatar').textContent = state.activeProfile?.avatarIcon || '⚡';
    $('#det-avatar').style.background = state.activeProfile?.avatarColor || '#7c5cff';
    $('#det-trophy-bar').textContent = `🏆 ${t.totalPlatinum || 0} · 🥇 ${t.totalGold || 0} · 🥈 ${t.totalSilver || 0} · 🥉 ${t.totalBronze || 0}`;
    $('#det-top-title').textContent = game.name;
    $('#det-platform').textContent = game.platformLabel;
    $('#det-cover-img').src = game.coverUrl || game.headerUrl || '';
    $('#det-source-label').textContent = game.platformLabel;
    $('#det-status-badge').textContent = isInst ? 'INSTALADO' : 'NA CONTA';
    $('#det-btn-play').textContent = isInst ? '▶ Jogar' : '⬇ Instalar';
    updateDetailsFrameGenButton(game.id);
    $('#det-btn-fav').textContent = isFav ? '♥' : '♡';
    $('#det-btn-rename')?.classList.toggle('hidden', !isNonStoreGame(game));
    $('#det-btn-folder').disabled = !isInst || (!game.installDir && !game.exePath);
    $('#det-hero-title').textContent = game.name;
    $('#det-hero-path').textContent = game.installDir || game.exePath || game.launchUri || '';

    $('#det-meta-list').innerHTML = [
      ['⏱', formatPlaytime(game)],
      ['💾', formatBytes(game.sizeBytes) || (isInst ? 'Instalado no PC' : 'Não instalado')],
      ['🏆', tr ? `${tr.unlocked}/${tr.total} conquistas (${tr.percent}%)${tr.hasPlatinum ? ' · PLATINADO' : ''}` : 'Sem conquistas sincronizadas'],
      ['🏷', game.platformLabel]
    ].map(([ic, txt]) => `<div class="det-meta-row"><span>${ic}</span><span>${escapeHtml(txt)}</span></div>`).join('');

    modal.classList.remove('hidden');
    SFX.drawer();

    // Show 1-click "Exportar Atalho p/ Steam" button for any non-Steam installed / emulator game (#19)
    const expSteamBtn = $('#det-btn-export-steam');
    if (expSteamBtn) {
      const canExport = game.platform !== 'steam' && (game.installed !== false || game.platform === 'emulator');
      expSteamBtn.classList.toggle('hidden', !canExport);
      expSteamBtn.disabled = false;
      expSteamBtn.textContent = '🎮 Exportar Atalho p/ Steam';
    }

    // Load per-game Mods, HD Textures & Launch Options (#10) + Versioned Save Backups (#14)
    loadGameModsPanel(game);
    loadGameSavesPanel(game);

    // Load full game details + HD Screenshots carousel (#20)
    const synSource = $('#det-syn-source');
    const synText = $('#det-syn-text');
    const synTags = $('#det-syn-tags');
    const shotsBox = $('#det-screenshots-box');
    const shotsStrip = $('#det-screenshots-strip');
    if (synSource) synSource.textContent = 'Buscando ficha...';
    if (synText) synText.textContent = 'Carregando descrição e screenshots do jogo...';
    if (synTags) synTags.innerHTML = '';
    if (shotsBox) shotsBox.classList.add('hidden');
    if (shotsStrip) shotsStrip.innerHTML = '';

    const targetId = game.id;
    invoke('game:synopsis', { id: targetId }).then((res) => {
      if (state.detailsGame?.id !== targetId) return;
      const s = res?.synopsis;
      if (s && s.summary) {
        if (synSource) synSource.textContent = s.source || 'LumeStation';
        if (synText) synText.textContent = s.summary;
        if (synTags) {
          const chips = [];
          if (s.metacriticScore > 0) chips.push(`⭐ Metacritic ${s.metacriticScore}`);
          if (s.genres) chips.push(`🏷 ${s.genres}`);
          if (s.developer) chips.push(`🏢 ${s.developer}`);
          if (s.publisher && s.publisher !== s.developer) chips.push(`📦 ${s.publisher}`);
          if (s.releaseDate) chips.push(`📅 ${s.releaseDate}`);
          synTags.innerHTML = chips.map((c) => `<span class="meta-chip">${escapeHtml(c)}</span>`).join('');
        }
        if (shotsBox && shotsStrip && Array.isArray(s.screenshots) && s.screenshots.length) {
          shotsStrip.innerHTML = s.screenshots.map((u, idx) =>
            `<img class="det-shot-img" src="${escapeHtml(u)}" alt="Screenshot ${idx + 1}" loading="lazy" data-det-shot="${idx}" />`
          ).join('');
          shotsStrip.querySelectorAll('[data-det-shot]').forEach((img) => img.addEventListener('click', () => {
            openShotLightbox(img.src, `${game.name} — Screenshot HD`, null);
          }));
          shotsBox.classList.remove('hidden');
        }
      } else {
        if (synSource) synSource.textContent = game.platformLabel || 'PC';
        if (synText) synText.textContent = `${game.name} — disponível na sua biblioteca do LumeStation.`;
      }
    }).catch(() => {});
  }

  function closeDetailsModal() {
    $('#details-modal')?.classList.add('hidden');
    state.detailsGame = null;
  }

  let lastSkinCycleAt = 0;
  // ═══════════════════ GLOBAL BIG PICTURE MODE & REAL-TIME SKIN SWITCHER (v3.0.0) ═══════════════════
  const SKIN_CATALOG = [
    { id: 'ps5',        name: 'PS5 Console',     sub: 'Dock superior + Hero imersivo',      rgb: '56, 189, 248',  icon: '🎮' },
    { id: 'xmb',        name: 'XMB (PS3 / PSP)', sub: 'Categorias cruzadas + fita animada', rgb: '56, 189, 248',  icon: '🌊' },
    { id: 'orbit',      name: 'Orbit Hub',       sub: 'Cartões amplos + Barra verde neon',  rgb: '101, 232, 23',  icon: '🟢' },
    { id: 'xbox',       name: 'Xbox Series',     sub: 'Dashboard dinâmico com partículas',  rgb: '16, 185, 129',  icon: '❎' },
    { id: 'switch',     name: 'Nintendo Switch', sub: 'Faixa horizontal + ícones limpos',   rgb: '0, 195, 227',   icon: '🕹' },
    { id: 'lume',       name: 'Lume',            sub: 'Rail lateral + Banner editorial & destaques', rgb: '229, 9, 20',   icon: '✨' },
    { id: 'shelf3d',    name: 'Shelf 3D',        sub: 'Estante física com caixas 3D',       rgb: '245, 158, 11',  icon: '💿' },
    { id: 'sidebar',    name: 'Sidebar Pro',     sub: 'Lista lateral rápida + Hero',        rgb: '168, 85, 247',  icon: '📑' },
    { id: 'bigpicture', name: 'Cinema Shelf',    sub: 'Carrossel cinematográfico widescreen', rgb: '244, 63, 94', icon: '🎬' }
  ];

  const bpState = {
    cursorTimer: null,
    skinSwitcherOpen: false,
    skinSwitcherIdx: 0,
    prevSkinBeforePreview: null
  };

  function hideCursorInBigPicture() {
    if (state.prefs.bigPicture) document.body.classList.add('bp-cursor-hidden');
  }

  function revealCursorTemporarily() {
    document.body.classList.remove('bp-cursor-hidden');
    clearTimeout(bpState.cursorTimer);
    if (state.prefs.bigPicture) {
      bpState.cursorTimer = setTimeout(() => {
        if (state.prefs.bigPicture) document.body.classList.add('bp-cursor-hidden');
      }, 2400);
    }
  }

  window.addEventListener('mousemove', revealCursorTemporarily, { passive: true });
  window.addEventListener('mousedown', revealCursorTemporarily, { passive: true });

  function getSkinGlyphs() {
    const sk = (state.prefs.skin || 'ps5').toLowerCase();
    if (sk === 'ps5') return { a: '✕', b: '○', x: '□', y: '△', lb: 'L1', rb: 'R1', start: 'Options', sel: 'Touchpad' };
    if (sk === 'switch') return { a: 'A', b: 'B', x: 'X', y: 'Y', lb: 'L', rb: 'R', start: '+', sel: '−' };
    return { a: 'A', b: 'B', x: 'X', y: 'Y', lb: 'LB', rb: 'RB', start: 'Start', sel: 'View' };
  }

  function syncBigPictureChrome() {
    const on = !!state.prefs.bigPicture;
    const hdrBtn = $('#btn-bigpicture-mode');
    if (hdrBtn) {
      hdrBtn.classList.toggle('active', on);
      const txt = $('#btn-bp-hdr-txt');
      if (txt) txt.textContent = on ? 'Modo Desktop' : 'Big Picture';
    }
    const bar = $('#bp-hints-bar');
    if (bar) {
      bar.classList.toggle('hidden', !on);
      if (on) {
        const g = getSkinGlyphs();
        const items = $('#bp-hints-items');
        if (items) {
          items.innerHTML = `
            <span class="bph-pill"><kbd>${g.a}</kbd> Confirmar</span>
            <span class="bph-pill"><kbd>${g.b}</kbd> Voltar</span>
            <span class="bph-pill"><kbd>${g.x}</kbd> Detalhes</span>
            <span class="bph-pill"><kbd>${g.lb}/${g.rb}</kbd> Abas</span>
            <span class="bph-pill"><kbd>${g.sel}</kbd> Skins</span>
            <span class="bph-pill"><kbd>${g.start}</kbd> Menu</span>
            <span class="bph-pill"><kbd>RS</kbd> Mouse · <kbd>RT/R3</kbd> Clique · <kbd>LT</kbd> Opções</span>
          `;
        }
      }
    }
    if (!on) {
      document.body.classList.remove('bp-cursor-hidden');
      clearTimeout(bpState.cursorTimer);
    } else {
      revealCursorTemporarily();
    }
  }

  async function setBigPictureMode(enabled) {
    const next = !!enabled;
    state.prefs.bigPicture = next;
    state.prefs.fullscreen = next;
    const res = await invoke('window:bigpicture', { enabled: next });
    if (res && res.ok) {
      state.fullscreen = !!res.fullscreen;
    }
    applyPrefs();
    renderHome();
    if (next) {
      SFX.bigPictureEnter();
      hideCursorInBigPicture();
      showToast('Modo Big Picture Ativado 🎮', 'Tela cheia TV + navegação total por controle (Alt+Enter para Modo Desktop).');
    } else {
      SFX.bigPictureExit();
      showToast('Modo Desktop Ativado 🖥', 'Janela normal restaurada com mouse e barras padrão.');
    }
  }

  function switchSkinPreservingFocus(targetSkin, persist = true) {
    if (!SKINS.includes(targetSkin)) return;
    const keepGameId = state.selectedGame?.id || null;
    state.prefs.skin = targetSkin;
    document.body.dataset.skin = targetSkin;

    if (targetSkin === 'ps5') {
      // Always show the full Welcome Hub (Troféus, Armazenamento, Grátis da Semana, Recentes) immediately without needing an extra Esc!
      state.dockIndex = 0;
      state.homeZone = 'dock';
    } else if (keepGameId) {
      // Preserve exact focused game across custom skin layouts!
      const ordered = targetSkin === 'orbit' ? getOrbitFilteredGames() : getSkinOrderedGames('all');
      const idx = ordered.findIndex((g) => g.id === keepGameId);
      if (idx >= 0) state.skinIndex = idx;
    }

    syncBigPictureChrome();
    if (persist) savePrefs();
    else applyPrefs();
    renderHome();
  }

  function openSkinSwitcher() {
    const modal = $('#bp-skin-switcher');
    if (!modal) return;
    bpState.skinSwitcherOpen = true;
    bpState.prevSkinBeforePreview = state.prefs.skin || 'ps5';
    bpState.skinSwitcherIdx = Math.max(0, SKIN_CATALOG.findIndex((s) => s.id === bpState.prevSkinBeforePreview));
    modal.classList.remove('hidden');
    SFX.drawer();
    renderSkinSwitcherCards();
  }

  function closeSkinSwitcher(confirm) {
    const modal = $('#bp-skin-switcher');
    if (!modal) return;
    bpState.skinSwitcherOpen = false;
    modal.classList.add('hidden');
    if (confirm) {
      const chosen = SKIN_CATALOG[bpState.skinSwitcherIdx];
      if (chosen) {
        switchSkinPreservingFocus(chosen.id, true);
        SFX.confirm();
        showToast('Skin Aplicada 🎨', `${chosen.name} — foco mantido${state.selectedGame ? ` em ${state.selectedGame.name}` : ''}!`);
      }
    } else if (bpState.prevSkinBeforePreview) {
      switchSkinPreservingFocus(bpState.prevSkinBeforePreview, false);
      SFX.back();
    }
  }

  function renderSkinSwitcherCards() {
    const grid = $('#bps-grid');
    if (!grid) return;
    grid.innerHTML = SKIN_CATALOG.map((s, i) => `
      <button class="bps-item ${i === bpState.skinSwitcherIdx ? 'active' : ''}" style="--sk-rgb:${s.rgb};" data-bps-idx="${i}">
        <span class="bps-ico">${s.icon}</span>
        <strong>${escapeHtml(s.name)}</strong>
        <small>${escapeHtml(s.sub)}</small>
      </button>
    `).join('');
    grid.querySelectorAll('[data-bps-idx]').forEach((btn) => {
      btn.addEventListener('click', () => {
        bpState.skinSwitcherIdx = Number(btn.dataset.bpsIdx);
        closeSkinSwitcher(true);
      });
    });
    grid.querySelector('.bps-item.active')?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
  }

  function moveSkinSwitcher(delta) {
    bpState.skinSwitcherIdx = (bpState.skinSwitcherIdx + delta + SKIN_CATALOG.length) % SKIN_CATALOG.length;
    const preview = SKIN_CATALOG[bpState.skinSwitcherIdx];
    if (preview) {
      switchSkinPreservingFocus(preview.id, false);
      SFX.skinSwitch(preview.id);
    }
    renderSkinSwitcherCards();
  }

  function cycleSkin() {
    const now = Date.now();
    if (now - lastSkinCycleAt < 220) return;
    lastSkinCycleAt = now;
    const next = SKINS[(SKINS.indexOf(state.prefs.skin || 'ps5') + 1) % SKINS.length];
    switchSkinPreservingFocus(next, true);
    SFX.skinSwitch(next);
    showToast('Skin do Console (F8)', `Layout ativo: ${next.toUpperCase()}`);
  }

  // ── Authentic Official Console Brand SVGs & Compact Consoles View ──
  function getConsoleBrandSvg(id) {
    const logos = {
      pcsx2: `<svg viewBox="0 0 110 28" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M8 6h20c4 0 7 2 7 5.5S32 17 28 17H14v6H8V6zm6 6h12c1.5 0 2.5-.6 2.5-1.6S27.5 9 26 9H14v3z" fill="#3b82f6"/><path d="M40 18h18c1.6 0 2.5-.6 2.5-1.5s-.9-1.5-2.5-1.5H45c-4 0-6.8-2-6.8-5S41 6 45.5 6H64v4H46c-1.4 0-2.2.5-2.2 1.3s.8 1.3 2.2 1.3h12.5c4.3 0 7 2 7 5.2S62.8 23 58 23H40v-5z" fill="#60a5fa"/><path d="M70 6h26c4 0 6.8 2 6.8 5.2 0 2.5-1.5 4.2-4.8 5.2L79 20h24v3H70v-4.5l22.5-4.8c2-.4 3-1 3-2s-1-1.7-3-1.7H70V6z" fill="#93c5fd"/></svg>`,
      duckstation: `<svg viewBox="0 0 112 28" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M12 23V5l9 3v12.5l-9 2.5z" fill="#e11d48"/><path d="M21 15l10-3.2c3-1 4.5.3 4.5 2.4 0 2-1.6 3.5-4.8 4.4L21 21.5V15z" fill="#facc15"/><path d="M8 18.2l11-3.3v3.8l-7.5 2.2c-2.5.7-4.5-.1-4.5-1.4 0-.6.3-1 1-1.3z" fill="#38bdf8"/><path d="M22 10.2l6.2 1.9c1.8.6 2.6 1.5 2.6 2.4 0 .6-.2 1-.6 1.3l-8.2-2.6v-3z" fill="#22c55e"/><text x="41" y="20" fill="#e2e8f0" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="14" letter-spacing="0.5">PS1</text></svg>`,
      rpcs3: `<svg viewBox="0 0 104 28" fill="none" xmlns="http://www.w3.org/2000/svg"><text x="6" y="21" fill="#e2e8f0" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="19" letter-spacing="3">PS</text><text x="48" y="21" fill="#818cf8" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="20">3</text><rect x="6" y="24" width="60" height="2" rx="1" fill="#6366f1"/></svg>`,
      ppsspp: `<svg viewBox="0 0 104 28" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M6 21V7h18c3.6 0 5.6 1.5 5.6 4.2S27.6 15.5 24 15.5H12V21H6zm6-8.5h10.5c1.3 0 2.1-.5 2.1-1.3S23.8 10 22.5 10H12v2.5z" fill="#38bdf8"/><path d="M35 17.5h15.5c1.3 0 2-.4 2-1.1s-.7-1.1-2-1.1H40c-3.5 0-5.6-1.5-5.6-4.1S36.6 7 40.5 7H56v3H41.5c-1.2 0-1.9.4-1.9 1s.7 1 1.9 1h10c3.8 0 6 1.5 6 4.3S55.3 21 51 21H35v-3.5z" fill="#e0f2fe"/><path d="M63 21V7h18c3.6 0 5.6 1.5 5.6 4.2S84.6 15.5 81 15.5H69V21h-6zm6-8.5h10.5c1.3 0 2.1-.5 2.1-1.3S80.8 10 79.5 10H69v2.5z" fill="#38bdf8"/></svg>`,
      vita3k: `<svg viewBox="0 0 116 28" fill="none" xmlns="http://www.w3.org/2000/svg"><text x="4" y="20" fill="#60a5fa" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="14" letter-spacing="1">PS</text><text x="29" y="20" fill="#f8fafc" font-family="Segoe UI,Arial,sans-serif" font-weight="300" font-size="16" letter-spacing="2.5">VITA</text></svg>`,
      dolphin: `<svg viewBox="0 0 116 28" fill="none" xmlns="http://www.w3.org/2000/svg"><polygon points="16,3 27,9 27,20 16,26 5,20 5,9" fill="#6366f1" stroke="#a5b4fc" stroke-width="1.5"/><polygon points="16,3 27,9 16,15 5,9" fill="#818cf8"/><polygon points="16,15 27,9 27,20 16,26" fill="#4f46e5"/><text x="34" y="20" fill="#e0f2fe" font-family="Segoe UI,Arial,sans-serif" font-weight="800" font-size="14">GC</text><text x="58" y="20" fill="#38bdf8" font-family="Segoe UI,Arial,sans-serif" font-weight="700" font-size="15">Wii</text></svg>`,
      cemu: `<svg viewBox="0 0 108 28" fill="none" xmlns="http://www.w3.org/2000/svg"><text x="6" y="21" fill="#e2e8f0" font-family="Segoe UI,Arial,sans-serif" font-weight="800" font-size="18" letter-spacing="0.5">Wii</text><rect x="46" y="4" width="24" height="20" rx="6" fill="#009ac7"/><text x="52" y="20" fill="#ffffff" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="15">U</text></svg>`,
      azahar: `<svg viewBox="0 0 116 28" fill="none" xmlns="http://www.w3.org/2000/svg"><text x="4" y="20" fill="#f8fafc" font-family="Segoe UI,Arial,sans-serif" font-weight="800" font-size="14" letter-spacing="0.5">3</text><text x="15" y="20" fill="#ef4444" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="16">DS</text><rect x="44" y="7" width="12" height="14" rx="2.5" stroke="#94a3b8" stroke-width="1.6"/><rect x="47" y="10" width="6" height="4" rx="0.8" fill="#fb923c"/><rect x="47" y="16" width="6" height="3" rx="0.8" fill="#cbd5e1"/></svg>`,
      melonds: `<svg viewBox="0 0 112 28" fill="none" xmlns="http://www.w3.org/2000/svg"><rect x="6" y="6" width="13" height="10" rx="2" stroke="#2dd4bf" stroke-width="2"/><rect x="13" y="12" width="13" height="10" rx="2" stroke="#99f6e4" stroke-width="2" fill="rgba(15,23,42,0.8)"/><text x="34" y="20" fill="#e2e8f0" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="15" letter-spacing="1">NDS</text></svg>`,
      xenia: `<svg viewBox="0 0 120 28" fill="none" xmlns="http://www.w3.org/2000/svg"><circle cx="15" cy="14" r="11" fill="#e2e8f0"/><path d="M8.5 7.5c4.5 2.5 8.5 6.5 13 13M21.5 7.5c-4.5 2.5-8.5 6.5-13 13" stroke="#16a34a" stroke-width="3" stroke-linecap="round"/><text x="31" y="19" fill="#e2e8f0" font-family="Segoe UI,Arial,sans-serif" font-weight="800" font-size="11.5">XBOX</text><text x="69" y="19" fill="#4ade80" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="12.5">360</text></svg>`,
      xemu: `<svg viewBox="0 0 112 28" fill="none" xmlns="http://www.w3.org/2000/svg"><circle cx="15" cy="14" r="11" fill="#14532d" stroke="#22c55e" stroke-width="1.5"/><path d="M9 8l12 12M21 8L9 20" stroke="#4ade80" stroke-width="3.2" stroke-linecap="round"/><text x="33" y="19.5" fill="#4ade80" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="14" letter-spacing="1.2">XBOX</text></svg>`,
      switch: `<svg viewBox="0 0 116 28" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M13 4h-3C6.7 4 4 6.7 4 10v8c0 3.3 2.7 6 6 6h3V4z" stroke="#ef4444" stroke-width="2.2"/><circle cx="9" cy="10.5" r="2" fill="#ef4444"/><path d="M16 4h3c3.3 0 6 2.7 6 6v8c0 3.3-2.7 6-6 6h-3V4z" fill="#ef4444"/><circle cx="20.5" cy="16.5" r="2.2" fill="#0f172a"/><text x="32" y="19" fill="#f8fafc" font-family="Segoe UI,Arial,sans-serif" font-weight="900" font-size="12.5" letter-spacing="0.8">SWITCH</text></svg>`,
      retroarch: `<svg viewBox="0 0 118 28" fill="none" xmlns="http://www.w3.org/2000/svg"><path d="M9 9h3v3H9V9zm12 0h3v3h-3V9zM6 12h21v6h-3v3h-3v-3h-9v3H9v-3H6v-6zm5 2v2h2v-2h-2zm8 0v2h2v-2h-2z" fill="#c084fc"/><text x="32" y="19" fill="#e9d5ff" font-family="Segoe UI,Arial,sans-serif" font-weight="800" font-size="12">RETRO</text></svg>`
    };
    return logos[id] || `<svg viewBox="0 0 40 28" fill="none"><rect x="4" y="6" width="32" height="16" rx="8" stroke="#38bdf8" stroke-width="2"/><circle cx="14" cy="14" r="2.5" fill="#38bdf8"/><circle cx="26" cy="14" r="2.5" fill="#38bdf8"/></svg>`;
  }

  function renderConsolesView() {
    const grid = $('#emulators-grid');
    if (!grid) return;

    grid.innerHTML = (state.emulators || []).map((e) => {
      const bios = e.bios || { requiresBios: false, status: 'optional', message: '' };
      const biosBadge = bios.requiresBios
        ? (bios.status === 'ok'
            ? `<span class="emu-bios-pill ok" title="${escapeHtml(bios.message)}">✓ BIOS</span>`
            : `<span class="emu-bios-pill missing" title="${escapeHtml(bios.message)}">⚠ BIOS</span>`)
        : `<span class="emu-bios-pill optional" title="${escapeHtml(bios.message)}">✓ Sem BIOS</span>`;

      const accent = e.accentHue || '#38bdf8';
      const secondAction = e.canAutoInstall
        ? `<button class="btn-ghost compact" data-emu-install="${escapeHtml(e.id)}" title="Baixa e configura a build oficial do ${escapeHtml(e.name)}">${e.installed ? '⬆ Atualizar' : '⬇ Instalar'}</button>`
        : (e.officialUrl ? `<button class="btn-ghost compact" data-emu-site="${escapeHtml(e.officialUrl)}">🌐 Oficial</button>` : '');

      const hasBiosBtn = !!bios.requiresBios;
      const hasOpenBtn = !!e.installed;

      return `
      <div class="orbit-sys-card ${e.installed ? 'selected' : ''}" style="--emu-accent:${escapeHtml(accent)};">
        <div class="emu-card-top">
          <div class="emu-logo-box" title="${escapeHtml(e.consoleName)}">${getConsoleBrandSvg(e.id)}</div>
          <span class="store-status ${e.installed ? 'connected' : ''}">${e.installed ? `● ${escapeHtml(e.name)}` : `○ ${escapeHtml(e.name)}`}</span>
        </div>
        <div class="emu-card-mid">
          <div class="emu-title-row">
            <strong>${escapeHtml(e.consoleName)}</strong>
            ${biosBadge}
          </div>
          <small>${e.romCount || 0} jogo(s) · ${escapeHtml((e.extensions || []).slice(0, 3).join(' '))}</small>
          <div class="emu-rom-path" title="${escapeHtml(e.romsDir || 'Nenhuma pasta de ROMs definida')}">${escapeHtml(e.romsDir || 'Sem pasta de ROMs')}</div>
        </div>
        <div class="emu-actions-grid">
          <button class="btn-primary compact" data-emu-roms="${escapeHtml(e.id)}">📂 ROMs</button>
          ${secondAction || `<button class="btn-ghost compact" data-emu-exe="${escapeHtml(e.id)}">⚙ .exe</button>`}
          ${secondAction ? `<button class="btn-ghost compact ${!hasBiosBtn && !hasOpenBtn ? 'emu-btn-full' : ''}" data-emu-exe="${escapeHtml(e.id)}" title="Selecionar .exe manualmente">⚙ .exe</button>` : ''}
          ${hasBiosBtn ? `<button class="btn-ghost compact" data-emu-bios="${escapeHtml(e.id)}" title="${escapeHtml(bios.message)}">📁 BIOS</button>` : ''}
          ${hasOpenBtn ? `<button class="btn-ghost compact ${!hasBiosBtn ? '' : 'emu-btn-full'}" data-emu-open="${escapeHtml(e.id)}" title="Abrir ${escapeHtml(e.name)}">▶ Abrir</button>` : ''}
        </div>
      </div>
    `;
    }).join('');

    grid.querySelectorAll('[data-emu-roms]').forEach((b) => b.addEventListener('click', async () => {
      const res = await invoke('emu:pick-roms', { id: b.dataset.emuRoms });
      if (res && res.ok) {
        if (res.emulators) state.emulators = res.emulators;
        if (res.games) state.games = res.games;
        renderConsolesView();
        renderHome();
        renderLibrary();
        SFX.confirm();
        showToast('Pasta de ROMs salva!', 'Jogos adicionados automaticamente à sua biblioteca.');
      }
    }));
    grid.querySelectorAll('[data-emu-exe]').forEach((b) => b.addEventListener('click', async () => {
      const res = await invoke('emu:pick-exe', { id: b.dataset.emuExe });
      if (res && res.ok) {
        if (res.emulators) state.emulators = res.emulators;
        if (res.games) state.games = res.games;
        renderConsolesView();
        SFX.confirm();
        showToast('Emulador configurado!', 'Pronto para lançar ROMs em tela cheia.');
      }
    }));
    grid.querySelectorAll('[data-emu-bios]').forEach((b) => b.addEventListener('click', async () => {
      const r = await invoke('emu:open-bios', { id: b.dataset.emuBios });
      if (r?.ok) showToast('Pasta de BIOS aberta', 'Coloque seus arquivos de BIOS/Firmware legais nesta pasta e clique em Re-escanear.');
    }));
    grid.querySelectorAll('[data-emu-site]').forEach((b) => b.addEventListener('click', () => {
      invoke('shell:open-url', { url: b.dataset.emuSite });
    }));
    grid.querySelectorAll('[data-emu-install]').forEach((b) => b.addEventListener('click', async () => {
      const emuId = b.dataset.emuInstall;
      const emuObj = (state.emulators || []).find((x) => x.id === emuId);
      const emuName = emuObj?.name || emuId.toUpperCase();
      b.disabled = true;
      b.textContent = '⏳ Verificando...';
      const infoRes = await invoke('emu:release-info', { id: emuId });
      const rel = infoRes?.release;
      if (!rel || !rel.canAutoInstall) {
        b.disabled = false;
        b.textContent = emuObj?.installed ? '⬆ Atualizar' : '⬇ Instalar Oficial';
        showToast(`Instalação de ${emuName}`, rel?.note || 'Download automático indisponível.');
        if (rel?.officialUrl && confirm(`Deseja abrir a página oficial de download do ${emuName}?`))
          invoke('shell:open-url', { url: rel.officialUrl });
        return;
      }

      const szLabel = rel.assetSizeMb > 0 ? ` (~${rel.assetSizeMb} MB)` : '';
      const agreed = confirm(
        `Deseja baixar e instalar o software de terceiros oficial?\n\n` +
        `• Emulador: ${emuName} (${rel.latestTag || 'última versão'})\n` +
        `• Pacote: ${rel.assetName || 'Oficial'}${szLabel}\n` +
        `• Fonte Oficial: ${rel.officialRepo || rel.officialUrl}\n\n` +
        `Ele será instalado de forma limpa dentro de Data\\emulators\\${emuId}\\.`
      );
      if (!agreed) {
        b.disabled = false;
        b.textContent = emuObj?.installed ? '⬆ Atualizar' : '⬇ Instalar Oficial';
        return;
      }

      $('#emu-install-progress')?.classList.remove('hidden');
      if ($('#emu-inst-label')) $('#emu-inst-label').textContent = `Baixando ${emuName}...`;
      if ($('#emu-inst-pct')) $('#emu-inst-pct').textContent = '5%';
      if ($('#emu-inst-fill')) $('#emu-inst-fill').style.width = '5%';
      b.textContent = '⬇ Baixando...';

      const res = await invoke('emu:install', { id: emuId });
      $('#emu-install-progress')?.classList.add('hidden');
      if (res && res.ok) {
        if (res.emulators) state.emulators = res.emulators;
        if (res.games) state.games = res.games;
        renderConsolesView();
        renderHome();
        SFX.confirm();
        showToast(`${emuName} Pronto!`, res.message || 'Emulador instalado com sucesso.');
      } else {
        b.disabled = false;
        b.textContent = emuObj?.installed ? '⬆ Atualizar' : '⬇ Instalar Oficial';
        showToast(`Erro ao instalar ${emuName}`, res?.message || 'Falha no download/extração.');
      }
    }));
    grid.querySelectorAll('[data-emu-open]').forEach((b) => b.addEventListener('click', () => invoke('emu:open', { id: b.dataset.emuOpen })));

    // Render imported ROMs below
    const roms = state.games.filter((g) => g.platform === 'emulator');
    $('#emu-roms-count').textContent = `${roms.length} jogo(s)`;
    const rGrid = $('#emu-roms-grid');
    rGrid.innerHTML = '';
    if (!roms.length) {
      rGrid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Clique em <strong>📂 Pasta ROMs</strong> em qualquer console acima para importar seus jogos clássicos (.iso, .chd, .rvz, .nsp, .z64, etc.).</div>`;
      return;
    }
    roms.forEach((game) => {
      const card = createGameCard(
        game,
        (el) => {
          $$('#emu-roms-grid .game-card.focused').forEach((c) => c.classList.remove('focused'));
          el.classList.add('focused');
          state.selectedGame = game;
        },
        (g) => launchGame(g)
      );
      rGrid.appendChild(card);
    });
  }

  // ── FPS Overlay Actions ──
  async function applyFpsConfig(patch = {}) {
    const next = {
      enabled: patch.enabled !== undefined ? patch.enabled : state.fps.enabled,
      style: patch.style || state.prefs.fpsOverlayStyle || 'lume',
      corner: patch.corner || state.prefs.fpsOverlayCorner || 'tl',
      scale: patch.scale !== undefined ? patch.scale : (Number(state.prefs.fpsOverlayScale) || 1.0),
      opacity: patch.opacity !== undefined ? patch.opacity : (Number(state.prefs.fpsOverlayOpacity) || 0.94)
    };
    const res = await invoke('fps:config', next);
    if (res && res.ok) {
      state.fps = {
        enabled: !!res.enabled,
        style: res.style || next.style,
        corner: res.corner || next.corner,
        scale: res.scale ?? next.scale,
        opacity: res.opacity ?? next.opacity,
        presentMonInstalled: !!res.presentMonInstalled,
        hasEtwPermission: res.hasEtwPermission !== undefined ? !!res.hasEtwPermission : !!state.fps.hasEtwPermission
      };
      state.prefs.fpsOverlayEnabled = state.fps.enabled;
      state.prefs.fpsOverlayStyle = state.fps.style;
      state.prefs.fpsOverlayCorner = state.fps.corner;
      state.prefs.fpsOverlayScale = state.fps.scale;
      state.prefs.fpsOverlayOpacity = state.fps.opacity;
      applyPrefs();
    }
  }

  async function installPresentMon() {
    showToast('Baixando Intel PresentMon 2.6.0...', 'Validando SHA-256 oficial (sem injeção em jogos).');
    const res = await invoke('fps:install-presentmon');
    if (res) {
      state.fps.presentMonInstalled = !!res.presentMonInstalled;
      applyPrefs();
      if (res.ok) SFX.confirm();
      showToast(res.ok ? 'PresentMon pronto!' : 'PresentMon', res.message || '');
    }
  }

  // ── Trophies View ──
  function renderTrophiesView() {
    const t = state.trophies || { games: [] };
    $('#ts-plat').textContent = fmtCompactNum(t.totalPlatinum || 0);
    $('#ts-gold').textContent = fmtCompactNum(t.totalGold || 0);
    $('#ts-silver').textContent = fmtCompactNum(t.totalSilver || 0);
    $('#ts-bronze').textContent = fmtCompactNum(t.totalBronze || 0);
    $('#ts-pct').textContent = `${t.completionPct || 0}%`;
    $('#ts-total').textContent = `${t.totalUnlocked || 0} / ${t.totalAvailable || 0} conquistas`;
    $('#trophies-subtitle').textContent = `Perfil ativo: ${state.activeProfile?.name || 'Jogador'} · Acompanha Steam, Xbox PC, Recomps e conquistas locais.`;

    const listEl = $('#trophies-games-list');
    const games = t.games || [];
    if (!games.length) {
      listEl.innerHTML = `<div class="empty-state">Nenhum troféu sincronizado ainda para <strong>${escapeHtml(state.activeProfile?.name || 'este perfil')}</strong>.<br><br>Conecte sua conta Steam/Xbox/Recomp na aba <strong>Lojas</strong> e clique em <strong>↻ Sincronizar Troféus</strong>.</div>`;
      $('#trophies-detail-panel').innerHTML = `<div class="empty-state">Os detalhes das conquistas de cada jogo aparecerão aqui.</div>`;
      return;
    }

    if (!state.selectedTrophyGameId || !games.some((g) => g.gameId === state.selectedTrophyGameId)) {
      state.selectedTrophyGameId = games[0].gameId;
    }

    listEl.innerHTML = games.map((g) => `
      <div class="trophy-game-row ${g.gameId === state.selectedTrophyGameId ? 'active' : ''}" data-tg-id="${escapeHtml(g.gameId)}">
        <div class="trophy-game-thumb">
          ${g.coverUrl ? `<img src="${escapeHtml(g.coverUrl)}" alt="${escapeHtml(g.gameName)}" />` : ''}
        </div>
        <div class="trophy-game-info">
          <strong>${escapeHtml(g.gameName)} ${g.hasPlatinum ? '🏆' : ''}</strong>
          <small>${escapeHtml(g.platformLabel || g.source)} · ${g.unlocked}/${g.total} conquistas (${g.percent}%)</small>
          <div class="disk-bar"><div class="disk-bar-used" style="width:${g.percent}%"></div></div>
        </div>
      </div>
    `).join('');

    listEl.querySelectorAll('.trophy-game-row').forEach((row) => {
      row.addEventListener('click', () => {
        state.selectedTrophyGameId = row.dataset.tgId;
        SFX.move();
        renderTrophiesView();
      });
    });

    const cur = games.find((g) => g.gameId === state.selectedTrophyGameId) || games[0];
    const detail = $('#trophies-detail-panel');
    const gradeIcon = (gr) => gr === 'platinum' ? '🏆' : gr === 'gold' ? '🥇' : gr === 'silver' ? '🥈' : '🥉';

    detail.innerHTML = `
      <div style="display:flex; justify-content:space-between; align-items:center; margin-bottom:14px; gap:12px;">
        <div>
          <h3 style="margin:0;">${escapeHtml(cur.gameName)}</h3>
          <small style="color:var(--muted);">${cur.unlocked} de ${cur.total} (${cur.percent}%) · 🥇 ${cur.gold} · 🥈 ${cur.silver} · 🥉 ${cur.bronze}</small>
        </div>
        ${cur.hasPlatinum ? '<span class="badge-good">🏆 PLATINA</span>' : ''}
      </div>
      <div class="trophy-detail-list">
        ${(cur.items || []).map((it) => `
          <div class="trophy-item-row ${it.unlocked ? '' : 'locked'}">
            ${it.iconUrl
              ? `<img class="trophy-item-icon" src="${escapeHtml(it.iconUrl)}" alt="" />`
              : `<div class="trophy-item-icon">${gradeIcon(it.grade)}</div>`}
            <div class="trophy-item-text">
              <strong>${gradeIcon(it.grade)} ${escapeHtml(it.title)}</strong>
              <small>${escapeHtml(it.description || (it.unlocked ? 'Conquista desbloqueada' : 'Ainda bloqueada'))}${it.rarityPct ? ` · ${it.rarityPct}% dos jogadores` : ''}</small>
            </div>
            <span class="meta-chip">${it.unlocked ? '✓' : '🔒'}</span>
          </div>
        `).join('')}
      </div>
    `;
  }

  async function syncTrophies() {
    const bar = $('#trophies-progress');
    bar.classList.remove('hidden');
    $('#trophies-progress-label').textContent = 'Buscando conquistas da Steam, Xbox e Recomps...';
    $('#trophies-progress-pct').textContent = '10%';
    $('#trophies-progress-fill').style.width = '10%';

    const res = await invoke('trophies:sync');
    setTimeout(() => bar.classList.add('hidden'), 1400);
    if (res && res.ok && res.trophies) {
      state.trophies = res.trophies;
      renderWelcomeHub();
      renderTrophiesView();
      SFX.confirm();
      showToast('Troféus atualizados!', `${state.trophies.totalUnlocked} conquistas encontradas.`);
    }
  }

  // ── Profiles Modal & Switching ──
  function openProfileModal() {
    renderProfilesModal();
    $('#profile-modal').classList.remove('hidden');
    SFX.drawer();
  }

  function closeProfileModal() {
    $('#profile-modal').classList.add('hidden');
  }

  function renderProfilesModal() {
    const grid = $('#profiles-grid');
    if (!grid) return;
    grid.innerHTML = (state.profiles || []).map((p) => {
      const isAct = p.id === state.activeProfile?.id;
      return `
        <div class="profile-card ${isAct ? 'active' : ''}" data-prof-id="${escapeHtml(p.id)}">
          ${state.profiles.length > 1 ? `<button class="profile-del-btn" data-del-prof="${escapeHtml(p.id)}" title="Remover perfil">✕</button>` : ''}
          <div class="profile-card-avatar" style="background:${escapeHtml(p.avatarColor || '#7c5cff')}">${escapeHtml(p.avatarIcon || '🎮')}</div>
          <strong>${escapeHtml(p.name)}</strong>
          ${isAct ? '<span class="badge-good">ATIVO</span>' : '<span class="meta-chip">Clique para entrar</span>'}
        </div>
      `;
    }).join('');

    grid.querySelectorAll('.profile-card').forEach((card) => {
      card.addEventListener('click', (e) => {
        if (e.target.closest('.profile-del-btn')) return;
        const pid = card.dataset.profId;
        if (pid === state.activeProfile?.id) { closeProfileModal(); return; }
        switchProfile(pid);
      });
    });

    grid.querySelectorAll('[data-del-prof]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        deleteProfile(btn.dataset.delProf);
      });
    });
  }

  function applyProfileBundle(res) {
    if (!res) return;
    if (res.activeProfile) state.activeProfile = res.activeProfile;
    if (res.profiles) state.profiles = res.profiles;
    if (typeof res.askProfileOnStartup === 'boolean') state.askProfileOnStartup = res.askProfileOnStartup;
    if (res.prefs) state.prefs = { ...state.prefs, ...res.prefs };
    if (res.accounts) state.accounts = res.accounts;
    if (res.trophies) state.trophies = res.trophies;
    if (res.storage) state.storage = res.storage;
    if (res.games) state.games = res.games;
    state.dockIndex = 0;
    state.homeZone = 'dock';
    applyPrefs();
    renderHome();
    renderLibrary();
    renderStores();
    renderTrophiesView();
    renderProfilesModal();
  }

  async function createProfile() {
    const name = $('#new-profile-name').value.trim();
    if (!name) {
      showToast('Digite um nome', 'Informe o nome do novo perfil.');
      return;
    }
    const res = await invoke('profile:create', {
      name,
      avatarColor: state.newProfileColor,
      avatarIcon: state.newProfileIcon,
      switchNow: true
    });
    if (res && res.ok) {
      $('#new-profile-name').value = '';
      applyProfileBundle(res);
      SFX.confirm();
      showToast('Perfil criado!', res.message || '');
      closeProfileModal();
    }
  }

  async function switchProfile(id) {
    const res = await invoke('profile:switch', { id });
    if (res && res.ok) {
      applyProfileBundle(res);
      SFX.confirm();
      showToast('Perfil alternado', res.message || '');
      closeProfileModal();
    }
  }

  async function deleteProfile(id) {
    const res = await invoke('profile:delete', { id });
    if (res && res.ok) {
      applyProfileBundle(res);
      SFX.back();
      showToast('Perfil removido', res.message || '');
    } else {
      showToast('Atenção', res?.message || 'Não foi possível remover.');
    }
  }

  function applyConsoleRecompSubTab(sub) {
    const target = sub === 'recomps' ? 'recomps' : 'consoles';
    state.crSubTab = target;
    $$('#cr-subtabs .mm-tab').forEach((b) => b.classList.toggle('active', b.dataset.crTab === target));
    $('#cr-panel-consoles')?.classList.toggle('hidden', target !== 'consoles');
    $('#cr-panel-recomps')?.classList.toggle('hidden', target !== 'recomps');
    if (target === 'consoles') renderConsolesView();
    else loadRecompCatalog(false);
  }

  const SYS_SUBTAB_META = {
    appearance: {
      kicker: '🎨 APARÊNCIA, SKINS, IDIOMA & CAPAS',
      title: 'Aparência, Skins & Idioma',
      sub: 'Escolha entre as 9 skins do console (Lume, PS5, XMB PS3, Orbit, Xbox, Switch...), idioma, tema visual, formato das capas e provedores de arte.'
    },
    performance: {
      kicker: '⚡ DESEMPENHO, FPS OVERLAY & MODO JOGO',
      title: 'Desempenho, FPS & Modo Jogo',
      sub: 'Configure overlay de FPS/Benchmarks, perfil de energia, Modo Jogo reversível, Gerador de Quadros (MFG Super Motion) e Limpeza de RAM/Cache.'
    },
    consoleos: {
      kicker: '🎮 CONSOLE OS, TELA CHEIA & CONTROLE',
      title: 'Preferências de Tela, Boot & Portátil',
      sub: 'Ajuste Big Picture, Modo Portátil, tela cheia automática, abertura estilo BIOS, notificações por cima de jogos e foco total Console OS.'
    },
    cloud: {
      kicker: '☁ SAVES AUTOMÁTICOS & ATUALIZAÇÕES',
      title: 'Backups de Save, Nuvem & Atualizações',
      sub: 'Gerencie backup versionado automático ao fechar jogos, verificação de atualizações do LumeStation, sincronização na nuvem e Crash Doctor.'
    }
  };

  function applySistemaSubTab(sub) {
    const valid = ['appearance', 'performance', 'consoleos', 'cloud', 'hardware'];
    const target = valid.includes(sub) ? sub : 'appearance';
    state.sysSubTab = target;
    $$('#sys-subtabs .mm-tab').forEach((b) => b.classList.toggle('active', b.dataset.sysTab === target));
    $$('#view-sistema [data-sys-panel]').forEach((panel) => {
      const allowed = (panel.dataset.sysPanel || '').split(/\s+/).filter(Boolean);
      panel.classList.toggle('hidden', !allowed.includes(target));
    });
    $$('#view-sistema [data-sys-row]').forEach((row) => {
      row.classList.toggle('hidden', row.dataset.sysRow !== target);
    });
    const meta = SYS_SUBTAB_META[target];
    if (meta) {
      if ($('#sys-app-kicker')) $('#sys-app-kicker').textContent = meta.kicker;
      if ($('#sys-app-title')) $('#sys-app-title').textContent = meta.title;
      if ($('#sys-app-sub')) $('#sys-app-sub').textContent = meta.sub;
    }
  }

  // Actions
  function switchTab(tab) {
    if (tab === 'recomps') {
      state.crSubTab = 'recomps';
      tab = 'consoles';
    }
    if (!TABS.includes(tab)) return;
    const prevIdx = TABS.indexOf(state.activeTab);
    const nextIdx = TABS.indexOf(tab);
    const slideClass = nextIdx >= prevIdx ? 'anim-slide-right' : 'anim-slide-left';

    state.activeTab = tab;
    state.padFocusIdx = -1;
    clearPadFocus();
    SFX.move();
    if (tab !== 'inicio') stopXmbEffects();
    syncCustomHomeChrome();
    $$('#nav-tabs .pnav-item').forEach((t) => t.classList.toggle('active', t.dataset.tab === tab));
    $$('#lume-rail .lume-rail-btn[data-rail-tab]').forEach((b) => b.classList.toggle('active', b.dataset.railTab === tab));
    $('#subnav-bar')?.classList.toggle('hidden', tab !== 'inicio');
    $$('.view').forEach((v) => {
      const isTarget = v.id === `view-${tab}`;
      v.classList.remove('anim-slide-right', 'anim-slide-left');
      v.classList.toggle('active', isTarget);
      if (isTarget && prevIdx !== nextIdx) {
        void v.offsetWidth;
        v.classList.add(slideClass);
      }
    });
    if (tab === 'inicio') renderHome();
    if (tab === 'biblioteca') renderLibrary();
    if (tab === 'consoles') applyConsoleRecompSubTab(state.crSubTab || 'consoles');
    if (tab === 'trofeus') renderTrophiesView();
    if (tab === 'lojas') {
      renderStores();
      applyStoresSubTab(state.storesTab || 'deals');
    }
    if (tab === 'multimidia') {
      renderMultimediaView();
      loadMultimediaOverview(true);
    }
    if (tab === 'transmitir') {
      applyTxSubTab(txState.subTab || 'live');
      loadTransmitirView();
    }
    if (tab === 'sistema') applySistemaSubTab(state.sysSubTab || 'appearance');
  }

  function renderFeaturedWidget() {
    const primaryRecentId = getPrimaryRecentGame()?.id;
    let pick = state.featuredPick;
    if (!pick && state.games.length) {
      // Instant random fallback with HD artwork while high-reputation rating verification finishes
      if (!state._sessionRandomFeatId) {
        const pool = state.games.filter((g) => g.id !== primaryRecentId && (g.heroUrl || g.headerUrl || g.coverUrl) && (g.installed || (g.playtimeMinutes || 0) > 0));
        const fallback = pool.length ? pool : state.games.filter((g) => g.id !== primaryRecentId && (g.heroUrl || g.headerUrl || g.coverUrl));
        const src = fallback.length ? fallback : state.games;
        const chosen = src[Math.floor(Math.random() * src.length)];
        if (chosen) state._sessionRandomFeatId = chosen.id;
      }
      const g = state.games.find((x) => x.id === state._sessionRandomFeatId) || state.games[0];
      if (g) {
        pick = {
          gameId: g.id,
          name: g.name,
          platformLabel: g.platformLabel,
          badge: `⭐ Destaque bem avaliado · ${g.platformLabel}`,
          artUrl: g.heroUrl || g.headerUrl || g.coverUrl || ''
        };
      }
    }
    if (!pick) return;
    $('#w-feat-sub').textContent = pick.badge || `⭐ Destaque · ${pick.platformLabel}`;
    $('#w-feat-title').textContent = pick.name;
    $('#w-feat-bg').style.backgroundImage = pick.artUrl ? `url("${pick.artUrl}")` : 'none';
    const wEl = $('#widget-featured');
    if (wEl) {
      wEl.onclick = () => {
        const target = state.games.find((x) => x.id === pick.gameId);
        if (target) openDetails(target);
        else switchTab('biblioteca');
      };
    }
  }

  // ── Orbit Stores Hub & Live PC Game Deals (11:57+ / 16:00+) ──
  const ORBIT_SHOP_STORES = [
    { id: 'instantgaming', name: 'Instant Gaming (R$)', rgb: '255, 84, 0', desc: 'Grandes descontos em jogos PC Steam, Epic, Rockstar e EA em Reais', cta: '🔥 Abrir Instant Gaming no App' },
    { id: 'ggdeals', name: 'GG.deals Brasil (R$)', rgb: '101, 232, 23', desc: 'Melhores promoções PC, histórico de menor preço e comparação em Reais', cta: '🏆 Abrir GG.deals no App' },
    { id: 'steam', name: 'Steam Store', rgb: '56, 189, 248', desc: 'Promoções, lançamentos e sua lista de desejos Steam em R$', cta: '🛒 Abrir Steam no App' },
    { id: 'epic', name: 'Epic Games Store', rgb: '148, 163, 184', desc: 'Jogos grátis semanais, exclusivos e ofertas Epic', cta: '🎁 Abrir Epic no App' },
    { id: 'gog', name: 'GOG Store (DRM-Free)', rgb: '168, 85, 247', desc: 'Clássicos e lançamentos sem DRM direto no app', cta: '🛒 Abrir GOG no App' },
    { id: 'xbox', name: 'XBOX', rgb: '34, 197, 94', desc: 'Biblioteca XBOX e ofertas Microsoft Store', cta: '🛒 Abrir XBOX no App' },
    { id: 'prime', name: 'Prime Gaming / Luna', rgb: '99, 102, 241', desc: 'Resgate jogos grátis mensais incluídos no Prime', cta: '🎁 Abrir Prime no App' },
    { id: 'ea', name: 'EA Store', rgb: '244, 63, 94', desc: 'EA Sports, Battlefield, Star Wars e EA Play', cta: '🛒 Abrir EA no App' },
    { id: 'nuuvem', name: 'Nuuvem Brasil', rgb: '245, 158, 11', desc: 'Chaves Steam/PC em Reais com Pix e descontos BR', cta: '🛒 Abrir Nuuvem no App' }
  ];

  function renderOrbitShopButtons() {
    const grid = $('#orbit-shop-grid');
    if (!grid) return;
    grid.innerHTML = ORBIT_SHOP_STORES.map((s) => `
      <button class="orbit-shop-btn" style="--sh-rgb:${s.rgb};" data-orb-shop-open="${s.id}">
        <strong>${escapeHtml(s.name)}</strong>
        <small>${escapeHtml(s.desc)}</small>
        <span class="orbit-shop-cta">${s.cta}</span>
      </button>
    `).join('');
    grid.querySelectorAll('[data-orb-shop-open]').forEach((b) => b.addEventListener('click', () => {
      SFX.confirm();
      invoke('store:open-browser', { store: b.dataset.orbShopOpen });
      showToast('Loja Integrada 🛒', `Abrindo ${b.dataset.orbShopOpen.toUpperCase()} dentro do LumeStation...`);
    }));
  }

  function applyStoresSubTab(tab) {
    state.storesTab = tab;
    $$('#stores-subtabs .pill').forEach((p) => p.classList.toggle('active', p.dataset.storesTab === tab));
    $('#stores-deals-panel')?.classList.toggle('hidden', tab !== 'deals');
    $('#stores-ggdeals-panel')?.classList.toggle('hidden', tab !== 'ggdeals');
    $('#stores-shop-panel')?.classList.toggle('hidden', tab !== 'shop');
    $('#stores-accounts-panel')?.classList.toggle('hidden', tab !== 'accounts');
    if (tab === 'deals' && !state.dealsLoaded) loadStoreDeals();
    if (tab === 'ggdeals' && !state.brDealsLoaded) loadBrazilFeaturedDeals();
    if (tab === 'shop') renderOrbitShopButtons();
  }

  function renderDealCardsInto(grid, items, attrName) {
    grid.innerHTML = items.map((d, i) => `
      <div class="deal-card" ${attrName}="${i}">
        <div class="deal-thumb">
          ${d.thumbUrl
            ? `<img src="${escapeHtml(d.thumbUrl)}" alt="${escapeHtml(d.title)}" loading="lazy" onerror="this.style.display='none';this.nextElementSibling.classList.remove('hidden');" /><div class="hidden" style="width:100%;height:100%;display:flex;align-items:center;justify-content:center;padding:14px;text-align:center;font-weight:800;font-size:0.95rem;background:linear-gradient(135deg,rgba(101,232,23,0.22),#0d1216);">${escapeHtml(d.title)}</div>`
            : `<div style="width:100%;height:100%;display:flex;align-items:center;justify-content:center;padding:14px;text-align:center;font-weight:800;font-size:0.95rem;background:linear-gradient(135deg,rgba(101,232,23,0.22),#0d1216);">${escapeHtml(d.title)}</div>`}
          ${d.savingsPct > 0 ? `<span class="deal-discount-badge">-${d.savingsPct}%</span>` : ''}
          <span class="deal-store-tag">${escapeHtml(d.storeName)}</span>
        </div>
        <div class="deal-body">
          <div class="deal-title">${escapeHtml(d.title)}</div>
          <div class="deal-price-row">
            <div>
              ${d.normalPrice && d.normalPrice !== d.salePrice ? `<span class="deal-price-old">${escapeHtml(d.normalPrice)}</span>` : ''}
              <span class="deal-price-now">${escapeHtml(d.salePrice)}</span>
            </div>
            <span class="meta-chip" style="font-size:0.7rem;">Ver lojas →</span>
          </div>
        </div>
      </div>
    `).join('');
  }

  async function loadBrazilFeaturedDeals(force = false) {
    const grid = $('#ggdeals-br-grid');
    if (!grid) return;
    if (force) state.brDealsLoaded = false;
    grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Carregando melhores promoções oficiais no Brasil (R$)...</div>`;
    const res = await invoke('store:deals-br');
    if (!res || !res.ok || !(res.items || []).length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">${escapeHtml(res?.error || 'Não foi possível carregar os destaques BR agora. Use o botão "🏆 Abrir GG.deals Brasil no App" acima!')}</div>`;
      return;
    }
    state.brDealsLoaded = true;
    state.brDealsItems = res.items;
    if ($('#ggdeals-br-sub') && res.rateBrl) {
      $('#ggdeals-br-sub').innerHTML = `Preços oficiais da Steam Brasil em <strong>Reais (R$)</strong> · Cotação USD→BRL ao vivo: <strong>R$ ${String(res.rateBrl).replace('.', ',')}</strong> · Clique no botão ao lado para abrir o <strong>GG.deals Brasil</strong> completo no app.`;
    }
    renderDealCardsInto(grid, res.items, 'data-br-deal-idx');
    grid.querySelectorAll('[data-br-deal-idx]').forEach((card) => card.addEventListener('click', () => {
      openDealModal(state.brDealsItems[Number(card.dataset.brDealIdx)]);
    }));
  }

  async function loadStoreDeals() {
    const grid = $('#deals-grid');
    if (!grid) return;
    grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Buscando ofertas ao vivo em Reais (R$)...</div>`;
    const res = await invoke('store:deals', {
      search: state.dealsSearch,
      store: state.dealsStore,
      sort: state.dealsSort,
      page: 0
    });
    if (!res || !res.ok || !(res.items || []).length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">${escapeHtml(res?.error || 'Nenhuma promoção encontrada para este filtro.')}</div>`;
      return;
    }
    state.dealsLoaded = true;
    state.dealsItems = res.items;
    renderDealCardsInto(grid, res.items, 'data-deal-idx');
    grid.querySelectorAll('[data-deal-idx]').forEach((card) => card.addEventListener('click', () => {
      openDealModal(state.dealsItems[Number(card.dataset.dealIdx)]);
    }));
  }

  async function openDealModal(deal) {
    if (!deal) return;
    $('#deal-modal-title').textContent = deal.title;
    $('#deal-modal-sub').textContent = `Comparando lojas para ${deal.title} — compra direta dentro do LumeStation.`;
    $('#deal-modal-img').src = deal.thumbUrl || '';
    $('#deal-modal-best').textContent = deal.salePrice || '--';
    state.currentDealBestUrl = deal.buyUrl || '';
    state.currentDealBestTab = deal.storeTab || 'steam';

    const list = $('#deal-offers-list');
    $('#deal-modal')?.classList.remove('hidden');
    SFX.drawer();

    let offers = [];
    if (deal.storeId === 'ig') {
      offers = [{
        storeName: 'Instant Gaming (R$)',
        storeTab: 'instantgaming',
        price: deal.salePrice,
        retailPrice: deal.normalPrice,
        savingsPct: deal.savingsPct,
        buyUrl: deal.buyUrl
      }];
    } else {
      list.innerHTML = `<div class="empty-state">Comparando preços em Instant Gaming, Steam, GOG, Epic, Humble, Fanatical...</div>`;
      const res = await invoke('store:deal-detail', { gameId: deal.gameId, steamAppId: deal.steamAppId || '' });
      offers = (res && res.ok && res.offers?.length)
        ? res.offers
        : [{ storeName: deal.storeName, storeTab: deal.storeTab, price: deal.salePrice, retailPrice: deal.normalPrice, savingsPct: deal.savingsPct, buyUrl: deal.buyUrl }];
      if (res?.bestPrice) $('#deal-modal-best').textContent = res.bestPrice;
    }

    if (offers[0]) {
      state.currentDealBestUrl = offers[0].buyUrl;
      state.currentDealBestTab = offers[0].storeTab || 'steam';
    }

    list.innerHTML = offers.slice(0, 12).map((o, i) => `
      <div class="deal-offer-row">
        <div>
          <strong>${escapeHtml(o.storeName)}</strong>
          <div style="font-size:0.76rem;color:var(--muted);">${o.savingsPct > 0 ? `Desconto de ${o.savingsPct}% (normal: ${escapeHtml(o.retailPrice)})` : 'Preço oficial da loja'}</div>
        </div>
        <div style="display:flex;align-items:center;gap:12px;">
          ${o.savingsPct > 0 ? `<span class="orbit-installed-pill">-${o.savingsPct}%</span>` : ''}
          <strong style="font-size:1.05rem;color:#76ff26;">${escapeHtml(o.price)}</strong>
          <button class="btn-primary compact" data-buy-offer="${i}">🛒 Comprar</button>
        </div>
      </div>
    `).join('');

    list.querySelectorAll('[data-buy-offer]').forEach((b) => b.addEventListener('click', () => {
      const off = offers[Number(b.dataset.buyOffer)];
      $('#deal-modal')?.classList.add('hidden');
      SFX.confirm();
      invoke('store:open-browser', { store: off.storeTab || 'steam', url: off.buyUrl });
      showToast('Abrindo Loja no App 🛒', `${deal.title} em ${off.storeName}`);
    }));
  }

  function clearPadFocus() {
    $$('.pad-focus').forEach((el) => el.classList.remove('pad-focus'));
  }

  const SPATIAL_SELECTOR = [
    '.orbit-store-pill', '.search-input', '.game-card', '.deal-card',
    '.lm-cta-white', '.lm-poster-card', '.lm-wide-card', '.lm-quick-card', '.lm-pill-btn',
    '.stream-card button', '.recomp-card button', '.store-card button',
    '.console-card button', '.orbit-shop-btn', '.orbit-sys-card button',
    '.trophy-game-row', '.quick-tile', '.central-power button', '.toggle-btn',
    '.la-track-row', '.mm-card', '.mm-hero-card button', '.mm-tab',
    '.iptv-cat-btn', '.iptv-card', '.mm-service-card button', '.mm-audio-card button',
    '.tx-tab', '.pill', '.btn-primary', '.btn-ghost', '.seg-group button', '.tx-card button'
  ].join(', ');

  const HEADER_SPATIAL_SELECTOR = '.pnav-item, .gamemode-hdr-btn, .bp-hdr-btn, .util-icon-btn, .profile-chip';

  function getVisibleFocusables(containerSel) {
    const root = document.querySelector(containerSel);
    if (!root) return [];
    const selector = containerSel === '.console-header' ? HEADER_SPATIAL_SELECTOR : SPATIAL_SELECTOR;
    return Array.from(root.querySelectorAll(selector)).filter((el) => {
      if (el.disabled || el.classList.contains('hidden')) return false;
      if (el.closest('.hidden')) return false;
      const r = el.getBoundingClientRect();
      return r.width > 4 && r.height > 4;
    });
  }

  /**
   * True Row-Aware 2D Geometric Spatial Navigation Engine (D-pad / Left Stick / Arrow keys)
   * Moves focus cleanly Up / Down / Left / Right across every toolbar, chip bar, search box,
   * card grid, and climbs seamlessly up to the top console header bar when pressing Up from the top row.
   */
  function spatialNavigate(containerSel, dir) {
    const headerFocused = document.querySelector('.console-header .pad-focus');
    const inHeader = !!headerFocused && containerSel !== '.console-drawer' && !containerSel.includes('modal') && !containerSel.includes('central');

    // If focus is currently in the top console header bar
    if (inHeader) {
      if (dir === 'down') {
        const viewItems = getVisibleFocusables(containerSel);
        if (viewItems.length) {
          const hr = headerFocused.getBoundingClientRect();
          const hx = hr.left + hr.width / 2;
          // Pick closest element on the topmost visual row of the view
          const minTop = Math.min(...viewItems.map((el) => el.getBoundingClientRect().top));
          const topRow = viewItems.filter((el) => el.getBoundingClientRect().top <= minTop + 48);
          let best = topRow[0];
          let bestDx = Infinity;
          for (const el of topRow) {
            const r = el.getBoundingClientRect();
            const dx = Math.abs((r.left + r.width / 2) - hx);
            if (dx < bestDx) { bestDx = dx; best = el; }
          }
          if (best) {
            clearPadFocus();
            state.padFocusIdx = viewItems.indexOf(best);
            best.classList.add('pad-focus');
            best.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' });
            SFX.move();
            return true;
          }
        }
      }
      if (dir === 'left' || dir === 'right') {
        const hdrItems = getVisibleFocusables('.console-header');
        const idx = hdrItems.indexOf(headerFocused);
        if (idx >= 0 && hdrItems.length) {
          const next = hdrItems[(idx + (dir === 'right' ? 1 : -1) + hdrItems.length) % hdrItems.length];
          clearPadFocus();
          next.classList.add('pad-focus');
          SFX.move();
          return true;
        }
      }
      return true;
    }

    const items = getVisibleFocusables(containerSel);
    if (!items.length) return false;

    const current = document.querySelector(`${containerSel} .pad-focus`) || items[state.padFocusIdx];
    if (!current || !items.includes(current)) {
      clearPadFocus();
      state.padFocusIdx = 0;
      items[0].classList.add('pad-focus');
      items[0].scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' });
      SFX.move();
      return true;
    }

    const cr = current.getBoundingClientRect();
    const cx = cr.left + cr.width / 2;
    const cy = cr.top + cr.height / 2;

    const pickBest = (candidates, primaryWeight, secondaryWeight) => {
      let best = null;
      let bestScore = Infinity;
      for (const el of candidates) {
        if (el === current) continue;
        const r = el.getBoundingClientRect();
        const ex = r.left + r.width / 2;
        const ey = r.top + r.height / 2;
        const dx = ex - cx;
        const dy = ey - cy;

        let primary = 0;
        let secondary = 0;
        if (dir === 'right') { if (dx <= 4) continue; primary = dx; secondary = Math.abs(dy); }
        else if (dir === 'left') { if (dx >= -4) continue; primary = -dx; secondary = Math.abs(dy); }
        else if (dir === 'down') { if (dy <= 4) continue; primary = dy; secondary = Math.abs(dx); }
        else if (dir === 'up') { if (dy >= -4) continue; primary = -dy; secondary = Math.abs(dx); }
        else continue;

        const score = primary * primaryWeight + secondary * secondaryWeight;
        if (score < bestScore) {
          bestScore = score;
          best = el;
        }
      }
      return best;
    };

    let best = null;
    if (dir === 'up') {
      // Strictly above the current element's top edge -> climb row by row cleanly (e.g. Cards -> Orange Pills -> Search -> Green Quick Actions -> Green Store Chips)
      const strictlyAbove = items.filter((el) => el !== current && el.getBoundingClientRect().bottom <= cr.top + 8);
      if (strictlyAbove.length) {
        best = pickBest(strictlyAbove, 2.6, 0.45);
      } else {
        best = pickBest(items, 2.2, 0.8);
      }
      // If already on the very top row of a main view, climb cleanly into the Console Header bar!
      if (!best && containerSel.startsWith('#view-')) {
        const hdrItems = getVisibleFocusables('.console-header');
        if (hdrItems.length) {
          let bestHdr = hdrItems[0];
          let bestDx = Infinity;
          for (const el of hdrItems) {
            const r = el.getBoundingClientRect();
            const dx = Math.abs((r.left + r.width / 2) - cx);
            if (dx < bestDx) { bestDx = dx; bestHdr = el; }
          }
          clearPadFocus();
          bestHdr.classList.add('pad-focus');
          SFX.move();
          return true;
        }
      }
    } else if (dir === 'down') {
      const strictlyBelow = items.filter((el) => el !== current && el.getBoundingClientRect().top >= cr.bottom - 8);
      if (strictlyBelow.length) {
        best = pickBest(strictlyBelow, 2.6, 0.45);
      } else {
        best = pickBest(items, 2.2, 0.8);
      }
    } else {
      // Horizontal: strongly prefer items on the same visual row first!
      const sameRow = items.filter((el) => {
        if (el === current) return false;
        const r = el.getBoundingClientRect();
        const ey = r.top + r.height / 2;
        return Math.abs(ey - cy) <= Math.max(cr.height, r.height) * 0.78;
      });
      best = pickBest(sameRow, 1.0, 2.5) || pickBest(items, 1.0, 2.5);
    }

    // Wrap cleanly when reaching end of a 1D row/list
    if (!best && (dir === 'right' || dir === 'down')) {
      const idx = items.indexOf(current);
      best = items[(idx + 1) % items.length];
    } else if (!best && (dir === 'left' || dir === 'up')) {
      const idx = items.indexOf(current);
      best = items[(idx - 1 + items.length) % items.length];
    }

    if (best) {
      clearPadFocus();
      state.padFocusIdx = items.indexOf(best);
      best.classList.add('pad-focus');
      best.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' });
      SFX.move();
      return true;
    }
    return false;
  }

  function movePadFocusIn(containerSel, deltaOrDir) {
    if (typeof deltaOrDir === 'string') return spatialNavigate(containerSel, deltaOrDir);
    return spatialNavigate(containerSel, deltaOrDir > 0 ? 'right' : 'left');
  }

  function activatePadFocus() {
    const cur = $('.pad-focus');
    if (!cur) return false;
    SFX.confirm();
    if (cur.tagName === 'INPUT' || cur.tagName === 'TEXTAREA') {
      cur.focus();
      if (typeof cur.select === 'function') cur.select();
    } else {
      cur.click();
    }
    return true;
  }

  function toggleCentral(force) {
    state.centralOpen = typeof force === 'boolean' ? force : !state.centralOpen;
    $('#central-backdrop').classList.toggle('hidden', !state.centralOpen);
    SFX.drawer();
  }

  function hideBios() {
    if (!state.biosOpen) return;
    state.biosOpen = false;
    $('#bios-splash').classList.add('hidden');
  }

  function showBios() {
    state.biosOpen = true;
    const fill = $('.bios-bar-fill');
    fill.style.animation = 'none';
    void fill.offsetWidth;
    fill.style.animation = '';
    $('#bios-splash').classList.remove('hidden');
    setTimeout(hideBios, 2400);
  }

  async function launchGame(game) {
    if (!game) return;
    SFX.confirm();
    if (game.installed === false) {
      showToast('Instalando jogo...', game.name);
      const res = await invoke('game:install', { id: game.id });
      showToast(res?.ok ? 'Instalador acionado' : 'Instalação', res?.message || '');
      return;
    }
    showToast('Iniciando jogo', game.name);
    // Show Orbit cinematic launch splash smoothly
    const splash = $('#orbit-launch-overlay');
    if (splash) {
      const art = game.heroUrl || game.headerUrl || game.coverUrl || '';
      $('#orbit-launch-bg').style.backgroundImage = art ? `url("${art}")` : 'none';
      $('#orbit-launch-img').src = game.coverUrl || art || './lume-icon.svg';
      $('#orbit-launch-title').textContent = game.name;
      $('#orbit-launch-pill').textContent = `🚀 Iniciando em ${game.platformLabel || 'LumeStation'}...`;
      splash.classList.remove('hidden');
      setTimeout(() => splash.classList.add('hidden'), 1750);
    }
    const res = await invoke('game:launch', { id: game.id });
    if (res && res.ok) {
      if (res.prefs) state.prefs = res.prefs;
      renderHome();
    } else {
      showToast('Não foi possível abrir', res?.message || 'Verifique a instalação do jogo.');
    }
  }

  async function toggleFavorite(game) {
    if (!game) return;
    const list = state.prefs.favorites || (state.prefs.favorites = []);
    const idx = list.indexOf(game.id);
    if (idx >= 0) {
      list.splice(idx, 1);
      showToast('Removido dos favoritos', game.name);
    } else {
      list.unshift(game.id);
      showToast('Adicionado aos favoritos', game.name);
    }
    SFX.confirm();
    await savePrefs();
    renderHome();
    if (state.activeTab === 'biblioteca') renderLibrary();
  }

  async function addCustomGame() {
    const res = await invoke('game:add-custom');
    if (res && res.ok && res.games) {
      state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      SFX.confirm();
      showToast('Jogo adicionado!', res.added?.name || 'Disponível na sua biblioteca.');
    }
  }

  async function removeCustomGame(game) {
    if (!game || !game.isCustom) return;
    const res = await invoke('game:remove-custom', { id: game.id });
    if (res && res.ok && res.games) {
      state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      SFX.back();
      showToast('Jogo removido', game.name);
    }
  }

  async function refreshLibrary() {
    showToast('Atualizando biblioteca', 'Buscando jogos instalados...');
    const res = await invoke('library:refresh');
    if (res && res.ok && res.games) {
      state.games = res.games;
      renderHome();
      renderLibrary();
      renderStores();
      SFX.confirm();
      showToast('Biblioteca atualizada', `${state.games.length} jogos encontrados.`);
    }
  }

  async function toggleFullscreen() {
    const res = await invoke('window:fullscreen', { enabled: !state.fullscreen });
    if (res && res.ok) {
      state.fullscreen = !!res.fullscreen;
      state.prefs.fullscreen = state.fullscreen;
      applyPrefs();
    }
  }

  // Unified Console Navigation (Keyboard + Native XInput) — True 2D Spatial + Big Picture Skin Switcher
  function handleNavAction(action) {
    hideCursorInBigPicture();

    // Quick Resume Wake Overlay takes priority so pressing A / Start on the reconnected gamepad unpauses cleanly!
    if (typeof qrWakeState !== 'undefined' && qrWakeState.open) {
      if (action === 'confirm' || action === 'menu') {
        confirmQuickResumeWake();
      } else if (action === 'x') {
        $('#btn-qr-wake-rescan')?.click();
      }
      return;
    }

    // 5-Second Dual-Choice Boot Chooser takes highest priority (works 100% with Gamepad!)
    if (typeof bootChooserState !== 'undefined' && bootChooserState.open) {
      if (action === 'left' || action === 'up') { setBootChooserChoice('lume'); SFX.move(); }
      else if (action === 'right' || action === 'down') { setBootChooserChoice('windows'); SFX.move(); }
      else if (action === 'confirm') { confirmBootChooserChoice(); }
      else if (action === 'cancel') { closeBootChooser(true); }
      return;
    }

    // Power Menu Modal gamepad navigation
    if (!$('#power-menu-modal')?.classList.contains('hidden')) {
      if (action === 'cancel') { closePowerMenu(); SFX.back(); }
      else if (action === 'up' || action === 'down' || action === 'left' || action === 'right') {
        spatialNavigate('#power-menu-modal', action);
      } else if (action === 'confirm') {
        activatePadFocus();
      }
      return;
    }

    if (state.biosOpen) {
      hideBios();
      return;
    }

    // Real-Time Gamepad Skin Switcher takes top priority
    if (bpState.skinSwitcherOpen) {
      if (action === 'left' || action === 'up') moveSkinSwitcher(-1);
      else if (action === 'right' || action === 'down') moveSkinSwitcher(1);
      else if (action === 'confirm') closeSkinSwitcher(true);
      else if (action === 'cancel' || action === 'back') closeSkinSwitcher(false);
      return;
    }

    // Back/Select button opens the Real-Time Skin Switcher from anywhere!
    if (action === 'back') {
      if (state.centralOpen) toggleCentral(false);
      openSkinSwitcher();
      return;
    }

    if (action === 'menu') {
      toggleCentral();
      return;
    }

    if (state.centralOpen) {
      if (action === 'cancel') {
        toggleCentral(false);
        clearPadFocus();
        SFX.back();
      } else if (action === 'up' || action === 'down' || action === 'left' || action === 'right') {
        spatialNavigate('.central-drawer', action);
      } else if (action === 'confirm') {
        activatePadFocus();
      }
      return;
    }

    if (action === 'lb') {
      const idx = (TABS.indexOf(state.activeTab) - 1 + TABS.length) % TABS.length;
      SFX.tab();
      switchTab(TABS[idx]);
      return;
    }
    if (action === 'rb') {
      const idx = (TABS.indexOf(state.activeTab) + 1) % TABS.length;
      SFX.tab();
      switchTab(TABS[idx]);
      return;
    }

    if (state.inspect3DGame) {
      if (action === 'cancel') { closeShelf3DInspect(); SFX.back(); }
      else if (action === 'x') toggleShelf3DOpen();
      else if (action === 'y') toggleShelf3DFlip();
      else if (action === 'confirm') launchWithDiscAnim(state.inspect3DGame);
      return;
    }

    if (state.detailsGame && !$('#details-modal')?.classList.contains('hidden')) {
      if (action === 'cancel' || action === 'x') { closeDetailsModal(); SFX.back(); }
      else if (action === 'confirm') launchGame(state.detailsGame);
      else if (action === 'y') { toggleFavorite(state.detailsGame); openDetailsModal(state.detailsGame); }
      return;
    }

    if (!$('#tagger-modal')?.classList.contains('hidden')) {
      if (action === 'cancel') { closeTaggerModal(); SFX.back(); }
      return;
    }

    if (!$('#lyrics-modal')?.classList.contains('hidden')) {
      if (action === 'cancel') { closeLyricsModal(); SFX.back(); }
      return;
    }

    if (!$('#shot-lightbox')?.classList.contains('hidden')) {
      if (action === 'cancel') { closeShotLightbox(); SFX.back(); }
      return;
    }

    if (!$('#onboarding-modal')?.classList.contains('hidden')) {
      flashOnboardingPadKey(action);
      if (obState.step === 2) return;
      if (action === 'cancel') { closeOnboardingWizard(true); SFX.back(); }
      else if (action === 'left' || action === 'right' || action === 'up' || action === 'down') spatialNavigate('#onboarding-modal', action);
      else if (action === 'confirm') activatePadFocus();
      return;
    }

    if (!$('#help-modal')?.classList.contains('hidden')) {
      if (action === 'cancel') { closeHelpModal(); SFX.back(); }
      else if (action === 'up' || action === 'down') spatialNavigate('#help-modal', action);
      else if (action === 'confirm') activatePadFocus();
      return;
    }

    if (state.activeTab === 'inicio') {
      if (isCustomHomeSkinActive()) {
        if (state.prefs.skin === 'xmb') {
          const cats = getXmbCategories();
          const activeCat = cats[state.xmbCatIndex] || cats[0];
          const count = activeCat?.isSystem ? 5 : (activeCat?.games?.length || 0);
          if (action === 'left') { state.xmbCatIndex = (state.xmbCatIndex - 1 + cats.length) % cats.length; state.xmbGameIndex = 0; SFX.move(); renderXmbSkin(); }
          else if (action === 'right') { state.xmbCatIndex = (state.xmbCatIndex + 1) % cats.length; state.xmbGameIndex = 0; SFX.move(); renderXmbSkin(); }
          else if (action === 'up' && count > 0) { state.xmbGameIndex = Math.max(0, state.xmbGameIndex - 1); SFX.move(); renderXmbSkin(); }
          else if (action === 'down' && count > 0) { state.xmbGameIndex = Math.min(count - 1, state.xmbGameIndex + 1); SFX.move(); renderXmbSkin(); }
          else if (action === 'confirm') {
            if (activeCat?.isSystem) {
              const row = document.querySelector(`[data-xmb-sys="${state.xmbGameIndex}"]`);
              row?.click();
            } else if (state.selectedGame) {
              launchGame(state.selectedGame);
            }
          }
          else if (action === 'x' && state.selectedGame && !activeCat?.isSystem) openDetailsModal(state.selectedGame);
          else if (action === 'y') openSkinSwitcher();
          else if (action === 'cancel') toggleCentral(true);
          return;
        }
        if (state.prefs.skin === 'lume') {
          if (action === 'left' || action === 'right' || action === 'up' || action === 'down') {
            spatialNavigate('#skin-stage', action);
            const pf = $('#skin-stage .pad-focus[data-lm-game]');
            if (pf) {
              const g = state.games.find((x) => x.id === pf.dataset.lmGame);
              if (g) state.selectedGame = g;
            }
          } else if (action === 'confirm') {
            if ($('#skin-stage .pad-focus')) activatePadFocus();
            else if (state.selectedGame) launchGame(state.selectedGame);
          } else if (action === 'x' && state.selectedGame) {
            openDetailsModal(state.selectedGame);
          } else if (action === 'y') {
            openSkinSwitcher();
          } else if (action === 'cancel') {
            if ($('#skin-stage .pad-focus')) { clearPadFocus(); SFX.back(); }
            else toggleCentral(true);
          }
          return;
        }
        const filter = state.prefs.skin === 'sidebar' ? state.sidebarFilter : (state.prefs.skin === 'shelf3d' ? state.shelfFilter : 'all');
        const games = state.prefs.skin === 'orbit' ? getOrbitFilteredGames() : getSkinOrderedGames(filter);
        if (action === 'left') {
          state.skinIndex = state.prefs.skin === 'shelf3d' && games.length
            ? (state.skinIndex - 1 + games.length) % games.length
            : Math.max(0, state.skinIndex - 1);
          SFX.move();
          renderCustomSkinHome();
        }
        else if (action === 'right') {
          state.skinIndex = state.prefs.skin === 'shelf3d' && games.length
            ? (state.skinIndex + 1) % games.length
            : Math.min(Math.max(0, games.length - 1), state.skinIndex + 1);
          SFX.move();
          renderCustomSkinHome();
        }
        else if (action === 'up' || action === 'down') {
          if (state.prefs.skin === 'sidebar') {
            state.skinIndex = action === 'up' ? Math.max(0, state.skinIndex - 1) : Math.min(Math.max(0, games.length - 1), state.skinIndex + 1);
            SFX.move();
            renderCustomSkinHome();
          } else {
            spatialNavigate('#skin-stage', action);
          }
        }
        else if (action === 'confirm') {
          if ($('#skin-stage .pad-focus')) activatePadFocus();
          else if (state.selectedGame) launchGame(state.selectedGame);
        }
        else if (action === 'x' && state.selectedGame) openDetailsModal(state.selectedGame);
        else if (action === 'y') {
          if (state.prefs.bigPicture) openSkinSwitcher();
          else { switchTab('biblioteca'); setTimeout(() => $('#search-input')?.focus(), 50); }
        }
        else if (action === 'cancel') {
          if ($('#skin-stage .pad-focus')) { clearPadFocus(); SFX.back(); }
          else toggleCentral(true);
        }
        return;
      }
      if (state.homeZone === 'dock') {
        if (action === 'left') setDockFocus(state.dockIndex - 1);
        else if (action === 'right') setDockFocus(state.dockIndex + 1);
        else if (action === 'down' && state.rows.length) setHomeFocus(0, 0);
        else if (action === 'confirm' && state.dockIndex > 0 && state.selectedGame) launchGame(state.selectedGame);
        else if (action === 'x' && state.dockIndex > 0 && state.selectedGame) openDetailsModal(state.selectedGame);
        else if (action === 'y') {
          if (state.prefs.bigPicture) openSkinSwitcher();
          else if (state.dockIndex > 0 && state.selectedGame) toggleFavorite(state.selectedGame);
        }
        else if (action === 'cancel') toggleCentral(true);
      } else {
        if (action === 'left') setHomeFocus(state.rowIndex, state.colIndex - 1);
        else if (action === 'right') setHomeFocus(state.rowIndex, state.colIndex + 1);
        else if (action === 'up') {
          if (state.rowIndex === 0) setDockFocus(state.dockIndex);
          else setHomeFocus(state.rowIndex - 1, state.colIndex);
        }
        else if (action === 'down') setHomeFocus(state.rowIndex + 1, state.colIndex);
        else if (action === 'confirm' && state.selectedGame) launchGame(state.selectedGame);
        else if (action === 'x' && state.selectedGame) openDetailsModal(state.selectedGame);
        else if (action === 'y' && state.selectedGame) toggleFavorite(state.selectedGame);
        else if (action === 'cancel') setDockFocus(0);
      }
    } else {
      const sel = `#view-${state.activeTab}`;
      if (action === 'x' && state.selectedGame) { openDetailsModal(state.selectedGame); return; }
      if (action === 'up' || action === 'down' || action === 'left' || action === 'right') {
        spatialNavigate(sel, action);
      } else if (action === 'confirm') {
        activatePadFocus();
      } else if (action === 'cancel') {
        switchTab('inicio');
        SFX.back();
      }
    }
  }

  window.addEventListener('keydown', (e) => {
    if (state.biosOpen) {
      hideBios();
      return;
    }

    const inInput = document.activeElement && ['INPUT', 'TEXTAREA'].includes(document.activeElement.tagName);
    if (e.key === 'F1') {
      e.preventDefault();
      openHelpModal();
      return;
    }
    if (e.key === 'F5') {
      e.preventDefault();
      triggerMediaHotkey('prev');
      return;
    }
    if (e.key === 'F6') {
      e.preventDefault();
      triggerMediaHotkey('playpause');
      return;
    }
    if (e.key === 'F7') {
      e.preventDefault();
      triggerMediaHotkey('next');
      return;
    }
    if (e.key === 'F8') {
      e.preventDefault();
      cycleSkin();
      return;
    }
    if (e.key === 'F9') {
      e.preventDefault();
      if (e.shiftKey) toggleBenchmarksStyleHotkey();
      else toggleFpsHotkey();
      return;
    }
    if (e.key === 'F10') {
      e.preventDefault();
      toggleMusicPlayerMinimized();
      return;
    }
    if (e.altKey && e.key === 'Enter') {
      e.preventDefault();
      setBigPictureMode(!state.prefs.bigPicture);
      return;
    }
    if (e.key === 'F11') {
      e.preventDefault();
      toggleFullscreen();
      return;
    }
    if (e.key === 'Tab') {
      e.preventDefault();
      toggleCentral();
      return;
    }
    if (e.key === 'Escape') {
      e.preventDefault();
      if (bpState.skinSwitcherOpen) { closeSkinSwitcher(false); return; }
      if (!$('#help-modal').classList.contains('hidden')) { closeHelpModal(); SFX.back(); return; }
      if (!$('#thirdparty-consent-modal').classList.contains('hidden')) { closeConsentModal(); SFX.back(); return; }
      if (!$('#rename-game-modal').classList.contains('hidden')) { closeRenameGameModal(); SFX.back(); return; }
      if (!$('#game-context-menu').classList.contains('hidden')) { closeContextMenu(); SFX.back(); return; }
      if (!$('#tv-menu-popover').classList.contains('hidden')) { $('#tv-menu-popover').classList.add('hidden'); SFX.back(); return; }
      if (!$('#iptv-player-modal').classList.contains('hidden')) { closeIptvPlayer(); SFX.back(); return; }
      if (!$('#iptv-series-modal').classList.contains('hidden')) { $('#iptv-series-modal').classList.add('hidden'); SFX.back(); return; }
      if (!$('#iptv-config-modal').classList.contains('hidden')) { $('#iptv-config-modal').classList.add('hidden'); SFX.back(); return; }
      if (!$('#deal-modal').classList.contains('hidden')) { $('#deal-modal').classList.add('hidden'); SFX.back(); return; }
      if (!$('#s3d-inspect-modal').classList.contains('hidden')) { closeShelf3DInspect(); SFX.back(); return; }
      if (!$('#details-modal').classList.contains('hidden')) { closeDetailsModal(); SFX.back(); return; }
      if (!$('#profile-modal').classList.contains('hidden')) { closeProfileModal(); SFX.back(); return; }
      if (!$('#covers-modal').classList.contains('hidden')) { closeCoversModal(); SFX.back(); return; }
      if (!$('#scan-modal').classList.contains('hidden')) { closeScanModal(); SFX.back(); return; }
      handleNavAction('cancel');
      return;
    }
    if (inInput) return;
    if (e.key === '/') {
      e.preventDefault();
      switchTab('biblioteca');
      setTimeout(() => $('#search-input')?.focus(), 50);
      return;
    }

    if ((e.key === 'r' || e.key === 'R') && state.inspect3DGame) {
      e.preventDefault();
      toggleShelf3DFlip();
      return;
    }

    const map = {
      ArrowLeft: 'left', a: 'left', A: 'left',
      ArrowRight: 'right', d: 'right', D: 'right',
      ArrowUp: 'up', w: 'up', W: 'up',
      ArrowDown: 'down', s: 'down', S: 'down',
      Enter: 'confirm', ' ': 'confirm',
      x: 'x', X: 'x',
      f: 'y', F: 'y',
      q: 'lb', Q: 'lb',
      e: 'rb', E: 'rb',
    };

    if (map[e.key]) {
      e.preventDefault();
      handleNavAction(map[e.key]);
    }
  });

  let lastFpsHotkeyAt = 0;
  function toggleFpsHotkey() {
    const now = Date.now();
    if (now - lastFpsHotkeyAt < 220) return;
    lastFpsHotkeyAt = now;
    const next = !state.fps.enabled;
    applyFpsConfig({ enabled: next });
    showToast('Overlay de FPS', next ? `Ativado (${state.fps.style === 'benchmarks' ? 'Benchmarks RTSS' : state.fps.style.toUpperCase()}) · F9` : 'Desativado');
  }

  let lastFpsStyleAt = 0;
  function toggleBenchmarksStyleHotkey() {
    const now = Date.now();
    if (now - lastFpsStyleAt < 220) return;
    lastFpsStyleAt = now;
    const nextStyle = state.fps.style === 'benchmarks' ? 'lume' : 'benchmarks';
    applyFpsConfig({ enabled: true, style: nextStyle });
    SFX.move();
    showToast('Layout do Overlay', nextStyle === 'benchmarks' ? '📊 Benchmarks (RTSS Pro) ativado!' : '✨ LUME Compacto ativado!');
  }

  // ── Modo Jogo (100% Reversível) ──
  let gameModeBusy = false;
  function renderGameModeUI() {
    const gm = state.gameMode || { active: false, isAdmin: false };
    const active = !!gm.active;
    document.body.classList.toggle('game-mode-active', active);

    const hdrBtn = $('#btn-game-mode-hdr');
    const hdrTxt = $('#btn-game-mode-hdr-txt');
    if (hdrBtn && hdrTxt) {
      hdrBtn.classList.toggle('active', active);
      hdrTxt.textContent = active ? '⚡ Modo Jogo ON · Voltar Normal' : '🚀 Modo Jogo';
      hdrBtn.title = active
        ? 'Clique para VOLTAR AO MODO NORMAL e reativar plano de energia, apps e serviços do Windows'
        : 'Ativar Modo Jogo (pausa funções desnecessárias do Windows para máximo FPS — 100% reversível)';
    }

    const qTile = $('#q-gamemode');
    const qLbl = $('#q-gamemode-lbl');
    if (qTile && qLbl) {
      qTile.classList.toggle('active', active);
      qLbl.textContent = active ? 'Modo Normal' : 'Modo Jogo';
    }

    const sysBtn = $('#btn-sys-gamemode');
    const sysDesc = $('#sys-gamemode-desc');
    const sysAdmin = $('#btn-sys-gamemode-admin');
    const sysBox = $('.gamemode-setting-box');
    if (sysBox) sysBox.classList.toggle('active', active);
    if (sysBtn) {
      sysBtn.textContent = active ? '↩ Voltar ao Modo Normal (Reativar Tudo)' : '🚀 Ativar Modo Jogo';
      sysBtn.classList.toggle('danger', active);
    }
    if (sysAdmin) sysAdmin.classList.toggle('hidden', !!gm.isAdmin);
    if (sysDesc) {
      if (active) {
        const parts = [];
        if (gm.activePowerPlan) parts.push(`Energia: ${gm.activePowerPlan}`);
        if (gm.ramFreedMb > 0) parts.push(`~${gm.ramFreedMb} MB RAM liberados`);
        parts.push(`${gm.stoppedAppsCount || 0} app(s) pausados`);
        if (gm.stoppedServicesCount > 0) parts.push(`${gm.stoppedServicesCount} serviço(s) pausados`);
        if (gm.timer1ms) parts.push('Timer 1ms');
        sysDesc.textContent = `ATIVO — ${parts.join(' · ')}. Clique em "Voltar ao Modo Normal" para restaurar tudo automaticamente.`;
      } else {
        sysDesc.textContent = gm.isAdmin
          ? 'Pronto (Modo Administrador): otimiza Energia Máxima, GameDVR, Timer 1ms, apps de fundo, RAM e serviços não-essenciais do Windows.'
          : 'Pausa apps de fundo, GameDVR, ativa Energia Máxima, Timer 1ms e libera RAM (100% reversível). Opcional: clique em "🛡️ Admin" para também pausar serviços do Windows.';
      }
    }
  }

  async function toggleGameMode() {
    if (gameModeBusy) return;
    gameModeBusy = true;
    const enabling = !state.gameMode?.active;
    showToast(
      enabling ? '🚀 Ativando Modo Jogo...' : '↩ Restaurando Modo Normal...',
      enabling ? 'Otimizando energia, RAM, timer 1ms e processos de fundo...' : 'Reativando plano de energia, apps e serviços do Windows...'
    );
    try {
      const res = await invoke(enabling ? 'gamemode:enable' : 'gamemode:disable');
      if (res && res.gameMode) {
        state.gameMode = res.gameMode;
        renderGameModeUI();
      }
      if (res?.ok) {
        SFX.confirm();
        showToast(enabling ? '🚀 Modo Jogo ATIVO!' : '✅ Modo Normal Restaurado!', res.message || '');
      } else {
        showToast('Modo Jogo', res?.message || 'Não foi possível alternar o Modo Jogo.');
      }
    } finally {
      gameModeBusy = false;
    }
  }

  // ── Universal Live Audio Player (Windows SMTC: Spotify, YouTube Music, Browsers & Apps) ──
  let lastMediaHotkeyAt = 0;
  function triggerMediaHotkey(action, alreadySentByHost = false) {
    const now = Date.now();
    if (now - lastMediaHotkeyAt < 220) return;
    lastMediaHotkeyAt = now;
    SFX.move();
    if (!alreadySentByHost) {
      invoke('media:cmd', { action }).then((res) => { if (res?.media) renderMusicPlayer(res.media); });
    }
    const labels = { prev: '⏮ Faixa anterior (F5)', playpause: '⏯ Play / Pause (F6)', next: '⏭ Próxima faixa (F7)' };
    if (labels[action]) showToast('Player de Áudio', labels[action]);
  }

  let lastPlayerToggleAt = 0;
  function toggleMusicPlayerMinimized() {
    const now = Date.now();
    if (now - lastPlayerToggleAt < 220) return;
    lastPlayerToggleAt = now;
    const el = $('#lume-music-player');
    if (!el) return;
    const min = el.classList.toggle('minimized');
    const btn = $('#mp-min-btn');
    if (btn) btn.textContent = min ? '▴' : '▾';
    SFX.move();
  }

  const mpTimeline = { pos: 0, dur: 0, playing: false, seeking: false, volDragging: false };

  function fmtMediaSec(s) {
    const sec = Math.max(0, Math.floor(Number(s || 0)));
    const h = Math.floor(sec / 3600);
    const m = Math.floor((sec % 3600) / 60);
    const r = sec % 60;
    const pad = (n) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${pad(m)}:${pad(r)}` : `${m}:${pad(r)}`;
  }

  function updateMusicTimelineUi() {
    const seek = $('#mp-seek');
    if (!seek || mpTimeline.seeking) return;
    const dur = Math.max(0, mpTimeline.dur || 0);
    const pos = Math.min(dur, Math.max(0, mpTimeline.pos || 0));
    seek.max = String(dur > 0 ? Math.floor(dur) : 100);
    seek.value = String(dur > 0 ? Math.floor(pos) : 0);
    if ($('#mp-time-cur')) $('#mp-time-cur').textContent = fmtMediaSec(pos);
    if ($('#mp-time-dur')) $('#mp-time-dur').textContent = dur > 0 ? fmtMediaSec(dur) : '--:--';
  }

  setInterval(() => {
    if (document.hidden || window.__lumeHibernated) return;
    if (mpTimeline.playing && mpTimeline.dur > 0 && !mpTimeline.seeking) {
      mpTimeline.pos = Math.min(mpTimeline.dur, mpTimeline.pos + 1);
      updateMusicTimelineUi();
    }
  }, 1000);

  function renderMusicPlayer(snap) {
    const el = $('#lume-music-player');
    if (!el || !snap) return;

    el.dataset.source = snap.sourceKind || 'app';
    el.classList.toggle('playing', !!snap.isPlaying);

    const artImg = $('#mp-art-img');
    const artFb = $('#mp-art-fallback');
    if (snap.thumbnailDataUrl) {
      artImg.src = snap.thumbnailDataUrl;
      artImg.classList.remove('hidden');
      artFb.classList.add('hidden');
    } else {
      artImg.classList.add('hidden');
      artFb.classList.remove('hidden');
      const iconMap = { spotify: '🟢', ytmusic: '🔴', bandcamp: '🟦', qobuz: '💎', local: '🎧', browser: '🌐', app: '🎵' };
      artFb.textContent = iconMap[snap.sourceKind] || '🎵';
    }

    const pill = $('#mp-source-pill');
    if (pill) {
      if (snap.hasSession) {
        pill.textContent = snap.sourceName || 'Áudio';
        pill.title = (snap.sessionCount || 0) > 1
          ? `Fonte ativa: ${snap.sourceName || 'Áudio'} (${snap.sessionCount} apps — clique para alternar)`
          : `Fonte ativa: ${snap.sourceName || 'Áudio'}`;
        pill.classList.remove('hidden');
      } else {
        pill.classList.add('hidden');
      }
    }

    const titleEl = $('#mp-title');
    const artistEl = $('#mp-artist');
    if (snap.hasSession) {
      titleEl.textContent = snap.title || 'Reproduzindo';
      artistEl.textContent = snap.artist || snap.album || (snap.isPlaying ? 'Tocando agora · F5/F6/F7' : 'Pausado · F5/F6/F7');
    } else {
      titleEl.textContent = 'Sem reprodução';
      artistEl.textContent = 'F5 · F6 · F7';
    }

    const pp = $('#mp-playpause');
    if (pp) pp.textContent = snap.isPlaying ? '⏸' : '▶';

    // Sync timeline & real Windows volume
    mpTimeline.playing = !!snap.isPlaying;
    mpTimeline.dur = Number(snap.durationSec || 0);
    mpTimeline.pos = Number(snap.positionSec || 0);
    updateMusicTimelineUi();

    if (!mpTimeline.volDragging && typeof snap.volumePercent === 'number') {
      const volSlider = $('#mp-volume');
      if (volSlider) volSlider.value = String(snap.volumePercent);
      if ($('#mp-vol-pct')) $('#mp-vol-pct').textContent = snap.isMuted ? 'Mudo' : `${snap.volumePercent}%`;
      if ($('#mp-mute-btn')) $('#mp-mute-btn').textContent = snap.isMuted || snap.volumePercent === 0 ? '🔇' : (snap.volumePercent < 45 ? '🔉' : '🔊');
    }
  }

  // Music Player starts ALWAYS in the exact same fixed anchor spot on launch;
  // freely draggable during the active session (double-click header to snap back!)
  (function initMusicPlayerDrag() {
    const player = $('#lume-music-player');
    const handle = $('#mp-drag-handle');
    if (!player || !handle) return;

    function resetToFixedAnchor() {
      player.style.left = 'auto';
      player.style.top = 'auto';
      player.style.right = '24px';
      player.style.bottom = '92px';
    }
    resetToFixedAnchor();
    try { localStorage.removeItem('lume_mp_pos'); } catch {}

    handle.addEventListener('dblclick', (e) => {
      if (e.target.closest('button, input, a')) return;
      resetToFixedAnchor();
      SFX.move();
      showToast('Player de Áudio', 'Posição padrão restaurada.');
    });

    let dragging = false, offX = 0, offY = 0;
    handle.addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      if (e.target.closest('button, input, a')) return;
      const rect = player.getBoundingClientRect();
      dragging = true;
      offX = e.clientX - rect.left;
      offY = e.clientY - rect.top;
      player.classList.add('dragging');
      player.style.right = 'auto';
      player.style.bottom = 'auto';
      player.style.left = `${rect.left}px`;
      player.style.top = `${rect.top}px`;
      e.preventDefault();
    });

    window.addEventListener('mousemove', (e) => {
      if (!dragging) return;
      const maxX = Math.max(8, window.innerWidth - player.offsetWidth - 8);
      const maxY = Math.max(8, window.innerHeight - player.offsetHeight - 8);
      const x = Math.max(8, Math.min(maxX, e.clientX - offX));
      const y = Math.max(8, Math.min(maxY, e.clientY - offY));
      player.style.left = `${x}px`;
      player.style.top = `${y}px`;
    });

    window.addEventListener('mouseup', () => {
      if (!dragging) return;
      dragging = false;
      player.classList.remove('dragging');
    });
  })();

  // ═══════════════════ OFFICIAL STREAMINGS HUB (NETFLIX, DISNEY+, PRIME, MAX, CRUNCHYROLL...) ═══════════════════
  const DEFAULT_STREAMINGS = [
    { id: 'netflix', name: 'Netflix', badge: 'N', rgb: '229, 9, 20', url: 'https://www.netflix.com/browse', pinned: true, desc: 'Filmes, séries e originais (DRM Widevine nativo)' },
    { id: 'disney', name: 'Disney+', badge: 'D+', rgb: '17, 60, 207', url: 'https://www.disneyplus.com/', pinned: true, desc: 'Disney, Pixar, Marvel, Star Wars & ESPN' },
    { id: 'primevideo', name: 'Prime Video', badge: 'PV', rgb: '0, 168, 225', url: 'https://www.primevideo.com/', pinned: true, desc: 'Séries Amazon Originals e canais ao vivo' },
    { id: 'max', name: 'Max', badge: 'MAX', rgb: '67, 56, 202', url: 'https://play.max.com/', pinned: true, desc: 'HBO, Warner Bros., DC e esportes ao vivo' },
    { id: 'crunchyroll', name: 'Crunchyroll', badge: 'CR', rgb: '244, 117, 33', url: 'https://www.crunchyroll.com/', pinned: false, desc: 'Animes legendados e dublados em simulcast' },
    { id: 'globoplay', name: 'Globoplay', badge: 'G', rgb: '255, 62, 62', url: 'https://globoplay.globo.com/', pinned: false, desc: 'TV Globo ao vivo, novelas, séries e futebol' },
    { id: 'appletv', name: 'Apple TV+', badge: 'TV', rgb: '148, 163, 184', url: 'https://tv.apple.com/', pinned: false, desc: 'Originais Apple em alta definição' },
    { id: 'twitch', name: 'Twitch', badge: 'TW', rgb: '145, 70, 255', url: 'https://www.twitch.tv/', pinned: true, desc: 'Lives de games e campeonatos de esports' },
    { id: 'youtube', name: 'YouTube', badge: '▶', rgb: '239, 68, 68', url: 'https://www.youtube.com/', pinned: false, desc: 'Vídeos, lives e podcasts em PIP sem bordas' },
    { id: 'pluto', name: 'Pluto TV', badge: 'PTV', rgb: '234, 179, 8', url: 'https://pluto.tv/', pinned: false, desc: 'Canais de TV e filmes gratuitos sob demanda' }
  ];

  function getStreamingsStorageKey() {
    return `lume_streamings_v1_${state.activeProfile?.id || 'default'}`;
  }

  function loadStreamingServices() {
    try {
      const saved = JSON.parse(localStorage.getItem(getStreamingsStorageKey()) || 'null');
      if (Array.isArray(saved) && saved.length) return saved;
    } catch {}
    return DEFAULT_STREAMINGS.map((s) => ({ ...s }));
  }

  function saveStreamingServices(list) {
    try { localStorage.setItem(getStreamingsStorageKey(), JSON.stringify(list)); } catch {}
    renderTvPinnedStreamings();
  }

  function renderTvPinnedStreamings() {
    const box = $('#tv-pinned-streamings');
    if (!box) return;
    const pinned = loadStreamingServices().filter((s) => s.pinned);
    if (!pinned.length) {
      box.innerHTML = `<div style="padding:6px 12px;font-size:0.76rem;color:var(--muted);">Nenhum streaming fixado ainda.</div>`;
      return;
    }
    box.innerHTML = pinned.map((s) => `
      <button class="ctx-item" data-tv-stream-id="${escapeHtml(s.id)}">🪟 ${escapeHtml(s.name)} (PIP sem bordas)</button>
    `).join('');
    box.querySelectorAll('[data-tv-stream-id]').forEach((b) => b.addEventListener('click', () => {
      const svc = loadStreamingServices().find((x) => x.id === b.dataset.tvStreamId);
      $('#tv-menu-popover')?.classList.add('hidden');
      if (!svc) return;
      SFX.confirm();
      invoke('pip:open-service', { name: svc.name, url: svc.url });
      showToast(`${svc.name} em PIP 🪟`, 'Sem bordas! Passe o mouse sobre o vídeo para volume e arrastar.');
    }));
  }

  // ═══════════════════ OFFICIAL BRAND SVG LOGOS & LOGIN STATE FOR STREAMINGS & AUDIO ═══════════════════
  const SERVICE_LOGOS_SVG = {
    netflix: `<svg viewBox="0 0 48 48" fill="none"><path d="M13 7h7.2l7.6 22.4V7H35v34h-7.1l-7.7-22.7V41H13V7z" fill="#fff"/><path d="M13 7h7.2L35 41h-7.1L13 7z" fill="#ff2e39" opacity=".38"/></svg>`,
    disney: `<svg viewBox="0 0 48 48" fill="none"><path d="M9 21c6-8 24-9 30-1" stroke="#7dd3fc" stroke-width="2.4" stroke-linecap="round"/><text x="19" y="34" text-anchor="middle" fill="#fff" font-family="Georgia,serif" font-weight="700" font-size="16">D</text><path d="M33 21v10M28 26h10" stroke="#fff" stroke-width="3" stroke-linecap="round"/></svg>`,
    primevideo: `<svg viewBox="0 0 48 48" fill="none"><text x="24" y="24" text-anchor="middle" fill="#fff" font-family="Segoe UI,sans-serif" font-weight="800" font-size="11.5" letter-spacing="-0.4">prime</text><path d="M11 29.5c7.5 5 18.5 5 26 0" stroke="#fff" stroke-width="2.6" stroke-linecap="round"/><path d="M33.5 27.5l4.2 1.8-2.2 4" stroke="#fff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg>`,
    max: `<svg viewBox="0 0 48 48" fill="none"><text x="24" y="29" text-anchor="middle" fill="#fff" font-family="Segoe UI,sans-serif" font-weight="900" font-size="14.5" letter-spacing="0.4">max</text><circle cx="24" cy="24" r="17" stroke="rgba(255,255,255,0.35)" stroke-width="1.6"/></svg>`,
    crunchyroll: `<svg viewBox="0 0 48 48" fill="none"><circle cx="24" cy="24" r="14" stroke="#fff" stroke-width="3.2"/><path d="M27.5 16.5a8.5 8.5 0 1 0 6.5 9.8 5 5 0 1 1-6.5-9.8z" fill="#fff"/></svg>`,
    globoplay: `<svg viewBox="0 0 48 48" fill="none"><rect x="10" y="13" width="28" height="22" rx="7" fill="rgba(255,255,255,0.22)" stroke="#fff" stroke-width="2.4"/><path d="M21 18.5l10 5.5-10 5.5v-11z" fill="#fff"/></svg>`,
    appletv: `<svg viewBox="0 0 48 48" fill="none"><text x="24" y="29" text-anchor="middle" fill="#fff" font-family="Segoe UI,sans-serif" font-weight="800" font-size="14">tv+</text><rect x="7" y="10" width="34" height="28" rx="8" stroke="rgba(255,255,255,0.4)" stroke-width="1.8"/></svg>`,
    twitch: `<svg viewBox="0 0 48 48" fill="none"><path d="M12 9l-3 6v20h8v5l5-5h6l10-10V9H12zm22 14l-5 5h-7l-4 4v-4h-5V13h21v10z" fill="#fff"/><rect x="27" y="16" width="2.8" height="7.5" rx="1" fill="#fff"/><rect x="20.5" y="16" width="2.8" height="7.5" rx="1" fill="#fff"/></svg>`,
    youtube: `<svg viewBox="0 0 48 48" fill="none"><rect x="7" y="13" width="34" height="22" rx="7" fill="#fff" opacity=".18"/><path d="M20 18l11 6-11 6V18z" fill="#fff"/></svg>`,
    pluto: `<svg viewBox="0 0 48 48" fill="none"><circle cx="24" cy="24" r="14" stroke="#fff" stroke-width="2.4"/><circle cx="19" cy="24" r="3" fill="#fff"/><circle cx="26" cy="24" r="2.2" fill="#fff"/><circle cx="31.5" cy="24" r="1.5" fill="#fff"/></svg>`,
    spotify: `<svg viewBox="0 0 48 48" fill="none"><circle cx="24" cy="24" r="16" fill="rgba(0,0,0,0.18)"/><path d="M13.5 19.5c7-2.2 15.2-1.8 21.5 1.7" stroke="#fff" stroke-width="3.2" stroke-linecap="round"/><path d="M15.5 25.5c5.8-1.7 12.6-1.3 17.8 1.5" stroke="#fff" stroke-width="2.8" stroke-linecap="round"/><path d="M17.5 31c4.5-1.2 9.8-0.9 14 1.3" stroke="#fff" stroke-width="2.4" stroke-linecap="round"/></svg>`,
    ytmusic: `<svg viewBox="0 0 48 48" fill="none"><circle cx="24" cy="24" r="15" stroke="#fff" stroke-width="2.4"/><circle cx="24" cy="24" r="10.5" stroke="rgba(255,255,255,0.55)" stroke-width="1.5"/><path d="M21 18.8l9.5 5.2-9.5 5.2V18.8z" fill="#fff"/></svg>`,
    bandcamp: `<svg viewBox="0 0 48 48" fill="none"><path d="M9 32l9.5-16H39l-9.5 16H9z" fill="#fff"/></svg>`,
    qobuz: `<svg viewBox="0 0 48 48" fill="none"><circle cx="23.5" cy="23.5" r="12.5" stroke="#fff" stroke-width="3.2"/><circle cx="23.5" cy="23.5" r="4.2" fill="#fff"/><path d="M31 31l7 6.5" stroke="#fff" stroke-width="3.4" stroke-linecap="round"/></svg>`
  };

  function getServiceLogoMarkup(id, fallbackText) {
    if (SERVICE_LOGOS_SVG[id]) return SERVICE_LOGOS_SVG[id];
    return `<span>${escapeHtml((fallbackText || id || 'TV').slice(0, 3).toUpperCase())}</span>`;
  }

  function getServiceLoginsKey() {
    return `lume_service_logins_v1_${state.activeProfile?.id || 'default'}`;
  }

  function loadServiceLogins() {
    try {
      const obj = JSON.parse(localStorage.getItem(getServiceLoginsKey()) || '{}');
      return (obj && typeof obj === 'object') ? obj : {};
    } catch { return {}; }
  }

  function setServiceLoggedIn(serviceId, loggedIn = true) {
    if (!serviceId) return;
    const map = loadServiceLogins();
    if (map[serviceId] === !!loggedIn) return;
    map[serviceId] = !!loggedIn;
    try { localStorage.setItem(getServiceLoginsKey(), JSON.stringify(map)); } catch {}
    renderStreamingsView();
    renderAudioServicesGrid();
  }

  function renderStreamingsView() {
    const grid = $('#mm-streamings-grid');
    if (!grid) return;
    const list = loadStreamingServices();
    const logins = loadServiceLogins();
    grid.innerHTML = list.map((s) => {
      const isLogged = !!logins[s.id] || s.id === 'pluto';
      return `
      <div class="stream-card ${isLogged ? 'logged' : ''}" style="--st-rgb:${escapeHtml(s.rgb || '56, 189, 248')};">
        <div class="stream-card-head">
          <div class="stream-brand">
            <div class="stream-logo">${getServiceLogoMarkup(s.id, s.badge || s.name)}</div>
            <div class="stream-brand-text">
              <div class="stream-title-line">
                <strong>${escapeHtml(s.name)}</strong>
                ${isLogged ? `<span class="stream-conn-dot" title="Sessão conectada">●</span>` : ''}
              </div>
              <small>${escapeHtml(s.desc || s.url)}</small>
            </div>
          </div>
          <button class="stream-pin-btn ${s.pinned ? 'pinned' : ''}" data-st-pin="${escapeHtml(s.id)}" title="Fixar acesso rápido no botão 📺 TV do topo">${s.pinned ? '★ TV' : '☆ Fixar'}</button>
        </div>
        <div class="stream-card-actions ${s.custom ? 'has-del' : ''}">
          <button class="btn-primary compact stream-act-btn" data-st-pip="${escapeHtml(s.id)}">🪟 PIP</button>
          <button class="btn-ghost compact stream-act-btn" data-st-win="${escapeHtml(s.id)}">${isLogged ? '📺 Janela' : '🔑 Login'}</button>
          ${s.custom ? `<button class="btn-ghost danger compact" data-st-del="${escapeHtml(s.id)}" title="Remover">✕</button>` : ''}
        </div>
      </div>`;
    }).join('');

    grid.querySelectorAll('[data-st-pip]').forEach((b) => b.addEventListener('click', () => {
      const svc = loadStreamingServices().find((x) => x.id === b.dataset.stPip);
      if (!svc) return;
      SFX.confirm();
      invoke('pip:open-service', { name: svc.name, url: svc.url });
      showToast(`${svc.name} em PIP sem bordas 🪟`, 'Passe o mouse sobre o vídeo para volume, arrastar ou redimensionar!');
    }));
    grid.querySelectorAll('[data-st-win]').forEach((b) => b.addEventListener('click', () => {
      const svc = loadStreamingServices().find((x) => x.id === b.dataset.stWin);
      if (!svc) return;
      SFX.confirm();
      invoke('streaming:open-window', { name: svc.name, url: svc.url });
    }));
    grid.querySelectorAll('[data-st-pin]').forEach((b) => b.addEventListener('click', () => {
      const items = loadStreamingServices();
      const target = items.find((x) => x.id === b.dataset.stPin);
      if (!target) return;
      target.pinned = !target.pinned;
      saveStreamingServices(items);
      SFX.move();
      renderStreamingsView();
    }));
    grid.querySelectorAll('[data-st-del]').forEach((b) => b.addEventListener('click', () => {
      const items = loadStreamingServices().filter((x) => x.id !== b.dataset.stDel);
      saveStreamingServices(items);
      SFX.back();
      renderStreamingsView();
    }));
  }

  // ═══════════════════ AUDIO HUB (SPOTIFY, YT MUSIC, BANDCAMP, QOBUZ, PC MP3 & TRANSPARENT OVERLAY) ═══════════════════
  const AUDIO_SERVICES = [
    { id: 'spotify',  name: 'Spotify',       badge: 'SP', rgb: '29, 185, 84',  url: 'https://open.spotify.com/',  desc: 'Playlists, álbuns e podcasts em 2º plano', hasDesktopApp: true },
    { id: 'ytmusic',  name: 'YouTube Music', badge: 'YM', rgb: '255, 0, 51',   url: 'https://music.youtube.com/', desc: 'Músicas oficiais, mixes, remixes e lives' },
    { id: 'bandcamp', name: 'Bandcamp',      badge: 'BC', rgb: '29, 160, 195', url: 'https://bandcamp.com/',      desc: 'Trilhas sonoras indie, OSTs de games e lossless' },
    { id: 'qobuz',    name: 'Qobuz',         badge: 'QB', rgb: '59, 130, 246', url: 'https://play.qobuz.com/',    desc: 'Streaming Hi-Res Audio 24-bit / FLAC sem perdas' }
  ];

  const audioState = {
    local: null,
    cd: null,
    search: '',
    overlay: { enabled: true, visible: false, opacity: 0.62, compact: false, ghost: false },
    tagger: { targetMode: 'cd', folder: '', source: 'all', results: [] },
    lyrics: { lines: [], isSynced: false }
  };

  function syncAudioOverlayUi(ov) {
    if (ov) audioState.overlay = { ...audioState.overlay, ...ov };
    const st = audioState.overlay;

    // Avoid duplicate player: hide in-WebView HTML player when native always-on-top overlay is visible!
    $('#lume-music-player')?.classList.toggle('hidden', !!st.visible);

    const btnToggle = $('#btn-ao-toggle');
    if (btnToggle) {
      btnToggle.textContent = st.enabled ? '✨ Overlay Sobre Jogos: ON' : '✨ Overlay Sobre Jogos: OFF';
      btnToggle.classList.toggle('btn-primary', !!st.enabled);
      btnToggle.classList.toggle('btn-ghost', !st.enabled);
    }

    const btnRestoreBg = $('#btn-ao-restore-bg');
    if (btnRestoreBg) {
      btnRestoreBg.classList.toggle('hidden', !st.bgServiceActive);
      if (st.bgServiceActive)
        btnRestoreBg.textContent = `↩ Voltar p/ ${st.bgServiceName || 'Áudio'}`;
    }

    const opPct = Math.round((st.opacity || 0.68) * 100);
    const slider = $('#ao-opacity-slider');
    if (slider) slider.value = String(opPct);
    const valEl = $('#ao-opacity-val');
    if (valEl) valEl.textContent = `${opPct}%`;

    const btnCompact = $('#btn-ao-compact');
    if (btnCompact) {
      btnCompact.textContent = `📏 Compacto: ${st.compact ? 'ON' : 'OFF'}`;
      btnCompact.classList.toggle('active', !!st.compact);
    }
    const btnGhost = $('#btn-ao-ghost');
    if (btnGhost) {
      btnGhost.textContent = `👻 Fantasma: ${st.ghost ? 'ON' : 'OFF'}`;
      btnGhost.classList.toggle('active', !!st.ghost);
    }
  }

  function renderAudioServicesGrid() {
    const grid = $('#mm-audio-services-grid');
    if (!grid) return;
    const logins = loadServiceLogins();
    grid.innerHTML = AUDIO_SERVICES.map((s) => {
      const isLogged = !!logins[s.id];
      return `
      <div class="stream-card ${isLogged ? 'logged' : ''}" style="--st-rgb:${s.rgb};">
        <div class="stream-card-head">
          <div class="stream-brand">
            <div class="stream-logo">${getServiceLogoMarkup(s.id, s.badge)}</div>
            <div class="stream-brand-text">
              <div class="stream-title-line">
                <strong>${escapeHtml(s.name)}</strong>
                ${isLogged ? `<span class="stream-conn-dot" title="Sessão conectada">●</span>` : ''}
              </div>
              <small>${escapeHtml(s.desc)}</small>
            </div>
          </div>
        </div>
        <div class="stream-card-actions">
          <button class="btn-primary compact stream-act-btn" data-as-open="${escapeHtml(s.id)}">${isLogged ? '🎧 Janela' : '🔑 Login / Abrir'}</button>
          ${s.hasDesktopApp
            ? `<button class="btn-ghost compact stream-act-btn" data-as-app="${escapeHtml(s.id)}">🚀 App PC</button>`
            : `<button class="btn-ghost compact stream-act-btn" data-as-pip="${escapeHtml(s.id)}">🪟 PIP</button>`}
        </div>
      </div>`;
    }).join('');

    grid.querySelectorAll('[data-as-open]').forEach((b) => b.addEventListener('click', () => {
      const svc = AUDIO_SERVICES.find((x) => x.id === b.dataset.asOpen);
      if (!svc) return;
      SFX.confirm();
      invoke('audio:open-service', { service: svc.id, url: svc.url });
      showToast(`${svc.name} 🎧`, 'Clique em "Tocar em Segundo Plano" na janela para continuar ouvindo enquanto joga!');
    }));
    grid.querySelectorAll('[data-as-app]').forEach((b) => b.addEventListener('click', () => {
      SFX.confirm();
      invoke('media:open-app', { app: b.dataset.asApp });
    }));
    grid.querySelectorAll('[data-as-pip]').forEach((b) => b.addEventListener('click', () => {
      const svc = AUDIO_SERVICES.find((x) => x.id === b.dataset.asPip);
      if (!svc) return;
      SFX.confirm();
      invoke('pip:open-service', { name: svc.name, url: svc.url });
    }));
  }

  function renderLocalAudioView(snap) {
    if (snap) audioState.local = snap;
    const data = audioState.local;
    const foldersEl = $('#la-folders');
    const tracksEl = $('#la-tracks');
    const countEl = $('#la-count');
    if (!tracksEl) return;

    const btnShuffle = $('#btn-la-shuffle');
    if (btnShuffle && data) {
      btnShuffle.classList.toggle('active', !!data.shuffle);
      btnShuffle.textContent = data.shuffle ? '🔀 Aleatório: ON' : '🔀 Aleatório';
    }
    const btnRepeat = $('#btn-la-repeat');
    if (btnRepeat && data) {
      const map = { off: 'Desligado', all: 'Tudo', one: '1 Faixa' };
      btnRepeat.textContent = `🔁 Repetir: ${map[data.repeatMode] || 'Tudo'}`;
      btnRepeat.classList.toggle('active', data.repeatMode !== 'off');
    }

    if (foldersEl) {
      const folders = data?.folders || [];
      foldersEl.innerHTML = folders.length
        ? folders.map((f) => `
            <span class="la-folder-chip">
              📁 ${escapeHtml(f)}
              <button class="la-tag-mini" data-la-tag-folder="${escapeHtml(f)}" title="Buscar tags e capa (5 fontes) para esta pasta">🏷️</button>
              <button data-la-rm-folder="${escapeHtml(f)}" title="Remover pasta">✕</button>
            </span>
          `).join('')
        : `<span class="la-folder-empty">Nenhuma pasta adicionada — clique em <strong>+ Pasta de Músicas</strong> ou <strong>+ Arquivos</strong> para tocar seus MP3/FLAC do PC.</span>`;

      foldersEl.querySelectorAll('[data-la-tag-folder]').forEach((b) => b.addEventListener('click', () => {
        SFX.confirm();
        openTaggerForFolderPath(b.dataset.laTagFolder);
      }));
      foldersEl.querySelectorAll('[data-la-rm-folder]').forEach((b) => b.addEventListener('click', async () => {
        SFX.back();
        const r = await invoke('local-audio:remove-folder', { folder: b.dataset.laRmFolder });
        if (r?.localAudio) renderLocalAudioView(r.localAudio);
      }));
    }

    const allTracks = data?.tracks || [];
    const q = (audioState.search || '').trim().toLowerCase();
    const filtered = q
      ? allTracks.filter((t) =>
          (t.title || '').toLowerCase().includes(q) ||
          (t.artist || '').toLowerCase().includes(q) ||
          (t.album || '').toLowerCase().includes(q))
      : allTracks;

    if (countEl) countEl.textContent = `${filtered.length} música${filtered.length === 1 ? '' : 's'}`;

    if (!filtered.length) {
      tracksEl.innerHTML = `<div class="la-empty-list">${allTracks.length ? 'Nenhuma música encontrada para esse filtro.' : 'Suas faixas MP3, FLAC, WAV, M4A e OGG aparecerão aqui.'}</div>`;
      return;
    }

    const curId = data?.currentTrackId || '';
    const isPlaying = !!data?.isPlaying;
    tracksEl.innerHTML = filtered.slice(0, 300).map((t, idx) => {
      const active = t.id === curId;
      const durTxt = t.durationSec > 0 ? fmtMediaSec(t.durationSec) : (t.extension || 'MP3');
      return `
        <button class="la-track-row ${active ? 'active' : ''} ${active && isPlaying ? 'playing' : ''}" data-la-track="${escapeHtml(t.id)}">
          <span class="la-tr-num">${active ? (isPlaying ? '⏸' : '▶') : (idx + 1)}</span>
          <span class="la-tr-main">
            <strong>${escapeHtml(t.title)}</strong>
            <small>${escapeHtml([t.artist, t.album].filter(Boolean).join(' · ') || t.extension || 'Áudio Local')}</small>
          </span>
          <span class="la-tr-ext">${escapeHtml(t.extension || 'MP3')}</span>
          <span class="la-tr-dur">${escapeHtml(durTxt)}</span>
        </button>
      `;
    }).join('');

    tracksEl.querySelectorAll('[data-la-track]').forEach((row) => row.addEventListener('click', async () => {
      const id = row.dataset.laTrack;
      SFX.confirm();
      if (id === curId) {
        const r = await invoke('local-audio:cmd', { action: 'playpause' });
        if (r?.localAudio) renderLocalAudioView(r.localAudio);
        if (r?.media) renderMusicPlayer(r.media);
      } else {
        const r = await invoke('local-audio:play', { id });
        if (r?.localAudio) renderLocalAudioView(r.localAudio);
        if (r?.media) renderMusicPlayer(r.media);
      }
    }));
  }

  function renderAudioCdView(cd) {
    if (cd) audioState.cd = cd;
    const st = audioState.cd;
    const driveSel = $('#cd-drive-select');
    const titleEl = $('#cd-title');
    const metaEl = $('#cd-meta');
    const srcPill = $('#cd-source-pill');
    const discPill = $('#cd-discid-pill');
    const noteEl = $('#cd-status-note');
    const coverImg = $('#cd-cover-img');
    const coverFallback = $('#cd-cover-fallback');
    const listEl = $('#cd-track-list');
    const btnPlay = $('#btn-cd-play');
    if (!titleEl || !listEl) return;

    const drives = st?.opticalDrives || [];
    if (driveSel) {
      const prevVal = driveSel.value;
      if (drives.length) {
        driveSel.innerHTML = drives.map((d) => `<option value="${escapeHtml(d)}">💿 Drive ${escapeHtml(d)}</option>`).join('');
        driveSel.value = st?.activeDrive && drives.includes(st.activeDrive) ? st.activeDrive : (drives.includes(prevVal) ? prevVal : drives[0]);
      } else {
        driveSel.innerHTML = `<option value="">Sem drive de CD detectado</option>`;
      }
    }

    if (!st || !st.hasDisc) {
      titleEl.textContent = drives.length
        ? 'Insira um CD de Áudio no drive e clique em "Ler CD (Auto-Tag)"'
        : 'Nenhum drive de CD/DVD detectado neste PC (você ainda pode usar o Auto-Tagger 5 Fontes nas pastas de MP3/FLAC abaixo!)';
      if (metaEl) metaEl.textContent = 'Auto-tag automático: MusicBrainz + Cover Art Archive + GnuDB/FreeDB · Busca manual: + iTunes, Deezer e Discogs';
      if (srcPill) srcPill.textContent = drives.length ? `Drive ${drives[0]} pronto` : 'Sem drive óptico';
      if (discPill) discPill.classList.add('hidden');
      if (noteEl) noteEl.innerHTML = st?.statusNote ? escapeHtml(st.statusNote) : 'Dica: insira um CD original ou gravado e clique em <strong>💿 Ler CD (Auto-Tag)</strong>.';
      if (coverImg) { coverImg.classList.add('hidden'); coverImg.src = ''; }
      if (coverFallback) coverFallback.classList.remove('hidden');
      if (btnPlay) btnPlay.textContent = '▶ Tocar CD';
      listEl.innerHTML = `<div class="la-empty-list">Nenhuma faixa de CD carregada.</div>`;
      return;
    }

    const albumTitle = st.album || 'CD de Áudio';
    const artistName = st.artist || 'Artista Desconhecido';
    titleEl.textContent = `${artistName} — ${albumTitle}`;
    const metaParts = [];
    if (st.year) metaParts.push(st.year);
    if (st.genre) metaParts.push(st.genre);
    metaParts.push(`${st.tracks?.length || 0} faixas`);
    if (st.isPlaying || st.isPaused) {
      metaParts.push(`Faixa ${st.currentTrack} (${fmtMediaSec(st.currentPosSec || 0)} / ${fmtMediaSec(st.currentDurSec || 0)})`);
    }
    if (metaEl) metaEl.textContent = metaParts.join(' · ');

    if (srcPill) {
      srcPill.textContent = st.autoTagMatched
        ? `✅ Tag: ${st.tagSource || 'Auto'}`
        : '⚠️ Sem Auto-Tag (use 🔍 Buscar Banda/Álbum)';
    }
    if (discPill) {
      if (st.musicBrainzDiscId || st.freeDbDiscId) {
        discPill.classList.remove('hidden');
        discPill.textContent = `DiscID: ${(st.musicBrainzDiscId || st.freeDbDiscId).slice(0, 14)}`;
        discPill.title = `MusicBrainz: ${st.musicBrainzDiscId || '-'} | FreeDB: ${st.freeDbDiscId || '-'}`;
      } else {
        discPill.classList.add('hidden');
      }
    }
    if (noteEl) {
      noteEl.innerHTML = st.statusNote
        ? escapeHtml(st.statusNote)
        : (st.autoTagMatched
            ? 'CD identificado! Se preferir outra edição/capa, clique em <strong>🔍 Buscar Banda / Álbum</strong>.'
            : 'DiscID não encontrado automaticamente — clique em <strong>🔍 Buscar Banda / Álbum</strong> para escolher em 5 fontes!');
    }

    if (coverImg && coverFallback) {
      if (st.coverUrl) {
        coverImg.src = st.coverUrl;
        coverImg.classList.remove('hidden');
        coverFallback.classList.add('hidden');
        coverImg.onerror = () => { coverImg.classList.add('hidden'); coverFallback.classList.remove('hidden'); };
      } else {
        coverImg.classList.add('hidden');
        coverImg.src = '';
        coverFallback.classList.remove('hidden');
      }
    }

    if (btnPlay) {
      btnPlay.textContent = st.isPlaying ? '⏸ Pausar CD' : (st.isPaused ? '▶ Retomar CD' : '▶ Tocar CD');
    }

    const tracks = st.tracks || [];
    listEl.innerHTML = tracks.map((t) => {
      const active = (st.isPlaying || st.isPaused) && st.currentTrack === t.trackNumber;
      const durTxt = t.durationSec > 0 ? fmtMediaSec(t.durationSec) : '--:--';
      return `
        <button class="la-track-row ${active ? 'active' : ''} ${active && st.isPlaying ? 'playing' : ''}" data-cd-track="${t.trackNumber}">
          <span class="la-tr-num">${active ? (st.isPlaying ? '⏸' : '▶') : String(t.trackNumber).padStart(2, '0')}</span>
          <span class="la-tr-main">
            <strong>${escapeHtml(t.title || `Faixa ${t.trackNumber}`)}</strong>
            <small>${escapeHtml(t.artist || st.artist || 'CD de Áudio')} · ${escapeHtml(st.album || 'CD-DA')}</small>
          </span>
          <span class="la-tr-ext">CD-DA</span>
          <span class="la-tr-dur">${escapeHtml(durTxt)}</span>
        </button>
      `;
    }).join('');

    listEl.querySelectorAll('[data-cd-track]').forEach((row) => row.addEventListener('click', async () => {
      const num = Number(row.dataset.cdTrack || 1);
      SFX.confirm();
      const r = await invoke('audiocd:play-track', { trackNumber: num });
      if (r?.audioCd) renderAudioCdView(r.audioCd);
      if (r?.media) renderMusicPlayer(r.media);
    }));

    // Update synced lyrics highlight if lyrics modal is open for CD
    if (!$('#lyrics-modal')?.classList.contains('hidden') && st.isPlaying && audioState.lyrics.isSynced) {
      updateActiveLyricLine(st.currentPosSec || 0);
    }
  }

  function updateCdRipProgress(p) {
    const wrap = $('#cd-rip-progress');
    const fill = $('#cd-rip-fill');
    const txt = $('#cd-rip-text');
    if (!wrap || !p) return;
    wrap.classList.remove('hidden');
    if (fill) fill.style.width = `${Math.max(0, Math.min(100, Number(p.percent || 0)))}%`;
    if (txt) txt.textContent = p.statusText || `${p.percent || 0}%`;
    if (p.done) {
      setTimeout(() => {
        if (!p.running) wrap.classList.add('hidden');
      }, 6500);
    }
  }

  function openTaggerModal(mode = 'cd', folderPath = '', presetArtist = '', presetAlbum = '') {
    audioState.tagger.targetMode = mode;
    audioState.tagger.folder = folderPath || '';
    const badge = $('#tagger-target-badge');
    const artIn = $('#tagger-artist');
    const albIn = $('#tagger-album');
    const status = $('#tagger-status');
    const resEl = $('#tagger-results');
    if (badge) {
      badge.textContent = mode === 'cd'
        ? `💿 Alvo: CD de Áudio Ativo${audioState.cd?.activeDrive ? ` (${audioState.cd.activeDrive})` : ''}`
        : `📁 Alvo: Pasta Local — ${folderPath || '(selecione uma pasta)'}`;
    }
    if (artIn) artIn.value = presetArtist || (mode === 'cd' && audioState.cd?.artist && audioState.cd.artist !== 'Artista Desconhecido' ? audioState.cd.artist : '');
    if (albIn) albIn.value = presetAlbum || (mode === 'cd' && audioState.cd?.album && !audioState.cd.album.startsWith('CD de Áudio') ? audioState.cd.album : '');
    if (status) status.textContent = 'Digite o nome da banda/artista e/ou álbum e clique em Pesquisar (5 fontes simultâneas).';
    if (resEl) resEl.innerHTML = '';
    $('#tagger-modal')?.classList.remove('hidden');
    setTimeout(() => artIn?.focus(), 60);
    if ((artIn?.value || '').trim() || (albIn?.value || '').trim()) {
      runTaggerSearch();
    }
  }

  function openTaggerForFolderPath(folderPath) {
    const clean = (folderPath || '').replace(/[\\\/]+$/, '');
    const parts = clean.split(/[\\\/]/);
    const leaf = parts[parts.length - 1] || '';
    const parent = parts.length > 1 ? parts[parts.length - 2] : '';
    let artist = '', album = leaf;
    const idx = leaf.indexOf(' - ');
    if (idx > 1 && idx < leaf.length - 3) {
      artist = leaf.slice(0, idx).trim();
      album = leaf.slice(idx + 3).trim();
    } else if (parent && !/^(music|músicas|musicas|mp3|flac)$/i.test(parent)) {
      artist = parent;
    }
    openTaggerModal('folder', clean, artist, album);
  }

  function closeTaggerModal() {
    $('#tagger-modal')?.classList.add('hidden');
  }

  async function runTaggerSearch() {
    const artist = ($('#tagger-artist')?.value || '').trim();
    const album = ($('#tagger-album')?.value || '').trim();
    const status = $('#tagger-status');
    const resEl = $('#tagger-results');
    if (!artist && !album) {
      if (status) status.textContent = '⚠️ Informe ao menos o nome da banda/artista ou do álbum.';
      return;
    }
    if (status) status.textContent = `🔎 Pesquisando "${[artist, album].filter(Boolean).join(' — ')}" nas fontes selecionadas (aceita nome parcial)...`;
    if (resEl) resEl.innerHTML = `<div class="la-empty-list">Consultando iTunes, Deezer, MusicBrainz, AudioDB e GnuDB...</div>`;

    const expectedTracks = audioState.tagger.targetMode === 'cd' ? (audioState.cd?.tracks?.length || 0) : 0;
    const r = await invoke('tagger:search', { artist, album, source: audioState.tagger.source || 'all', expectedTracks });
    const matches = r?.matches || [];
    audioState.tagger.results = matches;

    if (!matches.length) {
      if (status) status.textContent = 'Nenhum álbum encontrado. Tente uma palavra-chave do álbum (ex: "MacBeth") ou só o nome da banda.';
      if (resEl) resEl.innerHTML = `<div class="la-empty-list">Sem resultados para essa busca.</div>`;
      return;
    }

    if (status) status.textContent = `✅ ${matches.length} resultados encontrados! Escolha a edição/capa correta e clique em Aplicar.`;
    if (resEl) {
      resEl.innerHTML = matches.map((m, idx) => {
        const exactCdMatch = expectedTracks > 0 && Number(m.trackCount || 0) === expectedTracks;
        const tracksPreview = (m.tracks || []).length
          ? m.tracks.slice(0, 12).map((t, i) => `${String(i + 1).padStart(2, '0')}. ${escapeHtml(t)}`).join('<br>')
            + (m.tracks.length > 12 ? `<br>... (+${m.tracks.length - 12} faixas)` : '')
          : `<span style="opacity:.7;">Capa + metadados de álbum (${m.trackCount || '?'} faixas)</span>`;
        const coverHtml = m.coverUrl
          ? `<img class="tagger-card-cover" src="${escapeHtml(m.coverUrl)}" alt="" onerror="this.style.display='none'" />`
          : `<div class="tagger-card-cover">💿</div>`;
        return `
          <div class="tagger-card" ${exactCdMatch ? 'style="border-color: rgba(52, 211, 153, 0.72);"' : ''}>
            <div class="tagger-card-top">
              ${coverHtml}
              <div class="tagger-card-meta">
                <div style="display:flex; gap:5px; flex-wrap:wrap; align-items:center;">
                  <span class="tagger-src-badge">${escapeHtml(m.source || 'Fonte')}</span>
                  ${exactCdMatch ? `<span class="tagger-src-badge" style="background:rgba(16,185,129,0.22);border-color:rgba(52,211,153,0.65);color:#a7f3d0;">⭐ ${expectedTracks} faixas (CD)</span>` : ''}
                </div>
                <strong title="${escapeHtml(m.album)}">${escapeHtml(m.album || 'Álbum')}</strong>
                <small title="${escapeHtml(m.artist)}">${escapeHtml(m.artist || 'Artista')}</small>
                <small>${escapeHtml([m.year, m.genre, m.trackCount ? `${m.trackCount} faixas` : ''].filter(Boolean).join(' · '))}</small>
              </div>
            </div>
            <div class="tagger-tracks-preview">${tracksPreview}</div>
            <button class="btn-primary compact" data-tag-apply="${idx}">✅ Aplicar Tags &amp; Capa</button>
          </div>
        `;
      }).join('');

      resEl.querySelectorAll('[data-tag-apply]').forEach((btn) => btn.addEventListener('click', async () => {
        const idx = Number(btn.dataset.tagApply);
        const match = audioState.tagger.results[idx];
        if (!match) return;
        SFX.confirm();
        btn.disabled = true;
        btn.textContent = '⏳ Aplicando...';
        if (audioState.tagger.targetMode === 'cd') {
          const res = await invoke('tagger:apply-cd', { match });
          if (res?.ok && res.audioCd) {
            renderAudioCdView(res.audioCd);
            showToast('💿 CD Tagueado!', `${match.artist} — ${match.album} (${match.source}) salvo no cache!`);
            closeTaggerModal();
          } else {
            showToast('Auto-Tagger', res?.message || 'Não foi possível aplicar ao CD.');
          }
        } else {
          if (!audioState.tagger.folder) {
            const pick = await invoke('tagger:pick-folder');
            if (!pick?.ok || !pick.folder) {
              btn.disabled = false;
              btn.textContent = '✅ Aplicar Tags & Capa';
              return;
            }
            audioState.tagger.folder = pick.folder;
          }
          const res = await invoke('tagger:apply-folder', { folder: audioState.tagger.folder, match });
          if (res?.localAudio) renderLocalAudioView(res.localAudio);
          if (res?.ok) {
            showToast('🏷️ Tags & Capa Aplicadas!', res.message || `${res.taggedCount || 0} faixas atualizadas!`);
            closeTaggerModal();
          } else {
            showToast('Auto-Tagger', res?.message || 'Erro ao gravar tags na pasta.');
          }
        }
        btn.disabled = false;
        btn.textContent = '✅ Aplicar Tags & Capa';
      }));
    }
  }

  function parseSyncedLrc(lrcText) {
    const lines = [];
    for (const raw of (lrcText || '').split(/\r?\n/)) {
      const m = raw.match(/^\[(\d{1,2}):(\d{2}(?:\.\d{1,3})?)\]\s*(.*)$/);
      if (m) {
        const sec = Number(m[1]) * 60 + Number(m[2]);
        lines.push({ sec, text: m[3] || '♪' });
      }
    }
    return lines;
  }

  function updateActiveLyricLine(posSec) {
    if (!audioState.lyrics.isSynced || !audioState.lyrics.lines.length) return;
    let activeIdx = -1;
    for (let i = 0; i < audioState.lyrics.lines.length; i++) {
      if (posSec >= audioState.lyrics.lines[i].sec - 0.35) activeIdx = i;
      else break;
    }
    const nodes = document.querySelectorAll('#lyrics-body .lyrics-line');
    nodes.forEach((n, idx) => {
      const on = idx === activeIdx;
      n.classList.toggle('active', on);
      if (on && n.dataset.scrolled !== '1') {
        n.dataset.scrolled = '1';
        n.scrollIntoView({ behavior: 'smooth', block: 'center' });
      } else if (!on) {
        n.dataset.scrolled = '0';
      }
    });
  }

  async function openLyricsModal(artist, title, album = '', durationSec = 0) {
    const modal = $('#lyrics-modal');
    const headTitle = $('#lyrics-head-title');
    const headSub = $('#lyrics-head-sub');
    const artIn = $('#lyrics-artist-in');
    const titIn = $('#lyrics-title-in');
    const body = $('#lyrics-body');
    if (!modal || !body) return;

    if (artIn) artIn.value = artist || '';
    if (titIn) titIn.value = title || '';
    if (headTitle) headTitle.textContent = `🎤 ${title || 'Letra da Música'}`;
    if (headSub) headSub.textContent = [artist, album].filter(Boolean).join(' · ') || 'LRCLIB (Letras Sincronizadas)';
    body.textContent = '🔎 Buscando letra na LRCLIB...';
    audioState.lyrics = { lines: [], isSynced: false };
    modal.classList.remove('hidden');

    if (!title) {
      body.textContent = 'Digite o artista e o nome da música acima e clique em 🔍 Buscar.';
      return;
    }

    const r = await invoke('lyrics:fetch', { artist: artist || '', title, album: album || '', durationSec: durationSec || 0 });
    const lyr = r?.lyrics;
    if (!r?.ok || !lyr?.found) {
      body.textContent = `Letra não encontrada automaticamente para "${artist ? `${artist} - ` : ''}${title}".\n\nDica: remova parênteses como "(Remastered)" ou "(Live)" no campo acima e clique em 🔍 Buscar.`;
      return;
    }

    if (headTitle) headTitle.textContent = `🎤 ${lyr.title || title}`;
    if (headSub) headSub.textContent = `${lyr.artist || artist || ''}${lyr.album ? ` · ${lyr.album}` : ''} · Fonte: ${lyr.source || 'LRCLIB'}`;
    if (lyr.instrumental) {
      body.textContent = '🎼 Faixa Instrumental (sem vocal).';
      return;
    }
    if (lyr.syncedLyrics) {
      const parsed = parseSyncedLrc(lyr.syncedLyrics);
      if (parsed.length) {
        audioState.lyrics = { lines: parsed, isSynced: true };
        body.innerHTML = parsed.map((ln) => `<div class="lyrics-line">${escapeHtml(ln.text)}</div>`).join('');
        return;
      }
    }
    body.textContent = lyr.plainLyrics || 'Letra indisponível.';
  }

  function closeLyricsModal() {
    $('#lyrics-modal')?.classList.add('hidden');
  }

  async function renderAudioTabView() {
    renderAudioServicesGrid();
    syncAudioOverlayUi();
    if (!audioState.cd) {
      const rc = await invoke('audiocd:state');
      if (rc?.audioCd) audioState.cd = rc.audioCd;
    }
    renderAudioCdView();
    if (!audioState.local) {
      const r = await invoke('local-audio:state');
      if (r?.localAudio) audioState.local = r.localAudio;
    }
    renderLocalAudioView();
  }

  // ═══════════════════ MULTIMÍDIA & IPTV CONTROLLER (XTREAM + M3U8 + PIP) ═══════════════════
  const mmState = {
    overview: null,
    loadingList: false,
    proxyBase: '',
    subTab: 'streamings',
    category: 'all',
    catSearch: '',
    search: '',
    iptvFormType: 'xtream',
    hlsInstance: null,
    mpegtsInstance: null,
    currentStream: null,
    currentMode: 'hls',
    progressTimer: null,
    seriesData: null,
    activeSeason: 1
  };

  async function loadMultimediaOverview(autoConnect = false) {
    renderMultimediaView();
    if (!mmState.scannedLogins) {
      mmState.scannedLogins = true;
      invoke('streaming:scan-logins').then((sr) => {
        const logins = sr?.logins;
        if (!logins || typeof logins !== 'object') return;
        const map = loadServiceLogins();
        let changed = false;
        Object.keys(logins).forEach((k) => {
          if (logins[k] && !map[k]) { map[k] = true; changed = true; }
        });
        if (changed) {
          try { localStorage.setItem(getServiceLoginsKey(), JSON.stringify(map)); } catch {}
          renderStreamingsView();
          renderAudioServicesGrid();
        }
      }).catch(() => {});
    }
    const res = await invoke('iptv:overview');
    if (res && res.streamProxyBase) mmState.proxyBase = res.streamProxyBase.replace(/\/+$/, '');
    if (res && res.ok && res.overview) {
      mmState.overview = res.overview;
      renderMultimediaView();
      if (autoConnect && res.overview.sources?.length && !res.overview.loaded && !mmState.loadingList) {
        mmState.loadingList = true;
        renderMultimediaView();
        invoke('iptv:load', { sourceId: res.overview.activeSourceId }).then((lr) => {
          mmState.loadingList = false;
          if (lr && lr.overview) {
            mmState.overview = lr.overview;
            if (state.activeTab === 'multimidia') renderMultimediaView();
          }
        }).catch(() => { mmState.loadingList = false; renderMultimediaView(); });
      }
    }
  }

  function renderMultimediaView() {
    const ov = mmState.overview;
    const sel = $('#mm-source-select');
    if (sel && ov) {
      const srcs = ov.sources || [];
      sel.innerHTML = srcs.length
        ? srcs.map((s) => `<option value="${escapeHtml(s.id)}" ${s.id === ov.activeSourceId ? 'selected' : ''}>${escapeHtml(s.name)} (${s.type.toUpperCase()})</option>`).join('')
        : `<option value="">Nenhuma lista IPTV</option>`;
    }

    const hasSearch = !!(mmState.search && mmState.search.trim());
    if (mmState.subTab === 'inicio') mmState.subTab = 'iptv';

    const hideAll = () => {
      $('#mm-empty')?.classList.add('hidden');
      $('#mm-loading')?.classList.add('hidden');
      $('#mm-home-view')?.classList.add('hidden');
      $('#mm-browse-view')?.classList.add('hidden');
      $('#mm-mylist-view')?.classList.add('hidden');
      $('#mm-streamings-view')?.classList.add('hidden');
      $('#mm-audio-view')?.classList.add('hidden');
    };

    if (mmState.subTab === 'streamings' && !hasSearch) {
      hideAll();
      $('#mm-streamings-view')?.classList.remove('hidden');
      renderStreamingsView();
      return;
    }

    if (mmState.subTab === 'audio' && !hasSearch) {
      hideAll();
      $('#mm-audio-view')?.classList.remove('hidden');
      renderAudioTabView();
      return;
    }

    hideAll();
    const hasSources = !!(ov?.sources?.length);
    const hasData = ov && ((ov.counts?.live || 0) + (ov.counts?.movies || 0) + (ov.counts?.series || 0) > 0);

    if (!hasData && (mmState.loadingList || (hasSources && !ov?.loaded))) {
      $('#mm-loading')?.classList.remove('hidden');
      const activeSrc = (ov?.sources || []).find((s) => s.id === ov?.activeSourceId);
      if ($('#mm-loading-sub') && activeSrc)
        $('#mm-loading-sub').textContent = `Carregando automaticamente "${activeSrc.name}" (${activeSrc.type.toUpperCase()})...`;
      if (!mmState.loadingList && hasSources) loadMultimediaOverview(true);
      return;
    }

    if (!hasData) {
      $('#mm-empty')?.classList.remove('hidden');
      return;
    }

    if (mmState.subTab === 'iptv' && !hasSearch) {
      $('#mm-home-view')?.classList.remove('hidden');
      renderMultimediaHome(ov);
      return;
    }

    if (mmState.subTab === 'mylist' && !hasSearch) {
      $('#mm-mylist-view')?.classList.remove('hidden');
      renderMultimediaMyList(ov);
      return;
    }

    $('#mm-browse-view')?.classList.remove('hidden');
    renderMultimediaBrowse();
  }

  function renderMultimediaHome(ov) {
    const mySet = new Set(ov.myListIds || []);

    // 1. Hero Showcase Strip
    const heroStrip = $('#mm-hero-strip');
    const featured = ov.featured || [];
    heroStrip.innerHTML = featured.map((item, i) => `
      <div class="mm-hero-card" data-hero-idx="${i}">
        ${item.backdropUrl || item.posterUrl ? `<img src="${escapeHtml(item.backdropUrl || item.posterUrl)}" alt="${escapeHtml(item.title)}" loading="lazy" />` : ''}
        <div class="mm-hero-grad">
          <div>
            <div class="mm-hero-meta">
              ${item.rating ? `<span class="star">★ ${escapeHtml(item.rating)}</span>` : ''}
              ${item.year ? `<span>${escapeHtml(item.year)}</span>` : ''}
              <span>${item.kind === 'series' ? 'Série' : (item.kind === 'live' ? 'Ao Vivo' : 'Filme')}</span>
            </div>
            <div class="mm-hero-title">${escapeHtml(item.title)}</div>
          </div>
          <div class="mm-hero-btns">
            <button class="mm-play-green" data-h-play="${i}" title="Assistir agora">▶</button>
            <button class="mm-icon-round" data-h-pip="${i}" title="Assistir em PIP por cima dos jogos">🪟</button>
            <button class="mm-icon-round ${mySet.has(item.id) ? 'saved' : ''}" data-h-save="${i}" title="Minha lista">🔖</button>
          </div>
        </div>
      </div>
    `).join('');

    heroStrip.querySelectorAll('[data-h-play]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation(); openMediaItem(featured[Number(b.dataset.hPlay)], false);
    }));
    heroStrip.querySelectorAll('[data-h-pip]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation(); openMediaItem(featured[Number(b.dataset.hPip)], true);
    }));
    heroStrip.querySelectorAll('[data-h-save]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation(); toggleIptvMyList(featured[Number(b.dataset.hSave)].id);
    }));
    heroStrip.querySelectorAll('.mm-hero-card').forEach((c) => c.addEventListener('click', () => {
      openMediaItem(featured[Number(c.dataset.heroIdx)], false);
    }));

    // 2. Continuar assistindo
    const contList = ov.continueWatching || [];
    $('#mm-continue-sec')?.classList.toggle('hidden', !contList.length);
    const contRow = $('#mm-continue-row');
    contRow.innerHTML = contList.map((c, i) => {
      const pct = c.durationSec > 10 ? Math.min(100, Math.round((c.positionSec / c.durationSec) * 100)) : 28;
      const remMin = c.durationSec > c.positionSec ? `${Math.max(1, Math.round((c.durationSec - c.positionSec) / 60))} min restantes` : 'Ao vivo / Retomar';
      return `
        <div class="mm-cont-card" data-cont-idx="${i}">
          <div class="mm-cont-thumb">
            ${c.posterUrl ? `<img src="${escapeHtml(c.posterUrl)}" alt="${escapeHtml(c.title)}" loading="lazy" />` : ''}
            <button class="mm-cont-pip-btn" data-cont-pip="${i}" title="Retomar em PIP">🪟 PIP</button>
            <div class="mm-cont-bar"><div class="mm-cont-bar-fill" style="width:${pct}%"></div></div>
          </div>
          <div class="mm-cont-title">${escapeHtml(c.title)}</div>
          <div class="mm-cont-sub">${escapeHtml(c.subTitle ? `${c.subTitle} · ${remMin}` : remMin)}</div>
        </div>
      `;
    }).join('');

    contRow.querySelectorAll('.mm-cont-card').forEach((card) => card.addEventListener('click', () => {
      const c = contList[Number(card.dataset.contIdx)];
      openIptvPlayer({ id: c.itemId, title: c.title, kind: c.kind, posterUrl: c.posterUrl, streamUrl: c.streamUrl }, c.positionSec || 0);
    }));
    contRow.querySelectorAll('[data-cont-pip]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      const c = contList[Number(b.dataset.contPip)];
      invoke('pip:open-stream', { id: c.itemId, title: c.title, kind: c.kind, poster: c.posterUrl || '', url: c.streamUrl, pos: c.positionSec || 0 });
    }));

    // 3. Top 10 Filmes & Top 10 Séries
    const renderTop10 = (secSel, rowSel, countSel, list, labelSuffix) => {
      $(secSel)?.classList.toggle('hidden', !list.length);
      if ($(countSel)) $(countSel).textContent = labelSuffix;
      const row = $(rowSel);
      row.innerHTML = list.map((item, idx) => `
        <div class="mm-poster-card" data-t10-idx="${idx}">
          <div class="mm-poster-box">
            ${item.posterUrl ? `<img src="${escapeHtml(item.posterUrl)}" alt="${escapeHtml(item.title)}" loading="lazy" />` : `<div style="padding:14px;font-weight:800;">${escapeHtml(item.title)}</div>`}
            <span class="mm-rank-num">${String(idx + 1).padStart(2, '0')}</span>
            <div class="mm-poster-actions">
              <button class="mm-icon-round" data-t10-pip="${idx}" title="Abrir em PIP">🪟</button>
              <button class="mm-icon-round ${mySet.has(item.id) ? 'saved' : ''}" data-t10-save="${idx}" title="Minha lista">🔖</button>
            </div>
          </div>
          <div class="mm-poster-title">${escapeHtml(item.title)}</div>
          <div class="mm-poster-meta">
            <span>${escapeHtml(item.year || item.category || '')}</span>
            ${item.rating ? `<span style="color:#fbbf24;">★ ${escapeHtml(item.rating)}</span>` : ''}
          </div>
        </div>
      `).join('');

      row.querySelectorAll('.mm-poster-card').forEach((el) => el.addEventListener('click', () => openMediaItem(list[Number(el.dataset.t10Idx)], false)));
      row.querySelectorAll('[data-t10-pip]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); openMediaItem(list[Number(b.dataset.t10Pip)], true); }));
      row.querySelectorAll('[data-t10-save]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); toggleIptvMyList(list[Number(b.dataset.t10Save)].id); }));
    };

    renderTop10('#mm-top-movies-sec', '#mm-top-movies-row', '#mm-movies-total', ov.topMovies || [], `${ov.counts?.movies || 0} filmes`);
    renderTop10('#mm-top-series-sec', '#mm-top-series-row', '#mm-series-total', ov.topSeries || [], `${ov.counts?.series || 0} séries`);

    // 4. Live TV Highlights
    const lives = ov.liveHighlights || [];
    $('#mm-live-sec')?.classList.toggle('hidden', !lives.length);
    if ($('#mm-live-total')) $('#mm-live-total').textContent = `${ov.counts?.live || 0} canais`;
    const liveRow = $('#mm-live-row');
    liveRow.innerHTML = lives.map((item, i) => `
      <div class="mm-cont-card" data-lv-idx="${i}">
        <div class="mm-cont-thumb" style="display:flex;align-items:center;justify-content:center;padding:12px;">
          ${item.posterUrl ? `<img src="${escapeHtml(item.posterUrl)}" alt="${escapeHtml(item.title)}" style="object-fit:contain;padding:10px;" loading="lazy" />` : `<strong>📡 ${escapeHtml(item.title)}</strong>`}
          <button class="mm-cont-pip-btn" data-lv-pip="${i}">🪟 PIP</button>
        </div>
        <div class="mm-cont-title">${escapeHtml(item.title)}</div>
        <div class="mm-cont-sub">${escapeHtml(item.category || 'Ao vivo')}</div>
      </div>
    `).join('');
    liveRow.querySelectorAll('.mm-cont-card').forEach((c) => c.addEventListener('click', () => openMediaItem(lives[Number(c.dataset.lvIdx)], false)));
    liveRow.querySelectorAll('[data-lv-pip]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); openMediaItem(lives[Number(b.dataset.lvPip)], true); }));
  }

  function renderMultimediaMyList(ov) {
    const box = $('#mm-mylist-view');
    if (!box) return;
    const grp = ov?.myListGrouped || { live: [], movie: [], series: [] };
    const sections = [
      { key: 'live',   title: '📡 Ao vivo', items: grp.live || [] },
      { key: 'movie',  title: '🎬 Filmes',  items: grp.movie || [] },
      { key: 'series', title: '📺 Séries',  items: grp.series || [] }
    ];
    const total = sections.reduce((acc, s) => acc + s.items.length, 0);

    if (!total) {
      box.innerHTML = `<div class="mm-empty"><h2>🔖 Sua Minha Lista está vazia</h2><p>Clique na estrela <strong>★</strong> em qualquer canal <strong>Ao vivo</strong>, <strong>Filme</strong> ou <strong>Série</strong> para salvá-lo nos seus favoritos!</p></div>`;
      return;
    }

    box.innerHTML = sections.map((sec) => {
      if (!sec.items.length) return '';
      const isLive = sec.key === 'live';
      return `
        <section class="mm-section">
          <div class="mm-sec-head">
            <h3>${sec.title}</h3>
            <span class="meta-chip">${sec.items.length} favorito${sec.items.length === 1 ? '' : 's'}</span>
          </div>
          <div class="${isLive ? 'iptv-live-list' : 'mm-browse-grid'}">
            ${sec.items.map((item, idx) => isLive ? `
              <div class="iptv-live-row" data-ml-sec="${sec.key}" data-ml-idx="${idx}">
                <div class="iptv-live-logo">
                  ${item.posterUrl ? `<img src="${escapeHtml(item.posterUrl)}" alt="" loading="lazy" />` : `<span>${escapeHtml((item.title || 'TV').slice(0, 3).toUpperCase())}</span>`}
                </div>
                <div class="iptv-live-info">
                  <strong>${escapeHtml(item.title)}</strong>
                  <small>${escapeHtml(item.category || 'Ao vivo')}</small>
                </div>
                <div class="iptv-live-acts">
                  <button class="iptv-star-btn saved" data-ml-fav="${escapeHtml(item.id)}" title="Remover dos favoritos">★</button>
                  <button class="btn-ghost compact" data-ml-pip-sec="${sec.key}" data-ml-pip-idx="${idx}" title="Abrir em PIP">🪟 PIP</button>
                  <button class="btn-primary compact" data-ml-play-sec="${sec.key}" data-ml-play-idx="${idx}">▶ Assistir</button>
                </div>
              </div>
            ` : `
              <div class="mm-poster-card" style="width:100%;" data-ml-sec="${sec.key}" data-ml-idx="${idx}">
                <div class="mm-poster-box" style="width:100%;height:232px;">
                  ${item.posterUrl
                    ? `<img src="${escapeHtml(item.posterUrl)}" alt="${escapeHtml(item.title)}" loading="lazy" />`
                    : `<div style="padding:14px;font-weight:800;display:flex;align-items:center;justify-content:center;height:100%;text-align:center;">${escapeHtml(item.title)}</div>`}
                  <div class="mm-poster-actions">
                    <button class="mm-icon-round" data-ml-pip-sec="${sec.key}" data-ml-pip-idx="${idx}" title="Abrir em PIP">🪟</button>
                    <button class="mm-icon-round saved" data-ml-fav="${escapeHtml(item.id)}" title="Remover dos favoritos">★</button>
                  </div>
                </div>
                <div class="mm-poster-title">${escapeHtml(item.title)}</div>
                <div class="mm-poster-meta"><span>${escapeHtml(item.category || '')}</span>${item.rating ? `<span style="color:#fbbf24;">★ ${escapeHtml(item.rating)}</span>` : ''}</div>
              </div>
            `).join('')}
          </div>
        </section>
      `;
    }).join('');

    const findItem = (secKey, idx) => (grp[secKey] || [])[Number(idx)];
    box.querySelectorAll('[data-ml-sec]').forEach((el) => el.addEventListener('click', (e) => {
      if (e.target.closest('button')) return;
      openMediaItem(findItem(el.dataset.mlSec, el.dataset.mlIdx), false);
    }));
    box.querySelectorAll('[data-ml-play-sec]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      openMediaItem(findItem(b.dataset.mlPlaySec, b.dataset.mlPlayIdx), false);
    }));
    box.querySelectorAll('[data-ml-pip-sec]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      openMediaItem(findItem(b.dataset.mlPipSec, b.dataset.mlPipIdx), true);
    }));
    box.querySelectorAll('[data-ml-fav]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      toggleIptvMyList(b.dataset.mlFav);
    }));
  }

  async function renderMultimediaBrowse() {
    const ov = mmState.overview;
    const kind = (mmState.subTab === 'iptv' || mmState.subTab === 'streamings' || mmState.subTab === 'audio') ? 'all' : mmState.subTab;
    const rawCats = kind === 'live' ? (ov?.categories?.live || [])
                  : kind === 'movie' ? (ov?.categories?.movie || [])
                  : kind === 'series' ? (ov?.categories?.series || []) : [];

    // Normalize both {name, count} and plain string formats
    const allCats = rawCats.map((c) => typeof c === 'string' ? { name: c, count: '' } : c);
    const catFilter = (mmState.catSearch || '').trim().toLowerCase();
    const visibleCats = catFilter ? allCats.filter((c) => (c.name || '').toLowerCase().includes(catFilter)) : allCats;

    const totalKindCount = kind === 'live' ? (ov?.counts?.live || 0)
                         : kind === 'movie' ? (ov?.counts?.movies || 0)
                         : kind === 'series' ? (ov?.counts?.series || 0)
                         : ((ov?.counts?.live || 0) + (ov?.counts?.movies || 0) + (ov?.counts?.series || 0));
    const favCount = kind === 'live' ? (ov?.favCounts?.live || 0)
                   : kind === 'movie' ? (ov?.favCounts?.movie || 0)
                   : kind === 'series' ? (ov?.favCounts?.series || 0) : 0;
    const recCount = kind === 'live' ? (ov?.recentCounts?.live || 0)
                   : kind === 'movie' ? (ov?.recentCounts?.movie || 0)
                   : kind === 'series' ? (ov?.recentCounts?.series || 0) : 0;
    const allLabel = kind === 'live' ? 'Todos os canais' : (kind === 'movie' ? 'Todos os filmes' : (kind === 'series' ? 'Todas as séries' : 'Todos os títulos'));

    if ($('#mm-cat-total-badge')) $('#mm-cat-total-badge').textContent = `${allCats.length}`;

    const scBox = $('#mm-cat-shortcuts');
    if (scBox) {
      scBox.innerHTML = `
        <button class="iptv-cat-btn ${mmState.category === '__favorites__' ? 'active' : ''}" data-mm-cat="__favorites__">
          <span>★ Favoritos</span><strong>${favCount}</strong>
        </button>
        <button class="iptv-cat-btn ${mmState.category === '__recent__' ? 'active' : ''}" data-mm-cat="__recent__">
          <span>🕒 Recentes</span><strong>${recCount}</strong>
        </button>
        <button class="iptv-cat-btn ${mmState.category === 'all' ? 'active' : ''}" data-mm-cat="all">
          <span>⊞ ${allLabel}</span><strong>${totalKindCount}</strong>
        </button>
      `;
      scBox.querySelectorAll('[data-mm-cat]').forEach((b) => b.addEventListener('click', () => {
        mmState.category = b.dataset.mmCat;
        SFX.move();
        renderMultimediaBrowse();
      }));
    }

    const vertBox = $('#mm-cat-vertical');
    if (vertBox) {
      vertBox.innerHTML = visibleCats.length
        ? visibleCats.map((c) => `
            <button class="iptv-cat-btn ${mmState.category === c.name ? 'active' : ''}" data-mm-cat="${escapeHtml(c.name)}">
              <span>${escapeHtml(c.name)}</span>
              <strong>${c.count}</strong>
            </button>
          `).join('')
        : `<div class="la-folder-empty" style="padding:10px;">Nenhuma categoria encontrada.</div>`;

      vertBox.querySelectorAll('[data-mm-cat]').forEach((b) => b.addEventListener('click', () => {
        mmState.category = b.dataset.mmCat;
        SFX.move();
        renderMultimediaBrowse();
      }));
    }

    const titleTxt = mmState.category === '__favorites__' ? `★ Favoritos (${kind === 'live' ? 'Ao vivo' : kind === 'movie' ? 'Filmes' : 'Séries'})`
                   : mmState.category === '__recent__' ? '🕒 Assistidos Recentemente'
                   : mmState.category === 'all' ? allLabel : mmState.category;
    if ($('#mm-browse-title')) $('#mm-browse-title').textContent = titleTxt;

    const res = await invoke('iptv:query', { kind, category: mmState.category, search: mmState.search, limit: 250 });
    const items = res?.items || [];
    const mySet = new Set(ov?.myListIds || []);
    const grid = $('#mm-browse-grid');
    if ($('#mm-browse-count')) $('#mm-browse-count').textContent = `${items.length} exibidos`;

    if (!items.length) {
      grid.className = 'mm-browse-grid';
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1;">Nenhum título encontrado nesta divisão.</div>`;
      return;
    }

    // Media 1 style list rows for Live TV channels; rich Poster Grid for Movies & Series!
    if (kind === 'live') {
      grid.className = 'iptv-live-list';
      grid.innerHTML = items.map((item, idx) => `
        <div class="iptv-live-row" data-br-idx="${idx}">
          <div class="iptv-live-logo">
            ${item.posterUrl ? `<img src="${escapeHtml(item.posterUrl)}" alt="" loading="lazy" />` : `<span>${escapeHtml((item.title || 'TV').slice(0, 3).toUpperCase())}</span>`}
          </div>
          <div class="iptv-live-info">
            <strong>${escapeHtml(item.title)}</strong>
            <small>${escapeHtml(item.category || 'Ao vivo')}</small>
          </div>
          <div class="iptv-live-acts">
            <button class="iptv-star-btn ${mySet.has(item.id) ? 'saved' : ''}" data-br-save="${idx}" title="${mySet.has(item.id) ? 'Remover dos favoritos' : 'Adicionar aos favoritos'}">${mySet.has(item.id) ? '★' : '☆'}</button>
            <button class="btn-ghost compact" data-br-pip="${idx}" title="Abrir em PIP por cima dos jogos">🪟 PIP</button>
            <button class="btn-primary compact" data-br-play="${idx}">▶ Assistir</button>
          </div>
        </div>
      `).join('');

      grid.querySelectorAll('.iptv-live-row').forEach((el) => el.addEventListener('click', (e) => {
        if (e.target.closest('button')) return;
        openMediaItem(items[Number(el.dataset.brIdx)], false);
      }));
      grid.querySelectorAll('[data-br-play]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); openMediaItem(items[Number(b.dataset.brPlay)], false); }));
      grid.querySelectorAll('[data-br-pip]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); openMediaItem(items[Number(b.dataset.brPip)], true); }));
      grid.querySelectorAll('[data-br-save]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); toggleIptvMyList(items[Number(b.dataset.brSave)].id); }));
      return;
    }

    grid.className = 'mm-browse-grid';
    grid.innerHTML = items.map((item, idx) => `
      <div class="mm-poster-card" style="width:100%;" data-br-idx="${idx}">
        <div class="mm-poster-box" style="width:100%;height:232px;">
          ${item.posterUrl
            ? `<img src="${escapeHtml(item.posterUrl)}" alt="${escapeHtml(item.title)}" loading="lazy" />`
            : `<div style="padding:14px;font-weight:800;display:flex;align-items:center;justify-content:center;height:100%;text-align:center;">${escapeHtml(item.title)}</div>`}
          <div class="mm-poster-actions">
            <button class="mm-icon-round" data-br-pip="${idx}" title="Abrir em PIP">🪟</button>
            <button class="mm-icon-round ${mySet.has(item.id) ? 'saved' : ''}" data-br-save="${idx}" title="Favorito">${mySet.has(item.id) ? '★' : '☆'}</button>
          </div>
        </div>
        <div class="mm-poster-title">${escapeHtml(item.title)}</div>
        <div class="mm-poster-meta"><span>${escapeHtml(item.seasonCount > 0 ? `${item.seasonCount} temp · ${item.episodeCount} ep` : (item.category || ''))}</span>${item.rating ? `<span style="color:#fbbf24;">★ ${escapeHtml(item.rating)}</span>` : ''}</div>
      </div>
    `).join('');

    grid.querySelectorAll('.mm-poster-card').forEach((el) => el.addEventListener('click', () => openMediaItem(items[Number(el.dataset.brIdx)], false)));
    grid.querySelectorAll('[data-br-pip]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); openMediaItem(items[Number(b.dataset.brPip)], true); }));
    grid.querySelectorAll('[data-br-save]').forEach((b) => b.addEventListener('click', (e) => { e.stopPropagation(); toggleIptvMyList(items[Number(b.dataset.brSave)].id); }));
  }

  function openMediaItem(item, directPip) {
    if (!item) return;
    if (item.kind === 'series' && !item.streamUrl) {
      openIptvSeriesModal(item);
      return;
    }
    if (!item.streamUrl) {
      showToast('Stream indisponível', 'Este item não possui link direto de reprodução.');
      return;
    }
    if (directPip) {
      SFX.confirm();
      invoke('pip:open-stream', {
        id: item.id, title: item.title, kind: item.kind, poster: item.posterUrl || item.backdropUrl || '', url: item.streamUrl, pos: 0
      });
      showToast('Modo PIP ativado 🪟', `${item.title} flutuando por cima dos jogos!`);
    } else {
      openIptvPlayer(item, 0);
    }
  }

  async function toggleIptvMyList(itemId) {
    const res = await invoke('iptv:toggle-mylist', { id: itemId });
    if (res?.ok && res.overview) {
      mmState.overview = res.overview;
      SFX.confirm();
      showToast(res.added ? 'Salvo em Minha Lista 🔖' : 'Removido de Minha Lista', '');
      renderMultimediaView();
    }
  }

  function openIptvConfigModal() {
    renderIptvSourcesList();
    $('#iptv-config-modal')?.classList.remove('hidden');
    SFX.drawer();
  }

  function renderIptvSourcesList() {
    const list = $('#iptv-sources-list');
    const ov = mmState.overview;
    const srcs = ov?.sources || [];
    if (!srcs.length) {
      list.innerHTML = `<div class="empty-state">Nenhuma lista IPTV cadastrada ainda.</div>`;
      return;
    }
    list.innerHTML = srcs.map((s) => `
      <div class="iptv-source-row ${s.id === ov.activeSourceId ? 'active' : ''}">
        <div style="min-width:0;">
          <strong>${escapeHtml(s.name)}</strong>
          <div style="font-size:0.76rem;color:var(--muted);word-break:break-all;">${s.type.toUpperCase()} · ${escapeHtml(s.serverUrl)}</div>
        </div>
        <div style="display:flex;gap:8px;flex-shrink:0;">
          <button class="btn-ghost compact" data-src-load="${escapeHtml(s.id)}">Carregar</button>
          <button class="btn-ghost danger compact" data-src-del="${escapeHtml(s.id)}">✕</button>
        </div>
      </div>
    `).join('');

    list.querySelectorAll('[data-src-load]').forEach((b) => b.addEventListener('click', async () => {
      $('#iptv-form-status').textContent = 'Carregando lista...';
      const r = await invoke('iptv:load', { sourceId: b.dataset.srcLoad });
      $('#iptv-form-status').textContent = r?.message || '';
      if (r?.overview) mmState.overview = r.overview;
      renderIptvSourcesList();
      renderMultimediaView();
      if (r?.ok) { showToast('Lista IPTV carregada!', r.message); $('#iptv-config-modal')?.classList.add('hidden'); }
    }));

    list.querySelectorAll('[data-src-del]').forEach((b) => b.addEventListener('click', async () => {
      const r = await invoke('iptv:remove-source', { id: b.dataset.srcDel });
      if (r?.overview) mmState.overview = r.overview;
      renderIptvSourcesList();
      renderMultimediaView();
    }));
  }

  async function openIptvSeriesModal(seriesItem) {
    $('#ser-modal-title').textContent = seriesItem.title;
    $('#ser-modal-plot').textContent = seriesItem.plot || '';
    if ($('#ser-modal-meta')) {
      const parts = [];
      if (seriesItem.year) parts.push(seriesItem.year);
      if (seriesItem.seasonCount > 0) parts.push(`${seriesItem.seasonCount} temporada${seriesItem.seasonCount === 1 ? '' : 's'}`);
      if (seriesItem.category) parts.push(seriesItem.category);
      if (seriesItem.rating) parts.push(`★ ${seriesItem.rating}`);
      $('#ser-modal-meta').textContent = parts.join(' · ');
    }
    const updateSerFavBtn = () => {
      const favBtn = $('#btn-ser-fav');
      if (!favBtn) return;
      const saved = (mmState.overview?.myListIds || []).includes(seriesItem.id);
      favBtn.textContent = saved ? '★ Nos Favoritos' : '☆ Favorito';
      favBtn.classList.toggle('active', saved);
    };
    updateSerFavBtn();
    const favBtn = $('#btn-ser-fav');
    if (favBtn) {
      favBtn.onclick = async () => {
        await toggleIptvMyList(seriesItem.id);
        updateSerFavBtn();
      };
    }

    $('#ser-seasons-bar').innerHTML = '';
    $('#ser-episodes-list').innerHTML = `<div class="empty-state">Carregando temporadas e episódios...</div>`;
    $('#iptv-series-modal')?.classList.remove('hidden');
    SFX.drawer();

    const res = await invoke('iptv:series-info', { streamId: seriesItem.streamId });
    if (!res?.ok || !(res.episodes || []).length) {
      $('#ser-episodes-list').innerHTML = `<div class="empty-state">${escapeHtml(res?.error || 'Nenhum episódio encontrado.')}</div>`;
      return;
    }

    if (res.plot) $('#ser-modal-plot').textContent = res.plot;
    mmState.seriesData = { item: seriesItem, episodes: res.episodes };
    const seasons = [...new Set(res.episodes.map((e) => e.season))].sort((a, b) => a - b);

    if ($('#ser-modal-meta')) {
      const parts = [];
      if (seriesItem.year) parts.push(seriesItem.year);
      parts.push(`${seasons.length} temporada${seasons.length === 1 ? '' : 's'}`);
      if (seriesItem.category) parts.push(seriesItem.category);
      if (seriesItem.rating) parts.push(`★ ${seriesItem.rating}`);
      $('#ser-modal-meta').textContent = parts.join(' · ');
    }
    if ($('#ser-ep-total-badge')) {
      $('#ser-ep-total-badge').textContent = `${res.episodes.length} episódio${res.episodes.length === 1 ? '' : 's'}`;
    }

    // Green Play button starts/resumes last watched episode or T1:E1!
    const playFirstBtn = $('#btn-ser-play-first');
    if (playFirstBtn) {
      const contMatch = (mmState.overview?.continueWatching || []).find((c) => res.episodes.some((ep) => ep.id === c.itemId));
      playFirstBtn.textContent = contMatch ? `▶ Continuar (${contMatch.subTitle || 'Episódio'})` : '▶ Assistir';
      playFirstBtn.onclick = () => {
        $('#iptv-series-modal')?.classList.add('hidden');
        if (contMatch) {
          openIptvPlayer({
            id: contMatch.itemId, title: contMatch.title, subTitle: contMatch.subTitle,
            kind: 'series', posterUrl: contMatch.posterUrl, streamUrl: contMatch.streamUrl
          }, contMatch.positionSec || 0);
        } else {
          const ep = res.episodes[0];
          openIptvPlayer({
            id: ep.id, title: `${seriesItem.title} · T${ep.season}:E${ep.episodeNum}`, subTitle: `T${ep.season}:E${ep.episodeNum}`,
            kind: 'series', posterUrl: ep.thumbUrl || seriesItem.posterUrl, streamUrl: ep.streamUrl
          }, 0);
        }
      };
    }

    mmState.activeSeason = seasons[0] || 1;
    renderSeriesEpisodes(seasons);
  }

  function renderSeriesEpisodes(seasons) {
    const sBar = $('#ser-seasons-bar');
    sBar.innerHTML = seasons.map((s) => `<button class="ser-season-pill ${mmState.activeSeason === s ? 'active' : ''}" data-sea="${s}">T${s}</button>`).join('');
    sBar.querySelectorAll('[data-sea]').forEach((b) => b.addEventListener('click', () => {
      mmState.activeSeason = Number(b.dataset.sea);
      SFX.move();
      renderSeriesEpisodes(seasons);
    }));

    const eps = (mmState.seriesData?.episodes || []).filter((e) => e.season === mmState.activeSeason);
    const parent = mmState.seriesData.item;
    const list = $('#ser-episodes-list');
    list.innerHTML = eps.map((ep, i) => `
      <div class="ser-ep-row" data-ep-row="${i}">
        <div class="ser-ep-thumb">
          ${ep.thumbUrl || parent.posterUrl ? `<img src="${escapeHtml(ep.thumbUrl || parent.posterUrl)}" alt="" loading="lazy" />` : `<span>T${ep.season}:E${ep.episodeNum}</span>`}
          <span class="ser-ep-play-ico">▶</span>
        </div>
        <div class="ser-ep-info">
          <strong>${ep.episodeNum || (i + 1)}. ${escapeHtml(ep.title)}</strong>
          <small>Temporada ${ep.season} · Episódio ${ep.episodeNum || (i + 1)}${ep.duration ? ` · ${escapeHtml(ep.duration)}` : ''}</small>
        </div>
        <div class="ser-ep-acts">
          <button class="btn-ghost compact" data-ep-pip="${i}" title="Assistir episódio em PIP">🪟 PIP</button>
          <button class="btn-primary compact" data-ep-play="${i}">▶ Assistir</button>
        </div>
      </div>
    `).join('');

    list.querySelectorAll('.ser-ep-row').forEach((row) => row.addEventListener('click', (e) => {
      if (e.target.closest('button')) return;
      const ep = eps[Number(row.dataset.epRow)];
      $('#iptv-series-modal')?.classList.add('hidden');
      openIptvPlayer({
        id: ep.id, title: `${parent.title} · T${ep.season}:E${ep.episodeNum}`, subTitle: `T${ep.season}:E${ep.episodeNum}`,
        kind: 'series', posterUrl: ep.thumbUrl || parent.posterUrl, streamUrl: ep.streamUrl
      }, 0);
    }));
    list.querySelectorAll('[data-ep-play]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      const ep = eps[Number(b.dataset.epPlay)];
      $('#iptv-series-modal')?.classList.add('hidden');
      openIptvPlayer({
        id: ep.id, title: `${parent.title} · T${ep.season}:E${ep.episodeNum}`, subTitle: `T${ep.season}:E${ep.episodeNum}`,
        kind: 'series', posterUrl: ep.thumbUrl || parent.posterUrl, streamUrl: ep.streamUrl
      }, 0);
    }));
    list.querySelectorAll('[data-ep-pip]').forEach((b) => b.addEventListener('click', (e) => {
      e.stopPropagation();
      const ep = eps[Number(b.dataset.epPip)];
      $('#iptv-series-modal')?.classList.add('hidden');
      invoke('pip:open-stream', {
        id: ep.id, title: `${parent.title} T${ep.season}:E${ep.episodeNum}`, kind: 'series',
        poster: ep.thumbUrl || parent.posterUrl || '', url: ep.streamUrl, pos: 0
      });
      showToast('Episódio em PIP 🪟', `${parent.title} T${ep.season}:E${ep.episodeNum}`);
    }));
  }

  function proxifyStreamUrl(rawUrl) {
    if (!rawUrl || !mmState.proxyBase || rawUrl.startsWith(mmState.proxyBase)) return rawUrl;
    return `${mmState.proxyBase}/proxy?u=${encodeURIComponent(rawUrl)}`;
  }

  function startMpegTsInModal(video, rawUrl, kind, st) {
    if (!(window.mpegts && window.mpegts.isSupported())) return false;
    try {
      mmState.currentMode = 'ts';
      st.textContent = `Carregando MPEG-TS: ${mmState.currentStream?.title || ''}...`;
      st.classList.remove('hidden');
      const player = window.mpegts.createPlayer(
        { type: 'mpegts', isLive: kind === 'live', url: proxifyStreamUrl(rawUrl) },
        { enableWorker: true, stashInitialSize: 128 * 1024 }
      );
      mmState.mpegtsInstance = player;
      player.attachMediaElement(video);
      player.load();
      player.play().catch(() => {});
      player.on(window.mpegts.Events.ERROR, (errType, errDetail) => {
        try { player.destroy(); } catch {}
        mmState.mpegtsInstance = null;
        video.src = proxifyStreamUrl(rawUrl);
        video.play().catch(() => {
          st.textContent = `Canal offline ou codec H.265/AC-3 (${errDetail || errType || 'erro'}). Use "🎬 VLC" acima.`;
          st.classList.remove('hidden');
        });
      });
      return true;
    } catch {
      return false;
    }
  }

  function openIptvPlayer(item, startPos = 0, forceMode = null) {
    closeIptvPlayer();
    mmState.currentStream = item;
    const modal = $('#iptv-player-modal');
    const video = $('#iptv-video');
    const st = $('#ip-status');

    $('#ip-badge').textContent = item.kind === 'live' ? 'AO VIVO' : (item.kind === 'series' ? 'SÉRIE' : 'FILME');
    $('#ip-title').textContent = item.title;
    st.textContent = `Conectando via proxy local LUME: ${item.title}...`;
    st.classList.remove('hidden');
    modal.classList.remove('hidden');

    const ipVol = $('#ip-vol');
    if (ipVol) video.volume = Math.max(0, Math.min(1, Number(ipVol.value || 85) / 100));

    video.onplaying = () => st.classList.add('hidden');
    video.onwaiting = () => {
      if (mmState.currentStream) {
        st.textContent = `Carregando buffer: ${item.title}...`;
        st.classList.remove('hidden');
      }
    };
    video.oncanplay = () => {
      if (startPos > 5 && Number.isFinite(video.duration) && startPos < video.duration - 15 && !video.dataset.seeked) {
        video.dataset.seeked = '1';
        video.currentTime = startPos;
      }
      video.play().catch(() => {});
    };
    delete video.dataset.seeked;

    const rawUrl = item.streamUrl || '';
    const pUrl = proxifyStreamUrl(rawUrl);
    const isTs = forceMode === 'ts' || (forceMode !== 'hls' && /\.ts(\?|$)/i.test(rawUrl));
    const isHls = forceMode === 'hls' || (forceMode !== 'ts' && (/\.m3u8(\?|$)/i.test(rawUrl) || (item.kind === 'live' && !isTs && !/\.(mp4|mkv|webm)(\?|$)/i.test(rawUrl))));

    if (isTs) {
      const tsUrl = rawUrl.replace(/\.m3u8(\?|$)/i, '.ts$1');
      if (!startMpegTsInModal(video, tsUrl, item.kind, st)) {
        video.src = proxifyStreamUrl(tsUrl);
        video.play().catch(() => { st.textContent = 'Erro ao iniciar TS. Tente ↻ TS/HLS ou 🎬 VLC.'; st.classList.remove('hidden'); });
      }
    } else if (isHls && window.Hls && window.Hls.isSupported()) {
      mmState.currentMode = 'hls';
      const hls = new window.Hls({
        enableWorker: true,
        lowLatencyMode: false,
        backBufferLength: 30,
        maxBufferLength: 30,
        liveSyncDurationCount: 3,
        manifestLoadingTimeOut: 15000,
        fragLoadingTimeOut: 20000
      });
      mmState.hlsInstance = hls;
      hls.loadSource(pUrl);
      hls.attachMedia(video);
      hls.on(window.Hls.Events.MANIFEST_PARSED, () => {
        st.textContent = `Playlist carregada · iniciando vídeo (${item.title})...`;
        video.play().catch(() => {});
      });
      hls.on(window.Hls.Events.ERROR, (_, data) => {
        if (data.fatal) {
          const code = data.response?.code ? ` HTTP ${data.response.code}` : '';
          const errMsg = `${data.details || data.type || 'erro'}${code}`;
          hls.destroy();
          mmState.hlsInstance = null;
          if (forceMode === 'hls') {
            st.textContent = `Falha HLS (${errMsg}). Tente "↻ TS/HLS" ou "🎬 VLC".`;
            st.classList.remove('hidden');
            return;
          }
          const tsUrl = rawUrl.replace(/\.m3u8(\?|$)/i, '.ts$1');
          if (!startMpegTsInModal(video, tsUrl, item.kind, st)) {
            video.src = pUrl;
            video.play().catch(() => { st.textContent = `Falha ao abrir (${errMsg}). Tente 🎬 VLC.`; st.classList.remove('hidden'); });
          }
        }
      });
    } else {
      mmState.currentMode = 'native';
      video.src = pUrl;
      video.play().catch(() => {
        if (!startMpegTsInModal(video, rawUrl, item.kind, st)) {
          st.textContent = 'Não foi possível abrir este stream. Tente "🎬 VLC".';
          st.classList.remove('hidden');
        }
      });
    }

    mmState.progressTimer = setInterval(() => {
      if (!mmState.currentStream || video.paused) return;
      const pos = Number.isFinite(video.currentTime) ? video.currentTime : 0;
      const dur = Number.isFinite(video.duration) ? video.duration : 0;
      if (pos < 3) return;
      invoke('iptv:save-progress', {
        itemId: item.id, title: item.title, subTitle: item.subTitle || '', kind: item.kind,
        posterUrl: item.posterUrl || item.backdropUrl || '', streamUrl: item.streamUrl,
        positionSec: pos, durationSec: dur
      }).then((r) => { if (r?.overview) mmState.overview = r.overview; });
    }, 8000);
  }

  function closeIptvPlayer() {
    // Save exact resume position immediately on close so "Continuar assistindo" always picks up where you left off!
    const v = $('#iptv-video');
    const cur = mmState.currentStream;
    if (v && cur && cur.streamUrl && v.currentTime > 3) {
      invoke('iptv:save-progress', {
        itemId: cur.id, title: cur.title, subTitle: cur.subTitle || '', kind: cur.kind,
        posterUrl: cur.posterUrl || cur.backdropUrl || '', streamUrl: cur.streamUrl,
        positionSec: v.currentTime || 0, durationSec: isFinite(v.duration) ? v.duration : 0
      }).then((r) => {
        if (r?.overview) {
          mmState.overview = r.overview;
          if (state.activeTab === 'multimidia' && mmState.subTab === 'iptv') renderMultimediaHome(r.overview);
        }
      });
    }
    clearInterval(mmState.progressTimer);
    mmState.progressTimer = null;
    if (mmState.hlsInstance) { try { mmState.hlsInstance.destroy(); } catch {} mmState.hlsInstance = null; }
    if (mmState.mpegtsInstance) { try { mmState.mpegtsInstance.destroy(); } catch {} mmState.mpegtsInstance = null; }
    const video = $('#iptv-video');
    if (video) { video.pause(); video.removeAttribute('src'); video.load(); }
    $('#iptv-player-modal')?.classList.add('hidden');
    mmState.currentStream = null;
  }

  // Native Events from C# Host
  onEvent('hotkey:skin', () => cycleSkin());
  onEvent('hotkey:fps', () => toggleFpsHotkey());
  onEvent('hotkey:fps-style', () => toggleBenchmarksStyleHotkey());
  onEvent('hotkey:player', () => toggleMusicPlayerMinimized());
  onEvent('hotkey:media', (d) => d?.action && triggerMediaHotkey(d.action, true));
  onEvent('media:update', (snap) => renderMusicPlayer(snap));
  onEvent('local-audio:update', (snap) => {
    renderLocalAudioView(snap);
    if (!$('#lyrics-modal')?.classList.contains('hidden') && snap?.isPlaying && audioState.lyrics.isSynced) {
      updateActiveLyricLine(snap.positionSec || 0);
    }
  });
  onEvent('audiocd:state', (cd) => renderAudioCdView(cd));
  onEvent('audiocd:rip-progress', (p) => updateCdRipProgress(p));
  onEvent('audio-overlay:state', (ov) => syncAudioOverlayUi(ov));
  onEvent('streaming:login-status', (ev) => {
    if (ev?.serviceId && ev.loggedIn) setServiceLoggedIn(ev.serviceId, true);
  });
  onEvent('streaming:logins-batch', (ev) => {
    const logins = ev?.logins;
    if (!logins || typeof logins !== 'object') return;
    const map = loadServiceLogins();
    let changed = false;
    Object.keys(logins).forEach((k) => {
      if (logins[k] && !map[k]) { map[k] = true; changed = true; }
    });
    if (changed) {
      try { localStorage.setItem(getServiceLoginsKey(), JSON.stringify(map)); } catch {}
      renderStreamingsView();
      renderAudioServicesGrid();
    }
  });
  onEvent('home:featured-ready', (feat) => {
    if (feat?.gameId) {
      state.featuredPick = feat;
      renderFeaturedWidget();
    }
  });
  onEvent('iptv:ready', (ov) => {
    if (ov) {
      mmState.overview = ov;
      mmState.loadingList = false;
      if (state.activeTab === 'multimidia') renderMultimediaView();
    }
  });
  onEvent('gamepad:action', (d) => d?.action && handleNavAction(d.action));
  onEvent('gamepad:mouse-active', () => revealCursorTemporarily());
  onEvent('gamepad:guide', () => {
    if (bpState.skinSwitcherOpen) { closeSkinSwitcher(false); return; }
    toggleCentral();
  });
  onEvent('hotkey:bigpicture', () => setBigPictureMode(!state.prefs.bigPicture));
  onEvent('gamepad:connection', (d) => {
    renderGamepadStatus(!!d?.connected, d?.slot, d?.battery);
    if (typeof qrWakeState !== 'undefined' && qrWakeState.open) {
      updateQrWakePadUi(!!d?.connected, d?.slot);
      if (d?.connected) SFX.confirm();
    }
    showToast(d?.connected ? 'Controle conectado' : 'Controle desconectado', d?.connected ? 'XInput direto ativo (incluindo Guide).' : 'Navegação via teclado/mouse.');
  });
  onEvent('sysinfo:update', (info) => renderSysInfo(info));
  onEvent('art:color-ready', (d) => {
    if (!d || !d.id || !d.color) return;
    state.artColors[d.id] = d.color;
    applyCardColor(d.id, d.color);
    if (state.selectedGame && state.selectedGame.id === d.id) {
      applyDynamicAccent(state.selectedGame);
    }
  });
  onEvent('game:running', (info) => renderRunning(info));
  onEvent('scan:progress', (d) => {
    if (!d) return;
    $('#scan-progress')?.classList.remove('hidden');
    $('#scan-progress-label').textContent = d.stage || 'Varrendo...';
    $('#scan-progress-pct').textContent = `${d.pct ?? 0}%`;
    $('#scan-progress-fill').style.width = `${d.pct ?? 0}%`;
  });
  onEvent('recomp:progress', (d) => {
    if (!d) return;
    $('#recomp-progress')?.classList.remove('hidden');
    $('#recomp-progress-label').textContent = d.stage || 'Baixando...';
    $('#recomp-progress-pct').textContent = `${d.pct ?? 0}%`;
    $('#recomp-progress-fill').style.width = `${d.pct ?? 0}%`;
  });
  onEvent('trophies:progress', (d) => {
    if (!d) return;
    $('#trophies-progress')?.classList.remove('hidden');
    $('#trophies-progress-label').textContent = d.stage || 'Sincronizando...';
    $('#trophies-progress-pct').textContent = `${d.pct ?? 0}%`;
    $('#trophies-progress-fill').style.width = `${d.pct ?? 0}%`;
  });
  onEvent('covers:auto-progress', (d) => {
    if (!d) return;
    $('#auto-covers-float')?.classList.remove('hidden');
    if ($('#acf-title')) $('#acf-title').textContent = `✨ Capas ausentes (${d.current}/${d.total}) · ${d.found} baixadas`;
    if ($('#acf-sub')) $('#acf-sub').textContent = d.gameName || 'Organizando...';
    if ($('#acf-pct')) $('#acf-pct').textContent = `${d.pct ?? 0}%`;
    if ($('#acf-fill')) $('#acf-fill').style.width = `${d.pct ?? 0}%`;
  });
  onEvent('trophies:update', (summary) => {
    if (!summary) return;
    state.trophies = summary;
    renderWelcomeHub();
    if (state.activeTab === 'trofeus') renderTrophiesView();
  });
  onEvent('window:fullscreen', (d) => {
    state.fullscreen = !!d?.fullscreen;
    applyPrefs();
  });
  onEvent('perf:hibernate', () => {
    window.__lumeHibernated = true;
    document.body.classList.add('lume-hibernated');
  });
  onEvent('perf:wake', () => {
    window.__lumeHibernated = false;
    document.body.classList.remove('lume-hibernated');
    updateClock();
  });
  onEvent('store:browser-sync', (d) => {
    const st = d?.store || 'steam';
    if (st === 'steam' || st === 'epic') syncStore(st);
    else refreshLibrary();
  });

  // ═══════════════════ TRANSMITIR (JOGO REMOTO APOLLO/PARSEC + LIVE CONSOLE/OBS) ═══════════════════
  const txState = {
    subTab: 'live',
    remoteStatus: null,
    broadcastOv: null,
    diag: null,
    pendingConsent: null
  };

  const THIRD_PARTY_META = {
    apollo: {
      name: 'Apollo (Host Moonlight + Tela Virtual)',
      publisher: 'ClassicOldSong · Open Source (GitHub Releases)',
      url: 'https://github.com/ClassicOldSong/Apollo/releases/latest',
      desc: 'Para transmitir seus jogos para Smart TVs, Xbox, Nintendo Switch desbloqueado, Tablets ou Celulares via Moonlight, o LumeStation baixará o instalador oficial do Apollo e aplicará automaticamente o melhor encoder da sua GPU + cadastro do LumeStation no Moonlight.'
    },
    sunshine: {
      name: 'Sunshine (Host Moonlight Clássico)',
      publisher: 'LizardByte · Open Source (GitHub Releases)',
      url: 'https://github.com/LizardByte/Sunshine/releases/latest',
      desc: 'O LumeStation baixará o instalador oficial do Sunshine (host Moonlight) e configurará automaticamente o encoder da sua placa de vídeo e o atalho do LumeStation.'
    },
    parsec: {
      name: 'Parsec (Versão Oficial)',
      publisher: 'Parsec Cloud, Inc. (Unity)',
      url: 'https://builds.parsec.app/package/parsec-windows.exe',
      desc: 'O LumeStation baixará o instalador oficial do Parsec para permitir jogar seu PC pela internet sem abrir portas no roteador e fazer sessões de co-op online, calibrando bitrate e HEVC conforme sua máquina e internet.'
    },
    ffmpeg: {
      name: 'FFmpeg Essentials (Motor GPU do Modo Console)',
      publisher: 'FFmpeg Project / Gyan.dev · Open Source',
      url: 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip',
      desc: 'O Modo Console integrado utiliza o executável oficial do FFmpeg (isolado na pasta Data\\tools\\ffmpeg do LumeStation) com aceleração por hardware (NVENC / AMF / QuickSync) para transmitir para Twitch, YouTube, Instagram, Facebook e Kick com impacto mínimo de CPU.'
    },
    obs: {
      name: 'Motor Estúdio OBS Portable (Zero-Copy GPU)',
      publisher: 'OBS Project · Open Source Oficial (GitHub Releases)',
      url: 'https://github.com/obsproject/obs-studio/releases/latest',
      desc: 'O LumeStation baixará o pacote portátil oficial do OBS Studio (.zip oficial, isolado em Data\\tools\\obs — sem instalador nem popups), criará automaticamente cenas Zero-Copy GPU (WGC + Captura de Jogo DirectX/Vulkan + 16:9 Ultrawide + Áudio WASAPI) e rodará tudo de forma invisível em 1 clique com 60 FPS cravados!'
    },
    handbrake: {
      name: 'HandBrakeCLI (Compressor Oficial de Vídeo)',
      publisher: 'HandBrake Team · Open Source (GitHub Releases)',
      url: 'https://github.com/HandBrake/HandBrake/releases/latest',
      desc: 'O LumeStation baixará o pacote oficial HandBrakeCLI (isolado em Data\\tools\\handbrake) para converter suas gravações de máxima qualidade em arquivos compactos (H.265/HEVC, H.264 ou AV1 via GPU), reduzindo até 75% do tamanho sem perder nitidez.'
    },
    vdd: {
      name: 'Virtual Display Driver (Tela Virtual Windows)',
      publisher: 'VirtualDrivers / MikeTheTech · Open Source (GitHub Releases)',
      url: 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/latest',
      desc: 'Instala um monitor virtual oficial no Windows para permitir duplicar telas automaticamente ou desligar o monitor físico do PC enquanto você transmite jogos para Smart TVs, Xbox, Switch ou Portáteis.'
    },
    mfgsm: {
      name: 'MFG SUPER MOTION (Gerador de Quadros IA)',
      publisher: 'NODIX-TECH · GitHub Releases Oficial (PolyForm Strict License)',
      url: 'https://github.com/NODIX-TECH/MFG-SUPER-MOTION/releases/latest',
      desc: 'O LumeStation baixará o instalador oficial original do MFG SUPER MOTION direto do GitHub da NODIX-TECH (sem precisar de Admin), sincronizará automaticamente seus perfis (SMAI / SMFG / DLSS MFG / XeSS MFG x2–x4) e permitirá ligar/desligar o gerador de quadros dentro de qualquer jogo pelo atalho global Ctrl+Shift+F ou pela Barra Superior!'
    }
  };

  // ═══════════════════ OFFICIAL INTERACTIVE MANUAL (F1 / ❓) ═══════════════════
  const HELP_SECTIONS = {
    modos: `
      <div class="help-block">
        <h4>🧭 Os 3 Botões do Topo: Modo Jogo, Modo OS e FPS Gen</h4>
        <table class="help-table">
          <thead><tr><th>Botão</th><th>O que faz de verdade</th><th>Quando usar</th></tr></thead>
          <tbody>
            <tr><td><strong>🚀 Modo Jogo</strong></td><td>Pausa processos/serviços extras do Windows, purga Standby RAM, ativa timer 1ms + energia máxima e prioriza o jogo e o encoder da live. <strong>Restaura tudo automaticamente ao sair.</strong></td><td>Sempre que quiser máximo FPS e estabilidade jogando ou transmitindo.</td></tr>
            <tr><td><strong>🎮 Modo OS</strong></td><td>Ativa <strong>Big Picture em tela cheia acima da barra do Windows</strong> e traz o LumeStation automaticamente de volta ao fechar qualquer jogo (com opção de boot direto no Windows).</td><td>Quando quiser usar o PC na TV ou com controle como um console real.</td></tr>
            <tr><td><strong>⚡ FPS Gen</strong></td><td>Controla o <strong>MFG Super Motion</strong> (x2 / x3 / x4) para multiplicar os FPS de jogos sem DLSS/FSR Frame Gen nativo.</td><td>Jogos single-player em <em>Janela Sem Bordas</em> (evite em competitivos com anti-cheat kernel).</td></tr>
          </tbody>
        </table>
      </div>
      <div class="help-block">
        <h4>🎨 9 Skins do Console &amp; Botão X</h4>
        <ul>
          <li><strong>F8 (ou View/Select no controle):</strong> alterna em tempo real entre <code>PS5</code>, <code>XMB (PS3)</code>, <code>Orbit</code>, <code>LUME Hub</code>, <code>Big Picture</code>, <code>Shelf 3D</code>, <code>Xbox Series</code>, <code>Switch</code> e <code>Sidebar</code> preservando o foco no jogo.</li>
          <li><strong>Botão X (Controle ou Teclado):</strong> abre a ficha cinematográfica do jogo com sinopse, screenshots HD, horas jogadas, Mods/Parâmetros, Backups de Save e Exportar Atalho p/ Steam.</li>
          <li><strong>Clique Direito em qualquer jogo:</strong> trocar capa, renomear jogos locais/emuladores, abrir pasta ou inspecionar Estojo 3D.</li>
        </ul>
      </div>
    `,
    consoleos: `
      <div class="help-block">
        <h4>🔥 Modo Console OS Real — Substituir Área de Trabalho no Boot (Estilo Steam Deck)</h4>
        <p>Em <strong>⚙ Sistema → 🎮 Console OS &amp; Controle</strong>, você pode escolher entre dois modos de inicialização com o Windows:</p>
        <ul>
          <li><strong>🚀 Iniciar com o Windows (Modo Normal):</strong> carrega a Área de Trabalho normalmente e abre o LumeStation por cima.</li>
          <li><strong>🔥 Modo Console OS Real (Shell):</strong> configura apenas a sua conta de usuário (<code>HKCU\\...\\Winlogon\\Shell</code> — sem mexer no sistema global nem no seu dual-boot Win11/Win10) para ligar o PC <strong>direto no LumeStation sem carregar o explorer.exe</strong>, liberando mais RAM e CPU.</li>
          <li><strong>🧭 Tela de Escolha no Boot (5 segundos):</strong> ativada por padrão! Ao ligar o PC em Modo Shell, aparece uma tela estilo dual-boot navegável pelo <strong>controle ou teclado</strong> para escolher entre <strong>🎮 LumeStation (Console OS)</strong> (entra sozinho em 5s) ou <strong>🖥 Windows (Área de Trabalho)</strong>.</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>🛡 Proteção Tripla Anti-Tela-Preta &amp; Menu de Energia (⏻)</h4>
        <ul>
          <li><strong>Voltar ao Desktop em 1 clique:</strong> clique em <strong>⏻ → 🖥 Ir para o Windows</strong> ou aperte <strong><code>Ctrl + Alt + Shift + D</code></strong> — o LumeStation inicia o <code>explorer.exe</code> na hora e abre sua Área de Trabalho!</li>
          <li><strong>Proteção automática:</strong> ao sair do LumeStation (ou em qualquer erro inesperado no Modo Shell), o <code>explorer.exe</code> é restaurado automaticamente — você nunca fica em tela preta.</li>
          <li><strong>Menu de Energia (⏻ no topo):</strong> acesse <em>Quick Resume (Hibernar)</em>, <em>Ir para o Windows</em>, <em>Sair</em>, <em>Suspender</em>, <em>Reiniciar</em>, <em>Desligar PC</em> e atalhos rápidos de <strong>📶 Wi-Fi</strong>, <strong>🦷 Bluetooth</strong>, <strong>🔊 Som</strong> e <strong>🖥 Vídeo</strong> sem sair do console.</li>
        </ul>
      </div>
    `,
    quickresume: `
      <div class="help-block">
        <h4>⚡ Quick Resume Híbrido (Estilo Xbox — Ideal para Portáteis Windows &amp; PCs)</h4>
        <p>O <strong>Quick Resume</strong> do LumeStation resolve o maior problema dos portáteis Windows (<em>ROG Ally, Legion Go, MSI Claw, notebooks</em>), que gastam bateria na mochila no modo Suspender (S0), trazendo duas funções combinadas:</p>
        <ul>
          <li><strong>⚡ Quick Resume — Hibernação Real S4 (0% bateria):</strong> grava o checkpoint das horas jogadas, pausa o jogo automaticamente em segurança e aciona a <strong>Hibernação real do Windows no SSD</strong> (energia zerada!). Ao ligar o PC/portátil horas ou dias depois, o jogo <strong>continua pausado em segurança</strong> numa tela dedicada aguardando você <strong>reconectar o controle</strong> — assim que o controle conecta, basta apertar <strong>Ⓐ / Start</strong> para despausar e voltar exatamente de onde parou com o controle 100% funcionando!</li>
          <li><strong>⏸ Pausa Instantânea (0% CPU sem hibernar):</strong> congele qualquer jogo single-player (inclusive jogos sem botão de pausa como <em>Elden Ring / Dark Souls</em>!) para zerar uso de CPU e som enquanto você olha o LumeStation ou YouTube — depois clique em <strong>▶ Retomar</strong> para voltar no exato frame!</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>🎮 Onde Acionar o Quick Resume</h4>
        <ul>
          <li><strong>Dentro do Jogo (<code>LB + RB + ▲</code> no Pad Digital):</strong> na Barra Rápida sobreposta aparecem os botões <strong>⏸ Pausar 0% / ▶ Retomar</strong> e <strong>⚡ Quick Resume (Hibernar S4)</strong>.</li>
          <li><strong>No Menu de Energia (⏻ no topo):</strong> clique em <strong>⚡ Quick Resume (Hibernar)</strong>.</li>
          <li><strong>Na Central LUME (Tab / Guide):</strong> no card <em>Sessão Atual</em> ao lado do jogo aberto.</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>🛡 Segurança Anti-Cheat &amp; Proteção Automática</h4>
        <ul>
          <li><strong>Proteção Anti-Cheat Integrada:</strong> se o LumeStation detectar anti-cheat de kernel (<em>EasyAntiCheat, BattlEye, Vanguard, EA AntiCheat, RICOCHET, etc.</em>), ele <strong>bloqueia automaticamente o congelamento de processo</strong> para nunca causar kick ou risco à sua conta — fazendo apenas a hibernação limpa do Windows.</li>
          <li><strong>Descongelamento Garantido:</strong> se você fechar o LumeStation enquanto um jogo estiver pausado, o jogo é descongelado automaticamente antes de sair.</li>
          <li><strong>Hibernação desativada?</strong> Em <strong>⚙ Sistema → 🎮 Console OS &amp; Controle</strong>, se o Windows estiver com a Hibernação S4 desligada, o LumeStation mostra o botão <strong>⚡ Ativar Hibernação</strong> em 1 clique!</li>
        </ul>
      </div>
    `,
    atalhos: `
      <div class="help-block">
        <h4>⌨ Atalhos Globais de Teclado &amp; Controle (Funcionam Dentro dos Jogos)</h4>
        <table class="help-table">
          <thead><tr><th>Função</th><th>Teclado</th><th>Controle</th></tr></thead>
          <tbody>
            <tr><td>Barra Rápida Sobreposta (QAM)</td><td><code>Ctrl + Shift + G</code></td><td><strong>LB + RB + ▲ (D-Pad)</strong></td></tr>
            <tr><td>Trazer LumeStation p/ Frente</td><td><code>Ctrl + Alt + Shift + L</code></td><td><strong>LB + RB + Start</strong></td></tr>
            <tr><td>Voltar ao Windows (Emergência)</td><td><code>Ctrl + Alt + Shift + D</code></td><td>Menu ⏻ → Windows</td></tr>
            <tr><td>Trocar Skin em Tempo Real</td><td><code>F8</code></td><td>View / Select</td></tr>
            <tr><td>Big Picture / Modo Desktop</td><td><code>Alt + Enter</code></td><td>Botão topo</td></tr>
            <tr><td>Ficha Completa do Jogo</td><td><code>X</code></td><td><strong>X / □</strong></td></tr>
            <tr><td>Captura de Tela HD (Galeria)</td><td><code>Ctrl + Shift + S</code></td><td><strong>Guide + RB</strong></td></tr>
            <tr><td>Overlay de FPS / Benchmarks</td><td><code>F9</code> / <code>Shift + F9</code></td><td>Barra Rápida</td></tr>
            <tr><td>Gerador de Quadros (FPS Gen)</td><td><code>Ctrl + Shift + F</code></td><td>Barra Rápida</td></tr>
            <tr><td>Música (Ant / Play / Próx / Player)</td><td><code>F5</code> · <code>F6</code> · <code>F7</code> · <code>F10</code></td><td>Central LUME</td></tr>
            <tr><td>Mouse no Big Picture</td><td>Mouse normal</td><td><strong>Analógico Dir. + RT/R3</strong></td></tr>
            <tr><td>Manual Oficial &amp; Ajuda</td><td><code>F1</code></td><td>Botão ❓</td></tr>
          </tbody>
        </table>
      </div>
    `,
    live: `
      <div class="help-block">
        <h4>🔴 Live Integrada, Motor OBS Zero-Copy &amp; Multistream</h4>
        <ul>
          <li><strong>Motor Recomendado:</strong> mantenha o <strong>Motor Estúdio OBS Embutido (Zero-Copy GPU)</strong> selecionado para 60 FPS lisos com zero engasgos.</li>
          <li><strong>Ultrawide 21:9 → 16:9 Padrão:</strong> ative o botão <strong>📺 Converter para 16:9 Padrão</strong> para transmitir com bordas pretas sem achatar a imagem no YouTube/Twitch.</li>
          <li><strong>📡 Multistream (0% GPU extra):</strong> marque 2 ou mais plataformas com chave salva (ex.: YouTube + Twitch) para transmitir simultaneamente com 1 único encode GPU.</li>
          <li><strong>Botões &amp; Topo:</strong> botão <strong>Azul</strong> inicia a transmissão, botão <strong>Vermelho</strong> encerra, e o selo <code>AO VIVO</code> no topo exibe exatamente quais plataformas estão no ar!</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>🤖 Título, Jogo &amp; Descrição Automáticos + Specs do PC</h4>
        <ul>
          <li>Configure seu modelo de título (ex.: <code>{jogo} | Ao vivo no LumeStation!</code>) em <strong>Transmitir → Live / Broadcast</strong>.</li>
          <li>Ao iniciar a live ou <strong>trocar de jogo durante a transmissão</strong>, o LumeStation atualiza automaticamente Título, Categoria/Jogo e Descrição no painel integrado da plataforma, incluindo CPU/GPU/RAM/Windows e o link do LumeStation!</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>🎥 Gravação Local (Qualidade Máxima) &amp; 🗜 HandBrake</h4>
        <ul>
          <li>Configurações <strong>100% independentes da Live</strong> (resolução nativa 21:9/16:9, FPS, CQP e mixer WASAPI próprio) + compressão acelerada por GPU via <strong>HandBrake</strong> reduzindo até 75% do arquivo!</li>
        </ul>
      </div>
    `,
    transmitir: `
      <div class="help-block">
        <h4>🚀 1. Preparação no PC (LumeStation + Apollo)</h4>
        <ol>
          <li>Na aba <strong>Transmitir → Jogo Remoto</strong>, instale o <strong>Apollo</strong> (recomendado) e clique em <strong>⚡ Auto-Configurar GPU/Rede</strong>.</li>
          <li>O LumeStation calibra o encoder (NVENC/AMF/QSV) e se cadastra no Moonlight como <code>LumeStation (Console Mode)</code> com <strong>Monitor Virtual 16:9 automático</strong>.</li>
          <li>Use <strong>🪞 Duplicar Telas</strong> ou <strong>🌙 Desligar Monitor do PC</strong> enquanto joga na sala (o monitor é restaurado automaticamente ao fechar).</li>
        </ol>
      </div>
      <div class="help-block">
        <h4>📺 2. Smart TV LG (webOS), Samsung (Tizen) &amp; Xbox</h4>
        <ul>
          <li><strong>TV LG:</strong> instale <code>Developer Mode</code> + Moonlight via <em>webOS Dev Manager</em>, pareie o controle Bluetooth e conecte no IP local do LumeStation.</li>
          <li><strong>TV Samsung:</strong> use <em>TizenBrew</em> (<code>moonlight-chrome-tizen</code>) ou Fire TV / Chromecast / Mi Box / Xbox ligado no HDMI.</li>
          <li><strong>Xbox One / Series S|X:</strong> baixe o <strong>Moonlight UWP</strong> grátis direto na Microsoft Store do Xbox (não precisa Dev Mode!), digite o IP local e clique em <strong>🔑 Parear PIN</strong> aqui no LumeStation.</li>
        </ul>
      </div>
    `,
    consoles: `
      <div class="help-block">
        <h4>🕹 Consoles, Emuladores (Instalador 1-Clique) &amp; BIOS</h4>
        <ul>
          <li>Na aba <strong>Console / Recomp → 🕹 Consoles &amp; Emuladores</strong>, clique em <strong>⬇ Instalar</strong> para baixar automaticamente a build oficial de 13 emuladores (PS2, PS1, PS3, PSP, Vita, GameCube/Wii, Wii U, 3DS, NDS, Xbox 360, Xbox, Switch e RetroArch).</li>
          <li>Clique em <strong>📂 ROMs</strong> para apontar sua pasta de jogos e confira o <strong>Verificador de BIOS</strong> integrado.</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>⚡ Recomps &amp; Ports Nativos</h4>
        <ul>
          <li>Na sub-aba <strong>⚡ Recomps &amp; Ports Nativos</strong>, navegue pelo catálogo integrado do <em>RecompLauncher</em> (Zelda, Sonic, N64, X360...) para baixar direto do GitHub ou vincular seu <code>.exe</code> local.</li>
        </ul>
      </div>
    `,
    lojas: `
      <div class="help-block">
        <h4>🛒 Lojas Integradas, Grátis da Semana &amp; Capas Multi-Fonte</h4>
        <ul>
          <li><strong>Lojas:</strong> conecte Steam, XBOX, Epic, GOG, Prime/Luna e EA; acompanhe promoções em Reais e o filtro <strong>🆕 Adquiridos Recentemente</strong>.</li>
          <li><strong>🎁 Grátis da Semana (Epic):</strong> ao clicar em Resgatar, o selo muda automaticamente para <strong>✓ Resgatado</strong> (e também detecta jogos já presentes na sua conta Epic).</li>
          <li><strong>🎨 Capas Ausentes (3 Níveis):</strong> busca no <strong>SteamGridDB</strong> → <strong>Loja Original</strong> (Steam, Epic, GOG, XBOX, Libretro) → se ainda faltar, abre automaticamente a <strong>janelinha de miniaturas Web/Google</strong> para você escolher a capa em 1 clique!</li>
        </ul>
      </div>
      <div class="help-block">
        <h4>⏱ Horas Jogadas, Backups de Save, Nuvem &amp; Crash Doctor</h4>
        <ul>
          <li><strong>Perfil → 📊 Meus Números:</strong> importa automaticamente horas oficiais da <strong>Steam (localconfig.vdf)</strong>, emuladores (<strong>PCSX2 / RetroArch</strong>), <strong>saves de Recomps/jogos locais</strong> e grava suas sessões ao vivo com checkpoint automático a cada 45s.</li>
          <li><strong>⚙ Sistema → ☁ Saves, Nuvem &amp; Saúde:</strong> backups versionados automáticos ao fechar cada jogo, sincronização opcional na nuvem (pasta ou Google Drive) e <strong>Crash Doctor</strong> para diagnosticar runtimes e arquivos.</li>
        </ul>
      </div>
    `,
    multimidia: `
      <div class="help-block">
        <h4>📺 Streamings, IPTV, Áudio Sobreposto &amp; Portáteis</h4>
        <ul>
          <li><strong>Streamings &amp; PIP:</strong> abra Netflix, Disney+, Prime Video, Max, Crunchyroll, Globoplay, Twitch e YouTube em <strong>PIP Sempre no Topo</strong> por cima dos jogos (com <code>Ctrl+Shift+P</code> Modo Fantasma e volume independente).</li>
          <li><strong>🎵 Aba Áudio:</strong> Spotify, YouTube Music, Bandcamp, Qobuz e MP3 locais com <strong>Player Flutuante Transparente</strong> (<code>F5/F6/F7/F10</code>).</li>
          <li><strong>📱 Portáteis (Legion Go / ROG Ally / Steam Deck / Claw):</strong> detecção automática de bateria, layout adaptado para toque e perfis <code>🍃 Eco</code>, <code>⚖ Equilibrado</code> e <code>⚡ Turbo</code>.</li>
        </ul>
      </div>
    `
  };

  const HELP_TITLES = {
    modos: '🧭 Início & 3 Modos do Topo',
    consoleos: '🎮 Console OS, Boot & Energia',
    quickresume: '⚡ Quick Resume (Portáteis & PC)',
    atalhos: '⌨ Atalhos Controle & Teclado',
    live: '🔴 Live, Multistream & Título Auto',
    transmitir: '📡 Jogo Remoto (TV / Xbox / Moonlight)',
    consoles: '🕹 Consoles, Emuladores & Recomps',
    lojas: '🛒 Lojas, Capas, Horas & Saves',
    multimidia: '📺 Multimídia, IPTV & Portáteis'
  };

  function openHelpModal(section) {
    const tabMap = {
      inicio: 'modos', trofeus: 'lojas',
      transmitir: txState.subTab === 'remote' ? 'transmitir' : 'live',
      lojas: 'lojas', biblioteca: 'lojas', recomps: 'consoles', consoles: 'consoles',
      multimidia: 'multimidia',
      sistema: state.sysSubTab === 'consoleos' ? 'consoleos' : 'modos'
    };
    const sec = section || tabMap[state.activeTab] || 'modos';
    if ($('#help-search')) $('#help-search').value = '';
    renderHelpSection(sec);
    $('#help-modal')?.classList.remove('hidden');
    SFX.drawer();
  }

  function closeHelpModal() {
    $('#help-modal')?.classList.add('hidden');
  }

  function renderHelpSection(sec) {
    const key = HELP_SECTIONS[sec] ? sec : 'modos';
    $$('#help-nav .help-nav-btn').forEach((b) => b.classList.toggle('active', b.dataset.helpSec === key));
    const body = $('#help-content');
    if (body) body.innerHTML = HELP_SECTIONS[key];
  }

  function filterHelpManual(query) {
    const q = (query || '').trim().toLowerCase();
    const body = $('#help-content');
    if (!body) return;
    if (!q) {
      const activeKey = $('#help-nav .help-nav-btn.active')?.dataset.helpSec || 'modos';
      renderHelpSection(activeKey);
      return;
    }
    const matches = [];
    Object.entries(HELP_SECTIONS).forEach(([k, html]) => {
      const plain = html.replace(/<[^>]+>/g, ' ').toLowerCase();
      if (plain.includes(q) || (HELP_TITLES[k] || '').toLowerCase().includes(q)) {
        matches.push(`<div style="margin-bottom:14px;"><div style="font-size:0.74rem;font-weight:800;color:#7dd3fc;margin-bottom:6px;text-transform:uppercase;">${escapeHtml(HELP_TITLES[k] || k)}</div>${html}</div>`);
      }
    });
    body.innerHTML = matches.length
      ? matches.join('')
      : `<div class="empty-state" style="padding:26px;">Nenhum tópico encontrado no manual para "<strong>${escapeHtml(query)}</strong>". Tente termos como <em>modo os</em>, <em>boot</em>, <em>obs</em>, <em>xbox</em>, <em>bios</em>, <em>capas</em> ou <em>horas</em>.</div>`;
  }

  function renderVirtualDisplayStatus(st) {
    if (!st) return;
    txState.vdisplay = st;
    const pill = $('#tx-st-vdd');
    if (pill) {
      pill.textContent = st.pcMonitorPoweredOff
        ? '🌙 Monitor PC Desligado'
        : (st.activeScreenCount >= 2 ? `● ${st.activeScreenCount} Telas Ativas` : (st.virtualDriverDetected ? '● Driver Pronto' : '○ 1 Tela Física'));
      pill.className = `tx-status-pill ${st.activeScreenCount >= 2 || st.virtualDriverDetected ? 'on' : ''}`;
    }
    if ($('#tx-vdd-summary')) $('#tx-vdd-summary').textContent = st.summary || '';
    if ($('#tx-vdd-screens')) {
      $('#tx-vdd-screens').textContent = (st.screens || []).map((s) => `${s.width}×${s.height}${s.isPrimary ? ' ★' : ''}`).join(' + ') || `${st.activeScreenCount} tela`;
    }
    if ($('#tx-vdd-driver')) $('#tx-vdd-driver').textContent = `Driver: ${st.virtualDriverName || 'Não detectado'}`;
  }

  function renderHandheldStatus(hh) {
    if (!hh) return;
    state.handheld = hh;
    document.body.classList.toggle('handheld-mode', !!hh.enabled);
    document.body.classList.toggle('handheld-battery-save', !!hh.reducedBlurOnBattery);

    const pill = $('#battery-pill');
    if (pill) {
      pill.classList.toggle('hidden', !hh.hasBattery);
      pill.classList.toggle('low', hh.hasBattery && hh.batteryPercent <= 20 && !hh.isCharging);
      if ($('#battery-icon')) $('#battery-icon').textContent = hh.isCharging ? '⚡' : (hh.batteryPercent <= 20 ? '🪫' : '🔋');
      if ($('#battery-pct')) $('#battery-pct').textContent = `${hh.batteryPercent}%`;
    }

    const tBtn = $('#toggle-handheld');
    if (tBtn) {
      tBtn.classList.toggle('on', !!hh.enabled);
      tBtn.textContent = hh.enabled ? (hh.autoDetected ? `Ativo (${hh.deviceName})` : 'Ligado') : 'Desligado';
    }
    if ($('#sys-handheld-desc') && hh.autoDetected) {
      $('#sys-handheld-desc').textContent = `Detectado automaticamente: ${hh.deviceName} · Layout otimizado para toque, tela compacta e bateria.`;
    }
    const qLbl = $('#q-handheld-lbl');
    if (qLbl) qLbl.textContent = hh.enabled ? 'Portátil ON' : 'Portátil';
    $('#q-handheld')?.classList.toggle('active', !!hh.enabled);

    $$('#handheld-power-picker button').forEach((b) =>
      b.classList.toggle('active', b.dataset.hhPwr === (hh.powerProfile || 'balanced'))
    );
  }

  function formatLiveTimer(sec) {
    const s = Math.max(0, Math.floor(Number(sec) || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = s % 60;
    const mm = String(m).padStart(2, '0');
    const ss = String(r).padStart(2, '0');
    return h > 0 ? `${String(h).padStart(2, '0')}:${mm}:${ss}` : `${mm}:${ss}`;
  }

  function applyTxSubTab(tab) {
    txState.subTab = (tab === 'remote' || tab === 'record') ? tab : 'live';
    $$('#tx-subtabs .mm-tab').forEach((b) => b.classList.toggle('active', b.dataset.txTab === txState.subTab));
    $('#tx-remote-view')?.classList.toggle('hidden', txState.subTab !== 'remote');
    $('#tx-live-view')?.classList.toggle('hidden', txState.subTab !== 'live');
    $('#tx-record-view')?.classList.toggle('hidden', txState.subTab !== 'record');
  }

  function renderTxDiag(diag) {
    if (!diag) return;
    txState.diag = diag;
    const up = diag.uploadMbps > 0 ? `${diag.uploadMbps} Mbps` : 'Não testado';
    const ping = diag.latencyMs > 0 ? `${diag.latencyMs} ms` : '--';
    $('#tx-diag-title').textContent = `${diag.gpu || 'GPU'} · ${diag.encoderLabel || 'Auto'}`;
    $('#tx-diag-summary').textContent = diag.summary || '';
    $('#tx-m-encoder').textContent = `${(diag.encoder || 'auto').toUpperCase()} (${diag.codec || 'H.264'}${diag.supportsAv1 ? '/AV1' : ''})`;
    $('#tx-m-ip').textContent = diag.lanIp || '--';
    $('#tx-m-net').textContent = `${up} · ${ping}`;
    $('#tx-m-bitrate').textContent = `LAN ${diag.recommendedLanMbps}M · Live ${(diag.recommendedLiveKbps / 1000).toFixed(1)}M`;
    if ($('#tx-apollo-ip')) $('#tx-apollo-ip').textContent = diag.lanIp || '--';
    if ($('#tx-guide-ip')) $('#tx-guide-ip').textContent = diag.lanIp || '--';
  }

  function renderRemoteStatus(st) {
    if (!st) return;
    txState.remoteStatus = st;
    if (st.lastDiag) renderTxDiag(st.lastDiag);
    if ($('#tx-apollo-ip')) $('#tx-apollo-ip').textContent = st.lanIp || '--';
    if ($('#tx-guide-ip')) $('#tx-guide-ip').textContent = st.lanIp || '--';
    const regEl = $('#tx-lume-reg-badge');
    if (regEl) regEl.textContent = st.lumeRegisteredInHost ? '✓ LumeStation no Moonlight' : 'LumeStation ainda não cadastrado';

    // Apollo card
    const ap = st.apollo || {};
    const apPill = $('#tx-st-apollo');
    if (apPill) {
      apPill.textContent = ap.running ? '● Ativo' : (ap.installed ? '● Instalado' : '○ Não instalado');
      apPill.className = `tx-status-pill ${ap.running ? 'on' : (ap.installed ? 'ready' : '')}`;
    }
    $('#btn-apollo-install')?.classList.toggle('hidden', !!ap.installed);
    $('#btn-apollo-start')?.classList.toggle('hidden', !ap.installed || !!ap.running);
    $('#btn-apollo-stop')?.classList.toggle('hidden', !ap.installed || !ap.running);
    $('#btn-apollo-autoconfig')?.classList.toggle('hidden', !ap.installed);
    $('#btn-apollo-pin')?.classList.toggle('hidden', !ap.installed);

    // Parsec card
    const pa = st.parsec || {};
    const paPill = $('#tx-st-parsec');
    if (paPill) {
      paPill.textContent = pa.running ? '● Ativo' : (pa.installed ? '● Instalado' : '○ Não instalado');
      paPill.className = `tx-status-pill ${pa.running ? 'on' : (pa.installed ? 'ready' : '')}`;
    }
    $('#btn-parsec-install')?.classList.toggle('hidden', !!pa.installed);
    $('#btn-parsec-launch')?.classList.toggle('hidden', !pa.installed);
    $('#btn-parsec-tune')?.classList.toggle('hidden', !pa.installed);

    // Sunshine card
    const su = st.sunshine || {};
    const suPill = $('#tx-st-sunshine');
    if (suPill) {
      suPill.textContent = su.running ? '● Ativo' : (su.installed ? '● Instalado' : '○ Não instalado');
      suPill.className = `tx-status-pill ${su.running ? 'on' : (su.installed ? 'ready' : '')}`;
    }
    $('#btn-sunshine-install')?.classList.toggle('hidden', !!su.installed);
    $('#btn-sunshine-start')?.classList.toggle('hidden', !su.installed || !!su.running);
    $('#btn-sunshine-autoconfig')?.classList.toggle('hidden', !su.installed);
    $('#btn-sunshine-pin')?.classList.toggle('hidden', !su.installed);
  }

  function applyBroadcastMode(mode) {
    const m = mode === 'obs' ? 'obs' : 'console';
    $$('#bc-mode-picker button').forEach((b) => b.classList.toggle('active', b.dataset.bcMode === m));
    $('#bc-console-panel')?.classList.toggle('hidden', m !== 'console');
    $('#bc-obs-panel')?.classList.toggle('hidden', m !== 'obs');
  }

  function applyBroadcastPlatform(plat) {
    const p = plat || 'twitch';
    $$('#bc-platforms .bc-plat-btn').forEach((b) => b.classList.toggle('active', b.dataset.bcPlat === p));
    const showCustom = p === 'custom' || p === 'kick';
    const wrap = $('#bc-custom-server-wrap');
    if (wrap) wrap.style.display = showCustom ? '' : 'none';
  }

  function renderBroadcastStats(stats) {
    if (!stats) return;
    const isLive = !!stats.isLive;
    const isRec = !!stats.isRecording;
    $('#bc-live-dot')?.classList.toggle('on', isLive || isRec);
    if ($('#bc-status-txt')) $('#bc-status-txt').textContent = stats.statusText || (isLive ? 'AO VIVO' : (isRec ? 'GRAVANDO' : 'Pronto para transmitir'));
    const timeStr = formatLiveTimer(isLive ? stats.elapsedSeconds : stats.recordingElapsedSeconds);
    if ($('#bc-stats-meta')) {
      $('#bc-stats-meta').textContent = (isLive || isRec)
        ? `${timeStr} · ${stats.fps || '--'} FPS · ${stats.bitrateKbps || '--'} kbps`
        : '00:00 · -- FPS · -- kbps';
    }
    $('#btn-bc-start')?.classList.toggle('hidden', isLive && stats.mode === 'console');
    $('#btn-bc-stop')?.classList.toggle('hidden', !(isLive && stats.mode === 'console'));
    $('#btn-rec-start')?.classList.toggle('hidden', isRec);
    $('#btn-rec-stop')?.classList.toggle('hidden', !isRec);

    const recPill = $('#rec-status-pill');
    if (recPill) {
      recPill.textContent = isRec ? `● GRAVANDO ${formatLiveTimer(stats.recordingElapsedSeconds)}` : '○ Pronto';
      recPill.className = `tx-status-pill ${isRec ? 'on' : ''}`;
    }
    const qRec = $('#btn-bc-quick-rec');
    if (qRec) qRec.textContent = isRec ? `⏹ Parar Gravação (${formatLiveTimer(stats.recordingElapsedSeconds)})` : '⏺ Gravar Local (Máx. Qualidade)';

    // Top header LIVE / REC badge (shows which platform(s) are currently ON!)
    const pill = $('#live-pill');
    if (pill) {
      pill.classList.toggle('hidden', !isLive && !isRec);
      const rawPlats = Array.isArray(stats.activePlatforms) ? stats.activePlatforms.filter(Boolean) : [];
      const shortPlats = rawPlats.map((p) => String(p)
        .replace(/YouTube Live/i, 'YouTube')
        .replace(/Facebook Gaming/i, 'Facebook')
        .replace(/Instagram Live/i, 'Instagram')
        .replace(/RTMP Personalizado/i, 'RTMP'));
      const platsText = shortPlats.join(' + ');
      pill.title = isLive && platsText
        ? `Ao vivo em: ${rawPlats.join(', ')} — clique para controlar`
        : 'Transmissão ao vivo ativa — clique para controlar';
      const txt = $('#live-pill-txt');
      if (txt) {
        if (isLive && isRec) txt.textContent = platsText ? `AO VIVO · ${platsText} + REC · ${timeStr}` : `AO VIVO + REC · ${timeStr}`;
        else if (isLive) txt.textContent = platsText ? `AO VIVO · ${platsText} · ${timeStr}` : `AO VIVO · ${timeStr}`;
        else if (isRec) txt.textContent = `REC · ${formatLiveTimer(stats.recordingElapsedSeconds)}`;
        else txt.textContent = 'AO VIVO';
      }
    }
  }

  function renderObsState(obs) {
    if (!obs) return;
    const pill = $('#bc-obs-status');
    if (pill) {
      pill.textContent = obs.connected
        ? (obs.streaming ? '● AO VIVO (OBS)' : '● Conectado')
        : (obs.running ? '● OBS Aberto' : (obs.installed ? '● Instalado' : '○ Não instalado'));
      pill.className = `tx-status-pill ${obs.connected ? 'on' : (obs.installed ? 'ready' : '')}`;
    }
    $('#btn-obs-install')?.classList.toggle('hidden', !!obs.installed);
    $('#btn-obs-launch')?.classList.toggle('hidden', !obs.installed);
    $('#btn-obs-connect')?.classList.toggle('hidden', !!obs.connected);
    $('#btn-obs-disconnect')?.classList.toggle('hidden', !obs.connected);
    $('#bc-obs-controls')?.classList.toggle('hidden', !obs.connected);

    const sBtn = $('#btn-obs-toggle-stream');
    if (sBtn) {
      sBtn.textContent = obs.streaming ? '■ Parar Live no OBS' : '▶ Iniciar Live no OBS';
      sBtn.classList.toggle('bc-stop-live-btn', !!obs.streaming);
      sBtn.classList.toggle('bc-go-live-btn', !obs.streaming);
    }
    const rBtn = $('#btn-obs-toggle-rec');
    if (rBtn) rBtn.textContent = obs.recording ? '⏹ Parar Gravação' : '⏺ Iniciar Gravação';

    const scenesEl = $('#obs-scenes-list');
    if (scenesEl) {
      const scenes = obs.scenes || [];
      scenesEl.innerHTML = scenes.length
        ? scenes.map((sc) => `<button class="pill ${sc === obs.currentScene ? 'active' : ''}" data-obs-scene="${escapeHtml(sc)}">🎬 ${escapeHtml(sc)}</button>`).join('')
        : '<span class="meta-chip">Nenhuma cena encontrada no OBS</span>';
      scenesEl.querySelectorAll('[data-obs-scene]').forEach((b) => b.addEventListener('click', async () => {
        const r = await invoke('broadcast:obs-action', { action: 'switch-scene', target: b.dataset.obsScene });
        if (r?.obs) renderObsState(r.obs);
        SFX.move();
      }));
    }

    const audioEl = $('#obs-audio-list');
    if (audioEl) {
      const inputs = obs.audioInputs || [];
      audioEl.innerHTML = inputs.length
        ? inputs.map((inp) => `<button class="pill" data-obs-mute="${escapeHtml(inp)}">🎙 ${escapeHtml(inp)}</button>`).join('')
        : '<span class="meta-chip">Sem entradas WASAPI detectadas</span>';
      audioEl.querySelectorAll('[data-obs-mute]').forEach((b) => b.addEventListener('click', async () => {
        const r = await invoke('broadcast:obs-action', { action: 'toggle-mute', target: b.dataset.obsMute });
        if (r?.ok) showToast('OBS Áudio', `Mute alternado em: ${b.dataset.obsMute}`);
        SFX.move();
      }));
    }
  }

  function updateAudioMixerVisibility() {
    const mode = $('#bc-audio-mode')?.value || 'system_mic';
    const hasSys = mode === 'system' || mode === 'system_mic';
    const hasMic = mode === 'mic' || mode === 'system_mic';
    if ($('#bc-sys-vol-wrap')) $('#bc-sys-vol-wrap').style.opacity = hasSys ? '1' : '0.38';
    if ($('#bc-mic-vol-wrap')) $('#bc-mic-vol-wrap').style.opacity = hasMic ? '1' : '0.38';

    const rMode = $('#rec-audio-mode')?.value || 'system_mic';
    const rHasSys = rMode === 'system' || rMode === 'system_mic';
    const rHasMic = rMode === 'mic' || rMode === 'system_mic';
    if ($('#rec-sys-vol-wrap')) $('#rec-sys-vol-wrap').style.opacity = rHasSys ? '1' : '0.38';
    if ($('#rec-mic-vol-wrap')) $('#rec-mic-vol-wrap').style.opacity = rHasMic ? '1' : '0.38';
  }

  function renderRecordingsList(list) {
    const box = $('#rec-list');
    if (!box) return;
    const items = list || [];
    if (!items.length) {
      box.innerHTML = `<div class="empty-state" style="padding:18px;">Nenhuma gravação encontrada nesta pasta ainda. Clique em <strong>⏺ Iniciar Gravação (Qualidade Máxima)</strong> acima para gravar!</div>`;
      return;
    }
    box.innerHTML = items.map((r, i) => `
      <div class="rec-item">
        <div class="rec-item-info">
          <strong>${r.isCompressed ? '🗜 ' : '🎬 '}${escapeHtml(r.name)}</strong>
          <small>${r.sizeMb >= 1024 ? `${(r.sizeMb / 1024).toFixed(2)} GB` : `${r.sizeMb} MB`} · ${escapeHtml(r.modifiedLabel || '')}${r.isCompressed ? ' · Compactado com HandBrake' : ' · Original'}</small>
        </div>
        <div class="rec-item-actions">
          ${!r.isCompressed ? `<button class="btn-primary compact" data-hb-compress-idx="${i}">🗜 Comprimir (HandBrake)</button>` : '<span class="badge-good">COMPACTO</span>'}
        </div>
      </div>
    `).join('');
    box.querySelectorAll('[data-hb-compress-idx]').forEach((b) => b.addEventListener('click', () => {
      const item = items[Number(b.dataset.hbCompressIdx)];
      if (item) startHandBrakeCompression(item.fullPath);
    }));
  }

  function renderHandBrakeProgress(hb) {
    if (!hb) return;
    const box = $('#hb-progress-box');
    if (!box) return;
    box.classList.remove('hidden');
    if ($('#hb-prog-msg')) $('#hb-prog-msg').textContent = hb.statusText || 'Comprimindo...';
    const pct = Math.max(0, Math.min(100, Number(hb.percent) || 0));
    if ($('#hb-prog-pct')) $('#hb-prog-pct').textContent = `${pct.toFixed(0)}%`;
    if ($('#hb-prog-fill')) $('#hb-prog-fill').style.width = `${pct}%`;
    $('#btn-hb-cancel')?.classList.toggle('hidden', !hb.running);
    if (hb.done) {
      invoke('broadcast:rec-list').then((r) => r?.recordings && renderRecordingsList(r.recordings));
      if (hb.ok) {
        SFX.confirm();
        showToast('HandBrake Concluído!', hb.statusText || 'Vídeo compactado com sucesso!');
      }
    }
  }

  async function startHandBrakeCompression(videoPath) {
    if (!txState.broadcastOv?.handBrakeInstalled) {
      txState.pendingHbPath = videoPath;
      requestThirdPartyConsent('handbrake');
      return;
    }
    const preset = $('#hb-preset')?.value || 'hevc_gpu';
    const rf = Number($('#hb-rf')?.value || 22);
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    showToast('HandBrake', 'Iniciando compressão acelerada por GPU...');
    const r = await invoke('broadcast:hb-convert', { path: videoPath, preset, rf });
    if (r?.overview) renderBroadcastOverview(r.overview);
    if (r?.result) renderHandBrakeProgress(r.result);
    if (!r?.ok && r?.message) showToast('HandBrake', r.message);
  }

  function renderBroadcastRecommendation(rec, ov) {
    const chipsEl = $('#bc-rec-chips');
    const reasonEl = $('#bc-rec-reason');
    if (!rec || !chipsEl) return;
    const qLabels = { ultra: 'Ultra (HQ)', high: 'Alta', medium: 'Média', low: 'Leve' };
    const chips = [
      `🎮 ${rec.encoderLabel || (rec.encoder || 'AUTO').toUpperCase()}`,
      `🖥 ${rec.resolution} (${rec.aspectRatio || '16:9'})`,
      `⚡ ${rec.fps || 60} FPS`,
      `📶 ${rec.bitrateKbps || 6000} kbps`,
      `⭐ ${qLabels[rec.quality] || 'Alta'}`
    ];
    if (rec.ultrawideTo16x9) chips.push('📺 Ultrawide → 16:9 (sem achatar)');
    if (rec.uploadMbps > 0) chips.push(`⬆ ${rec.uploadMbps} Mbps`);
    chipsEl.innerHTML = chips.map((c) => `<span class="meta-chip bc-rec-chip">${escapeHtml(c)}</span>`).join('');
    if (reasonEl) reasonEl.textContent = rec.reason || '';
  }

  function updateMultistreamUi(enabled, targets, savedKeysOverride, savedUrlsOverride) {
    txState.multistreamEnabled = !!enabled;
    const savedKeys = savedKeysOverride || txState.broadcastOv?.config?.platformStreamKeys || {};
    const savedUrls = savedUrlsOverride || txState.broadcastOv?.config?.platformServerUrls || {};
    const targetSet = new Set((targets || []).map((x) => String(x).toLowerCase()));

    const box = $('#bc-multistream-box');
    const btn = $('#btn-bc-multistream-toggle');
    const txt = $('#bc-multi-btn-txt');
    const desc = $('#bc-multi-desc');
    if (box) box.classList.toggle('active', txState.multistreamEnabled);
    if (btn) btn.classList.toggle('active', txState.multistreamEnabled);

    $$('#bc-multi-targets [data-multi-plat]').forEach((cb) => {
      const p = cb.dataset.multiPlat;
      if (targets) cb.checked = targetSet.has(p);
      const hasCred = p === 'custom' ? !!savedUrls[p] : !!savedKeys[p];
      const badge = $(`[data-multi-key-st="${p}"]`);
      if (badge) {
        badge.textContent = hasCred ? '● Chave pronta' : (p === 'custom' ? '○ Sem URL' : '○ Sem chave');
        badge.style.color = hasCred ? '#4ade80' : '';
      }
    });

    const chosen = $$('#bc-multi-targets [data-multi-plat]:checked').map((cb) => cb.dataset.multiPlat);
    if (txt) txt.textContent = txState.multistreamEnabled ? `✓ Multistream ATIVO (${chosen.length})` : 'Ativar Multistream';
    if (desc) {
      desc.textContent = txState.multistreamEnabled
        ? (chosen.length >= 2
            ? `ATIVO: Transmitindo simultaneamente para ${chosen.map((c) => c.toUpperCase()).join(' + ')} com 1 único encode GPU (0% GPU extra)!`
            : 'ATIVO: Marque 2 ou mais plataformas com "● Chave pronta" abaixo para transmitir em paralelo!')
        : 'Marque abaixo as plataformas pré-configuradas (com suas chaves já salvas) para transmitir ao mesmo tempo com 1 único encode NVENC/AMF/QSV!';
    }
  }

  function updateUltrawide169Ui(enabled, ovOverride) {
    const ov = ovOverride || txState.broadcastOv || {};
    const monW = ov.monitorWidth || 1920;
    const monH = ov.monitorHeight || 1080;
    const isUw = !!ov.isUltrawideMonitor || (monH > 0 && (monW / monH) >= 2.05);
    const box = $('#bc-ultrawide-box');
    const btn = $('#btn-bc-ultrawide-169');
    const txt = $('#bc-uw-btn-txt');
    const desc = $('#bc-uw-desc');
    txState.ultrawide169 = !!enabled;
    if (box) {
      box.classList.toggle('active', !!enabled);
      box.classList.toggle('is-ultrawide', isUw);
    }
    if (btn) btn.classList.toggle('active', !!enabled);
    if (txt) txt.textContent = enabled ? '✓ 16:9 Padrão ATIVO (Bordas Pretas)' : 'Converter para 16:9 Padrão';
    if (desc) {
      const selRes = $('#bc-res')?.value || '1920x1080';
      const outLabel = (selRes === 'native' || selRes === '3440x1440' || selRes === '2560x1080')
        ? (monH >= 1440 && selRes === '3440x1440' ? '2560×1440' : '1920×1080')
        : selRes.replace('x', '×');
      if (enabled) {
        desc.textContent = isUw
          ? `ATIVO: Seu monitor Ultrawide ${monW}×${monH} (21:9) sairá em ${outLabel} (16:9 padrão YouTube/Twitch) com barras pretas em cima/baixo — imagem 100% proporcional, sem achatar!`
          : `ATIVO: Saída travada em 16:9 padrão (${outLabel}) com barras pretas automáticas se a tela for mais larga — sem achatar a imagem!`;
      } else {
        desc.textContent = isUw
          ? `Monitor Ultrawide ${monW}×${monH} (21:9) detectado! Ative para converter a live para 16:9 padrão do YouTube/Twitch com bordas pretas e evitar imagem apertada/achatada.`
          : `Converte monitores Ultrawide (21:9) para o padrão 16:9 do YouTube/Twitch com bordas pretas mantendo a proporção original sem achatar.`;
      }
    }
  }

  function updateCaptureEngineBanner(ovOverride) {
    const ov = ovOverride || txState.broadcastOv || {};
    const eng = $('#bc-capture')?.value || 'obs';
    const pill = $('#bc-ffmpeg-status');
    const obsReady = !!ov.obs?.installed;
    const ffReady = !!ov.ffmpegInstalled;

    if (eng === 'obs') {
      if (pill) {
        pill.textContent = obsReady ? '● Motor OBS Zero-Copy Pronto' : '○ Motor OBS Não Instalado';
        pill.className = `tx-status-pill ${obsReady ? 'on' : ''}`;
      }
      $('#bc-obs-engine-install-box')?.classList.toggle('hidden', obsReady);
      $('#bc-ffmpeg-install-box')?.classList.add('hidden');
    } else {
      if (pill) {
        pill.textContent = ffReady ? '● FFmpeg Pronto' : '○ FFmpeg Não Instalado';
        pill.className = `tx-status-pill ${ffReady ? 'on' : ''}`;
      }
      $('#bc-obs-engine-install-box')?.classList.add('hidden');
      $('#bc-ffmpeg-install-box')?.classList.toggle('hidden', ffReady);
    }

    const bcTip = $('#bc-obs-tip');
    const bcTipTxt = $('#bc-obs-tip-txt');
    const bcSw = $('#btn-bc-switch-obs');
    if (bcTip && bcTipTxt) {
      if (eng === 'obs') {
        bcTip.style.background = 'rgba(56,189,248,0.08)';
        bcTip.style.borderColor = 'rgba(56,189,248,0.28)';
        bcTipTxt.innerHTML = '💡 <strong>Dica:</strong> Se a transmissão apresentar engasgos ou não estiver boa, mantenha o <strong>Motor Estúdio OBS Embutido (Zero-Copy GPU)</strong> selecionado para 60 FPS lisos.';
        bcSw?.classList.add('hidden');
      } else {
        bcTip.style.background = 'rgba(245,158,11,0.14)';
        bcTip.style.borderColor = 'rgba(245,158,11,0.52)';
        bcTipTxt.innerHTML = '⚠️ <strong>Aviso:</strong> Se a transmissão travar ou não ficar boa com este motor, troque para o <strong>Motor Estúdio OBS Embutido (Zero-Copy GPU)</strong>!';
        bcSw?.classList.remove('hidden');
      }
    }

    const recEng = $('#rec-capture')?.value || 'obs';
    const recTip = $('#rec-obs-tip');
    const recTipTxt = $('#rec-obs-tip-txt');
    const recSw = $('#btn-rec-switch-obs');
    if (recTip && recTipTxt) {
      if (recEng === 'obs') {
        recTip.style.background = 'rgba(56,189,248,0.08)';
        recTip.style.borderColor = 'rgba(56,189,248,0.28)';
        recTipTxt.innerHTML = '💡 <strong>Dica:</strong> Se a gravação travar ou não ficar boa, mantenha o <strong>Motor Estúdio OBS Embutido (Zero-Copy GPU)</strong> selecionado.';
        recSw?.classList.add('hidden');
      } else {
        recTip.style.background = 'rgba(245,158,11,0.14)';
        recTip.style.borderColor = 'rgba(245,158,11,0.52)';
        recTipTxt.innerHTML = '⚠️ <strong>Aviso:</strong> Se a gravação travar ou não ficar boa, troque para o <strong>Motor Estúdio OBS Embutido (Zero-Copy GPU)</strong>!';
        recSw?.classList.remove('hidden');
      }
    }
  }

  function renderBroadcastOverview(ov) {
    if (!ov) return;
    txState.broadcastOv = ov;
    const cfg = ov.config || {};
    applyBroadcastMode(cfg.mode || 'console');
    applyBroadcastPlatform(cfg.platform || 'twitch');

    // Monitor native resolution detection (both Live & Independent Recording selectors)
    const monW = ov.monitorWidth || 1920;
    const monH = ov.monitorHeight || 1080;
    const monLabel = ov.monitorLabel || `${monW}x${monH}`;
    const isUltrawide = !!ov.isUltrawideMonitor || (monH > 0 && (monW / monH) >= 2.05);
    const defaultAspect = isUltrawide ? '21:9' : '16:9';

    if ($('#bc-monitor-chip')) $('#bc-monitor-chip').textContent = `Monitor: ${monLabel}${isUltrawide ? ' (21:9)' : ''}`;
    if ($('#bc-res-native-opt')) $('#bc-res-native-opt').textContent = `🖥 Nativa do Monitor (${monLabel})`;
    if ($('#rec-monitor-chip')) $('#rec-monitor-chip').textContent = `Monitor: ${monLabel}${isUltrawide ? ' (21:9)' : ''}`;
    if ($('#rec-res-native-opt')) $('#rec-res-native-opt').textContent = `🖥 Nativa do Monitor (${monLabel})`;

    // Live Broadcast settings
    const activePlat = (cfg.platform || 'twitch').toLowerCase();
    const savedKeys = cfg.platformStreamKeys || {};
    const savedUrls = cfg.platformServerUrls || {};
    const connectedPlats = new Set((cfg.connectedPlatforms || []).map((x) => String(x).toLowerCase()));
    Object.keys(savedKeys).forEach((k) => { if (savedKeys[k]) connectedPlats.add(k.toLowerCase()); });

    $$('#bc-platforms .bc-plat-btn').forEach((btn) => {
      const p = (btn.dataset.bcPlat || '').toLowerCase();
      const isConn = connectedPlats.has(p);
      btn.classList.toggle('connected', isConn);
      let dot = btn.querySelector('.bc-plat-conn-dot');
      if (isConn && !dot) {
        dot = document.createElement('span');
        dot.className = 'bc-plat-conn-dot';
        dot.title = 'Chave conectada e salva';
        dot.textContent = ' ●';
        dot.style.color = '#4ade80';
        btn.querySelector('strong')?.appendChild(dot);
      } else if (!isConn && dot) {
        dot.remove();
      }
    });

    if ($('#bc-server-url')) $('#bc-server-url').value = savedUrls[activePlat] || cfg.customServerUrl || '';
    if ($('#bc-stream-key')) $('#bc-stream-key').value = savedKeys[activePlat] || cfg.streamKey || '';
    if ($('#bc-res')) $('#bc-res').value = cfg.resolution || 'native';
    if ($('#bc-aspect')) $('#bc-aspect').value = cfg.aspectRatio || (cfg.verticalMode ? '9:16' : defaultAspect);
    if ($('#bc-quality')) $('#bc-quality').value = cfg.outputQuality || 'high';
    if ($('#bc-fps')) $('#bc-fps').value = String(cfg.fps || 60);
    if ($('#bc-bitrate')) $('#bc-bitrate').value = String(cfg.bitrateKbps || 6000);
    if ($('#bc-encoder')) $('#bc-encoder').value = cfg.encoder || 'auto';
    if ($('#bc-capture')) $('#bc-capture').value = cfg.captureEngine || 'obs';
    if ($('#bc-audio-mode')) $('#bc-audio-mode').value = cfg.audioMode || 'system_mic';
    if ($('#bc-sys-vol')) $('#bc-sys-vol').value = String(cfg.systemAudioVolume ?? 100);
    if ($('#bc-sys-vol-lbl')) $('#bc-sys-vol-lbl').textContent = `${cfg.systemAudioVolume ?? 100}%`;
    if ($('#bc-mic-vol')) $('#bc-mic-vol').value = String(cfg.micVolume ?? 100);
    if ($('#bc-mic-vol-lbl')) $('#bc-mic-vol-lbl').textContent = `${cfg.micVolume ?? 100}%`;

    if ($('#bc-auto-meta')) $('#bc-auto-meta').checked = cfg.autoUpdateLiveMetadata !== false;
    if ($('#bc-include-specs')) $('#bc-include-specs').checked = cfg.includeSpecsInDescription !== false;
    if ($('#bc-title-template')) $('#bc-title-template').value = cfg.liveTitleTemplate || '{jogo} | Ao vivo no LumeStation!';
    if ($('#bc-desc-extra')) $('#bc-desc-extra').value = cfg.customDescriptionExtra || '';
    refreshLiveMetadataPreview();

    updateUltrawide169Ui(!!cfg.ultrawideTo16x9Letterbox, ov);
    updateMultistreamUi(!!cfg.multistreamEnabled, cfg.multistreamTargets || [], savedKeys, savedUrls);
    if (ov.recommendation) renderBroadcastRecommendation(ov.recommendation, ov);

    // Independent Local Recording settings
    if ($('#rec-folder-display')) $('#rec-folder-display').textContent = ov.effectiveRecordingDir || cfg.recordingDir || '';
    if ($('#rec-res')) $('#rec-res').value = cfg.recResolution || 'native';
    if ($('#rec-aspect')) $('#rec-aspect').value = (cfg.recAspectRatio && cfg.recAspectRatio !== 'auto') ? cfg.recAspectRatio : defaultAspect;
    if ($('#rec-fps')) $('#rec-fps').value = String(cfg.recFps || 60);
    if ($('#rec-quality')) $('#rec-quality').value = cfg.recordingQuality || 'max';
    if ($('#rec-encoder')) $('#rec-encoder').value = cfg.recEncoder || 'auto';
    if ($('#rec-capture')) $('#rec-capture').value = cfg.recCaptureEngine || 'obs';
    if ($('#rec-audio-mode')) $('#rec-audio-mode').value = cfg.recAudioMode || 'system_mic';
    if ($('#rec-sys-vol')) $('#rec-sys-vol').value = String(cfg.recSystemAudioVolume ?? 100);
    if ($('#rec-sys-vol-lbl')) $('#rec-sys-vol-lbl').textContent = `${cfg.recSystemAudioVolume ?? 100}%`;
    if ($('#rec-mic-vol')) $('#rec-mic-vol').value = String(cfg.recMicVolume ?? 100);
    if ($('#rec-mic-vol-lbl')) $('#rec-mic-vol-lbl').textContent = `${cfg.recMicVolume ?? 100}%`;
    if ($('#hb-preset')) $('#hb-preset').value = cfg.handBrakePreset || 'hevc_gpu';
    if ($('#hb-rf')) $('#hb-rf').value = String(cfg.handBrakeRf || 22);

    if ($('#obs-host')) $('#obs-host').value = cfg.obsHost || '127.0.0.1';
    if ($('#obs-port')) $('#obs-port').value = String(cfg.obsPort || 4455);
    if ($('#obs-pass')) $('#obs-pass').value = cfg.obsPassword || '';

    const devs = ov.audioDevices || [];
    const audSel = $('#bc-audio');
    if (audSel) {
      audSel.innerHTML = `<option value="">Nenhum microfone selecionado</option>` +
        devs.map((d) => `<option value="${escapeHtml(d)}" ${d === cfg.audioDevice ? 'selected' : ''}>🎙 ${escapeHtml(d)}</option>`).join('');
    }
    const recAudSel = $('#rec-audio');
    if (recAudSel) {
      recAudSel.innerHTML = `<option value="">Nenhum microfone selecionado</option>` +
        devs.map((d) => `<option value="${escapeHtml(d)}" ${d === cfg.recAudioDevice ? 'selected' : ''}>🎙 ${escapeHtml(d)}</option>`).join('');
    }
    updateAudioMixerVisibility();

    updateCaptureEngineBanner(ov);

    const hbPill = $('#hb-status-pill');
    if (hbPill) {
      hbPill.textContent = ov.handBrakeInstalled ? '● HandBrakeCLI Pronto' : '○ Não Instalado';
      hbPill.className = `tx-status-pill ${ov.handBrakeInstalled ? 'on' : ''}`;
    }
    $('#hb-install-box')?.classList.toggle('hidden', !!ov.handBrakeInstalled);

    renderBroadcastStats(ov.stats);
    renderObsState(ov.obs);
    renderRecordingsList(ov.recordings || []);
  }

  function readBroadcastFormConfig() {
    const activeMode = $('#bc-mode-picker button.active')?.dataset.bcMode || 'console';
    const activePlat = $('#bc-platforms .bc-plat-btn.active')?.dataset.bcPlat || 'twitch';
    const liveAspect = $('#bc-aspect')?.value || '16:9';
    return {
      mode: activeMode,
      platform: activePlat,
      customServerUrl: ($('#bc-server-url')?.value || '').trim(),
      streamKey: ($('#bc-stream-key')?.value || '').trim(),
      resolution: $('#bc-res')?.value || 'native',
      aspectRatio: liveAspect,
      outputQuality: $('#bc-quality')?.value || 'high',
      fps: Number($('#bc-fps')?.value || 60),
      bitrateKbps: Number($('#bc-bitrate')?.value || 6000),
      encoder: $('#bc-encoder')?.value || 'auto',
      captureEngine: $('#bc-capture')?.value || 'obs',
      verticalMode: liveAspect === '9:16',
      ultrawideTo16x9Letterbox: !!txState.ultrawide169 && liveAspect !== '9:16',
      multistreamEnabled: !!txState.multistreamEnabled,
      multistreamTargets: $$('#bc-multi-targets [data-multi-plat]:checked').map((cb) => cb.dataset.multiPlat),
      autoUpdateLiveMetadata: $('#bc-auto-meta') ? !!$('#bc-auto-meta').checked : true,
      liveTitleTemplate: ($('#bc-title-template')?.value || '').trim() || '{jogo} | Ao vivo no LumeStation!',
      includeSpecsInDescription: $('#bc-include-specs') ? !!$('#bc-include-specs').checked : true,
      customDescriptionExtra: ($('#bc-desc-extra')?.value || '').trim(),
      audioMode: $('#bc-audio-mode')?.value || 'system_mic',
      audioDevice: $('#bc-audio')?.value || '',
      systemAudioVolume: Number($('#bc-sys-vol')?.value ?? 100),
      micVolume: Number($('#bc-mic-vol')?.value ?? 100),
      recordingDir: txState.broadcastOv?.effectiveRecordingDir || txState.broadcastOv?.config?.recordingDir || '',
      recordingQuality: $('#rec-quality')?.value || 'max',
      recResolution: $('#rec-res')?.value || 'native',
      recAspectRatio: $('#rec-aspect')?.value || '21:9',
      recFps: Number($('#rec-fps')?.value || 60),
      recEncoder: $('#rec-encoder')?.value || 'auto',
      recCaptureEngine: $('#rec-capture')?.value || 'obs',
      recAudioMode: $('#rec-audio-mode')?.value || 'system_mic',
      recAudioDevice: $('#rec-audio')?.value || '',
      recSystemAudioVolume: Number($('#rec-sys-vol')?.value ?? 100),
      recMicVolume: Number($('#rec-mic-vol')?.value ?? 100),
      handBrakePreset: $('#hb-preset')?.value || 'hevc_gpu',
      handBrakeRf: Number($('#hb-rf')?.value || 22),
      obsHost: ($('#obs-host')?.value || '127.0.0.1').trim(),
      obsPort: Number($('#obs-port')?.value || 4455),
      obsPassword: $('#obs-pass')?.value || ''
    };
  }

  let _metaPrevTimer = null;
  async function refreshLiveMetadataPreview(immediate = false) {
    const run = async () => {
      const cfg = readBroadcastFormConfig();
      const gameName = state.running?.running && state.running?.name
        ? state.running.name
        : (state.selectedGame?.name || 'Seu Jogo Atual');
      const r = await invoke('broadcast:preview-metadata', {
        config: cfg,
        gameName
      });
      if (r?.metadata) {
        if ($('#bc-meta-prev-title')) $('#bc-meta-prev-title').textContent = r.metadata.title || '';
        if ($('#bc-meta-prev-desc')) $('#bc-meta-prev-desc').textContent = r.metadata.description || '';
      }
    };
    clearTimeout(_metaPrevTimer);
    if (immediate) await run();
    else _metaPrevTimer = setTimeout(run, 220);
  }

  async function loadTransmitirView() {
    const [rSt, bOv, vdSt] = await Promise.all([
      invoke('remote:status'),
      invoke('broadcast:overview'),
      invoke('display:status')
    ]);
    if (rSt?.status) renderRemoteStatus(rSt.status);
    if (bOv?.diag && !rSt?.status?.lastDiag) renderTxDiag(bOv.diag);
    if (bOv?.overview) renderBroadcastOverview(bOv.overview);
    if (vdSt?.status) renderVirtualDisplayStatus(vdSt.status);
  }

  function requestThirdPartyConsent(appKey) {
    const meta = THIRD_PARTY_META[appKey];
    if (!meta) return;
    txState.pendingConsent = appKey;
    $('#consent-title').textContent = `📦 Instalar ${meta.name}`;
    $('#consent-publisher').textContent = meta.publisher;
    $('#consent-desc').textContent = meta.desc;
    $('#consent-app-name').textContent = meta.name;
    $('#consent-url').textContent = meta.url;
    $('#thirdparty-consent-modal')?.classList.remove('hidden');
    SFX.drawer();
  }

  function closeConsentModal() {
    $('#thirdparty-consent-modal')?.classList.add('hidden');
    txState.pendingConsent = null;
  }

  async function executeConsentedInstall() {
    const appKey = txState.pendingConsent;
    closeConsentModal();
    if (!appKey) return;
    const prog = $('#tx-install-progress');
    prog?.classList.remove('hidden');
    $('#tx-inst-msg').textContent = `Iniciando download oficial de ${appKey.toUpperCase()}...`;
    $('#tx-inst-pct').textContent = '5%';
    $('#tx-inst-fill').style.width = '5%';

    let res;
    if (appKey === 'ffmpeg') res = await invoke('broadcast:install-ffmpeg');
    else if (appKey === 'obs') res = await invoke('broadcast:obs-install');
    else if (appKey === 'handbrake') res = await invoke('broadcast:hb-install');
    else if (appKey === 'vdd') res = await invoke('display:install-vdd');
    else if (appKey === 'mfgsm') res = await invoke('framegen:install');
    else res = await invoke('remote:install', { appId: appKey });

    setTimeout(() => prog?.classList.add('hidden'), 1800);
    setTimeout(() => $('#fg-install-progress')?.classList.add('hidden'), 1800);
    if (appKey === 'vdd' && res?.status) renderVirtualDisplayStatus(res.status);
    else if (appKey === 'mfgsm' && res?.frameGen) renderFrameGenPanel(res.frameGen);
    else if (res?.status) renderRemoteStatus(res.status);
    if (res?.overview) renderBroadcastOverview(res.overview);
    showToast(res?.ok ? 'Instalação Concluída' : 'Aviso na Instalação', res?.message || '');
    if (res?.ok) {
      SFX.confirm();
      if (appKey === 'handbrake' && txState.pendingHbPath) {
        const p = txState.pendingHbPath;
        txState.pendingHbPath = null;
        startHandBrakeCompression(p);
      }
    }
  }

  onEvent('stream:install-progress', (d) => {
    if (!d) return;
    const pct = Math.max(0, Math.min(100, Number(d.pct) || 0));
    if (d.appId === 'mfgsm') {
      $('#fg-install-progress')?.classList.remove('hidden');
      if ($('#fg-inst-msg')) $('#fg-inst-msg').textContent = d.message || 'Baixando MFG Super Motion...';
      if ($('#fg-inst-pct')) $('#fg-inst-pct').textContent = `${pct}%`;
      if ($('#fg-inst-fill')) $('#fg-inst-fill').style.width = `${pct}%`;
    }
    const prog = $('#tx-install-progress');
    prog?.classList.remove('hidden');
    if ($('#tx-inst-msg')) $('#tx-inst-msg').textContent = d.message || 'Baixando...';
    if ($('#tx-inst-pct')) $('#tx-inst-pct').textContent = `${pct}%`;
    if ($('#tx-inst-fill')) $('#tx-inst-fill').style.width = `${pct}%`;
  });

  function showUpdatePopin(upd) {
    if (!upd || !upd.updateAvailable) return;
    state.pendingUpdate = upd;
    const modeLbl = upd.packageMode === 'portable' ? 'Pacote Portable (.zip)' : 'Instalador Windows (.exe)';
    const szLbl = upd.assetSizeMb > 0 ? ` · ${upd.assetSizeMb} MB` : '';
    if ($('#upd-title')) $('#upd-title').textContent = `LumeStation v${upd.latestVersion} (${modeLbl}${szLbl})`;
    if ($('#upd-notes')) $('#upd-notes').textContent = upd.releaseNotes || 'Novas melhorias e correções disponíveis.';
    $('#upd-prog-wrap')?.classList.add('hidden');
    const btnNow = $('#btn-upd-now');
    if (btnNow) { btnNow.disabled = false; btnNow.textContent = '⬇ Baixar e Atualizar Agora'; }
    $('#update-popin')?.classList.remove('hidden');
    SFX.drawer();
  }

  onEvent('broadcast:stats', (s) => renderBroadcastStats(s));
  onEvent('broadcast:overview-updated', (ov) => {
    if (ov) {
      renderBroadcastOverview(ov);
      SFX.confirm();
      showToast('🔑 Conta Conectada & Auto-Configurada!', `Chave capturada e transmissão otimizada para ${(ov.config?.platform || '').toUpperCase()}!`);
    }
  });
  onEvent('broadcast:obs-state', (o) => renderObsState(o));
  onEvent('handbrake:progress', (h) => renderHandBrakeProgress(h));
  onEvent('handheld:status', (hh) => renderHandheldStatus(hh));
  onEvent('update:available', (upd) => showUpdatePopin(upd));
  onEvent('update:progress', (p) => {
    $('#upd-prog-wrap')?.classList.remove('hidden');
    if ($('#upd-prog-msg')) $('#upd-prog-msg').textContent = p?.message || 'Baixando...';
    const pct = Math.max(0, Math.min(100, Number(p?.pct) || 0));
    if ($('#upd-prog-pct')) $('#upd-prog-pct').textContent = `${pct}%`;
    if ($('#upd-prog-fill')) $('#upd-prog-fill').style.width = `${pct}%`;
  });

  // Wire UI Buttons
  $('#bios-splash').addEventListener('click', hideBios);
  $('#btn-central').addEventListener('click', () => toggleCentral());
  $('#btn-central-close').addEventListener('click', () => toggleCentral(false));
  $('#central-backdrop').addEventListener('click', (e) => { if (e.target.id === 'central-backdrop') toggleCentral(false); });
  $('#running-pill').addEventListener('click', (e) => {
    if (e.target.closest('#btn-running-pill-close')) return;
    toggleCentral(true);
  });
  $('#btn-running-pill-close')?.addEventListener('click', (e) => {
    e.stopPropagation();
    stopRunningGameFromUi(false);
  });

  $$('#nav-tabs .pnav-item').forEach((btn) => btn.addEventListener('click', () => switchTab(btn.dataset.tab)));
  $('#btn-dock-central')?.addEventListener('click', () => toggleCentral());
  $('#btn-youtube-tv')?.addEventListener('click', (e) => {
    e.stopPropagation();
    const pop = $('#tv-menu-popover');
    if (!pop) return;
    const isHidden = pop.classList.contains('hidden');
    if (!isHidden) { pop.classList.add('hidden'); return; }
    const rect = e.currentTarget.getBoundingClientRect();
    pop.style.left = `${Math.max(12, Math.min(window.innerWidth - 290, rect.right - 270))}px`;
    pop.style.top = `${rect.bottom + 8}px`;
    pop.classList.remove('hidden');
    SFX.move();
  });
  window.addEventListener('click', (e) => {
    if (!e.target.closest('#tv-menu-popover') && !e.target.closest('#btn-youtube-tv'))
      $('#tv-menu-popover')?.classList.add('hidden');
  });
  $('#tv-opt-yt-pip')?.addEventListener('click', () => {
    $('#tv-menu-popover')?.classList.add('hidden');
    SFX.confirm();
    invoke('media:youtube-pip', {});
    showToast('YouTube Miniplayer (PIP) 🪟', 'Arraste pela barra superior ou redimensione pelas bordas!');
  });
  $('#tv-opt-yt-tv')?.addEventListener('click', () => {
    $('#tv-menu-popover')?.classList.add('hidden');
    SFX.confirm();
    invoke('media:youtube-tv');
  });
  $('#tv-opt-streamings')?.addEventListener('click', () => {
    $('#tv-menu-popover')?.classList.add('hidden');
    mmState.subTab = 'streamings';
    $$('#mm-subtabs .mm-tab').forEach((x) => x.classList.toggle('active', x.dataset.mmTab === 'streamings'));
    switchTab('multimidia');
  });
  $('#tv-opt-mm')?.addEventListener('click', () => {
    $('#tv-menu-popover')?.classList.add('hidden');
    switchTab('multimidia');
  });
  $('#btn-quick-search')?.addEventListener('click', () => { switchTab('biblioteca'); setTimeout(() => $('#search-input')?.focus(), 50); });
  $('#btn-open-settings')?.addEventListener('click', () => switchTab('sistema'));
  $$('#lume-rail [data-rail-tab]').forEach((b) => b.addEventListener('click', () => switchTab(b.dataset.railTab)));
  $('#btn-rail-search')?.addEventListener('click', () => { switchTab('biblioteca'); setTimeout(() => $('#search-input')?.focus(), 50); });
  $('#btn-rail-add')?.addEventListener('click', addCustomGame);
  $('#btn-profile-avatar')?.addEventListener('click', openProfileModal);
  $('#btn-fullscreen').addEventListener('click', toggleFullscreen);
  $('#btn-emu-refresh')?.addEventListener('click', async () => {
    const res = await invoke('emu:list');
    if (res && res.ok && res.emulators) { state.emulators = res.emulators; renderConsolesView(); showToast('Emuladores verificados', ''); }
  });

  // Sub-navigation under Jogos
  $$('#subnav-bar .subnav-item').forEach((btn) => {
    btn.addEventListener('click', () => {
      const sub = btn.dataset.sub;
      if (sub === 'welcome') { state.homeZone = 'dock'; setDockFocus(0, true); }
      else if (sub === 'add') addCustomGame();
      else if (sub === 'scan') openScanModal(false, false);
      else if (sub === 'refresh') refreshLibrary();
      else if (sub === 'installed' || sub === 'cloud' || sub === 'favs') {
        state.libStatus = sub === 'cloud' ? 'not-installed' : sub;
        state.libPlatform = 'all';
        state.libFilter = state.libStatus;
        syncLibFilterPillsUi();
        switchTab('biblioteca');
      }
    });
  });

  // Welcome Hub Widget clicks
  $('#widget-trophies')?.addEventListener('click', () => switchTab('trofeus'));
  $('#widget-storage')?.addEventListener('click', () => switchTab('sistema'));
  $$('#widget-discover .d-chip').forEach((btn) => {
    btn.addEventListener('click', () => {
      const d = btn.dataset.discover;
      if (d === 'scan') openScanModal(false, false);
      else if (d === 'recomps') switchTab('recomps');
      else if (d === 'stores') switchTab('lojas');
      else if (d === 'profiles') openProfileModal();
      else if (d === 'trophies') switchTab('trofeus');
      else if (d === 'wizard') openOnboardingWizard();
    });
  });

  // ═══════════════════ FASE 1: WIDGET GRÁTIS DA SEMANA (EPIC GAMES) & WELCOME WIZARD ═══════════════════
  function normEpicKey(str) {
    return String(str || '').toLowerCase().replace(/[^a-z0-9]+/g, '');
  }

  function loadClaimedEpicSet() {
    try {
      const arr = JSON.parse(localStorage.getItem('lume_epic_claimed') || '[]');
      return new Set(Array.isArray(arr) ? arr : []);
    } catch { return new Set(); }
  }

  function isEpicFreeClaimed(item) {
    if (!item) return false;
    const key = normEpicKey(item.title);
    if (!key) return false;
    if (loadClaimedEpicSet().has(key)) return true;
    // Automatically detect if the user already owns this game in their Epic library!
    return (state.games || []).some((g) => g.platform === 'epic' && normEpicKey(g.name) === key);
  }

  function markEpicFreeClaimed(item, claimed = true) {
    if (!item) return;
    const key = normEpicKey(item.title);
    if (!key) return;
    const set = loadClaimedEpicSet();
    if (claimed) set.add(key);
    else set.delete(key);
    try { localStorage.setItem('lume_epic_claimed', JSON.stringify(Array.from(set).slice(-120))); } catch {}
    renderEpicFreeWidget();
    if (state.prefs.skin === 'lume' && state.activeTab === 'inicio') renderLumeSkin();
  }

  function renderEpicFreeWidget() {
    const box = $('#widget-epic-free');
    const grid = $('#epic-free-grid');
    if (!box || !grid) return;
    const list = state.epicFree || [];
    if (!list.length) {
      box.classList.add('hidden');
      return;
    }
    box.classList.remove('hidden');
    grid.innerHTML = list.slice(0, 4).map((g, idx) => {
      const claimed = g.isCurrent && isEpicFreeClaimed(g);
      const btnCls = claimed ? 'claimed' : (g.isCurrent ? '' : 'soon');
      const btnTxt = claimed ? '✓ Resgatado' : (g.isCurrent ? '🎁 Resgatar' : '👀 Ver');
      return `
      <div class="ef-card" data-ef-idx="${idx}" title="${claimed ? 'Já resgatado! Clique para abrir novamente ou clique direito para desmarcar.' : 'Clique para resgatar na Epic Games Store dentro do LumeStation'}">
        <img class="ef-thumb" src="${escapeHtml(g.thumbUrl || './lume-icon.svg')}" alt="" onerror="this.src='./lume-icon.svg'" />
        <div class="ef-info">
          <div class="ef-badges">
            <span class="ef-badge ${g.isCurrent ? 'now' : 'soon'}">${claimed ? '✓ RESGATADO' : (g.isCurrent ? '🟢 GRÁTIS AGORA' : '⏳ EM BREVE')}</span>
            ${g.originalPrice ? `<span class="ef-period" style="text-decoration:line-through;">${escapeHtml(g.originalPrice)}</span>` : ''}
          </div>
          <div class="ef-title">${escapeHtml(g.title)}</div>
          <div class="ef-period">${escapeHtml(g.periodLabel || 'Epic Games')}</div>
        </div>
        <button class="ef-claim-btn ${btnCls}" data-ef-claim="${idx}">${btnTxt}</button>
      </div>`;
    }).join('');

    grid.querySelectorAll('[data-ef-idx]').forEach((card) => {
      const item = list[Number(card.dataset.efIdx)];
      if (!item) return;
      card.addEventListener('click', () => {
        SFX.confirm();
        if (item.isCurrent) markEpicFreeClaimed(item, true);
        invoke('store:open-browser', { store: 'epic', url: item.claimUrl });
        showToast('🎁 Grátis da Semana (Epic)', `Abrindo ${item.title} — marcado como Resgatado!`);
      });
      card.addEventListener('contextmenu', (e) => {
        if (!item.isCurrent) return;
        e.preventDefault();
        const next = !isEpicFreeClaimed(item);
        markEpicFreeClaimed(item, next);
        SFX.move();
        showToast('Grátis da Semana', next ? `${item.title} marcado como Resgatado.` : `${item.title} desmarcado.`);
      });
    });
  }

  async function loadEpicFreeGames(force = false) {
    try {
      const res = await invoke('store:epic-free', { force });
      if (res && res.ok && Array.isArray(res.items)) {
        state.epicFree = res.items;
        renderEpicFreeWidget();
        if (state.prefs.skin === 'lume' && state.activeTab === 'inicio') renderLumeSkin();
      }
    } catch {}
  }

  $('#btn-epic-free-refresh')?.addEventListener('click', () => {
    SFX.move();
    loadEpicFreeGames(true);
    showToast('🎁 Grátis da Semana', 'Atualizando jogos gratuitos da Epic Games...');
  });

  $('#toggle-xmb-ambient')?.addEventListener('click', () => {
    state.prefs.xmbAmbientAudio = state.prefs.xmbAmbientAudio === false;
    savePrefs();
    applyPrefs();
    syncXmbAmbientAudio();
    SFX.confirm();
  });

  const obState = { step: 0 };

  function renderOnboardingScanStats() {
    const el = $('#ob-scan-stats');
    if (!el) return;
    const countOf = (p) => state.games.filter((g) => g.platform === p).length;
    const items = [
      { lbl: 'Total Jogos', val: state.games.length },
      { lbl: 'Steam', val: countOf('steam') },
      { lbl: 'Xbox PC', val: countOf('xbox') },
      { lbl: 'Epic', val: countOf('epic') },
      { lbl: 'GOG', val: countOf('gog') },
      { lbl: 'Emuladores', val: countOf('emulator') },
      { lbl: 'PC Local', val: countOf('custom') }
    ];
    el.innerHTML = items.map((i) => `<div class="ob-stat-card"><strong>${i.val}</strong><small>${i.lbl}</small></div>`).join('');
    const sum = $('#ob-ready-summary');
    if (sum) sum.textContent = `${state.games.length} jogo(s) prontos na biblioteca · Skin escolhida: ${(SKIN_CATALOG.find((s) => s.id === state.prefs.skin)?.name || state.prefs.skin).toUpperCase()}.`;
  }

  function renderOnboardingSkinGrid() {
    const grid = $('#ob-skin-grid');
    if (!grid) return;
    const featured = ['ps5', 'xmb', 'orbit', 'xbox', 'switch', 'lume'];
    grid.innerHTML = featured.map((id) => {
      const s = SKIN_CATALOG.find((x) => x.id === id);
      if (!s) return '';
      return `
        <button class="ob-skin-opt ${state.prefs.skin === s.id ? 'selected' : ''}" data-ob-skin="${s.id}">
          <span class="oso-ico">${s.icon}</span>
          <div><strong>${s.name}</strong><small>${s.sub}</small></div>
        </button>`;
    }).join('');
    grid.querySelectorAll('[data-ob-skin]').forEach((b) => b.addEventListener('click', () => {
      state.prefs.skin = b.dataset.obSkin;
      savePrefs();
      applyPrefs();
      renderHome();
      SFX.skinSwitch(state.prefs.skin);
      renderOnboardingSkinGrid();
      renderOnboardingScanStats();
    }));
  }

  function triggerLumiBounce(customMsg) {
    const av = $('#lumi-avatar');
    if (av) {
      av.classList.remove('excited');
      void av.offsetWidth;
      av.classList.add('excited');
      setTimeout(() => av.classList.remove('excited'), 420);
    }
    if (customMsg && $('#lumi-speech')) $('#lumi-speech').innerHTML = customMsg;
  }

  function updateOnboardingStepUi() {
    const s = obState.step;
    $$('#onboarding-modal .ob-step').forEach((el) => el.classList.toggle('hidden', Number(el.dataset.obStep) !== s));
    $$('#ob-steps-dots .ob-dot').forEach((d) => {
      const idx = Number(d.dataset.obDot);
      d.classList.toggle('active', idx === s);
      d.classList.toggle('done', idx < s);
    });
    $('#btn-ob-prev')?.classList.toggle('hidden', s === 0);
    $('#btn-ob-next')?.classList.toggle('hidden', s === 3);
    $('#btn-ob-finish')?.classList.toggle('hidden', s !== 3);

    const lumiMsgs = [
      'Olá! Eu sou o <strong>LUMI</strong>, seu guia interativo do LumeStation! Escolha abaixo a skin que mais combina com o seu console — ela muda ao vivo na hora!',
      'Agora clique em <strong>Detectar Jogos &amp; Lojas</strong> para eu encontrar seus jogos da Steam, Xbox, Epic, GOG e Emuladores <strong>sem mover nenhum arquivo</strong>. Você também pode conectar suas contas aqui!',
      'Hora de testar seu controle! Aperte qualquer botão do gamepad (ou setas) que eu acendo o comando aqui na tela. Se joga na TV, ligue o <strong>Modo Big Picture</strong> abaixo!',
      'Show de bola! Seu console está configuradinho e pronto para jogar. Se precisar de mim de novo, é só me chamar em <strong>Sistema → Abrir Guia</strong>. Boas jogatinas!'
    ];
    triggerLumiBounce(lumiMsgs[s] || lumiMsgs[0]);

    const bpBtn = $('#btn-ob-bp-toggle');
    if (bpBtn) {
      bpBtn.classList.toggle('on', !!state.prefs.bigPicture);
      bpBtn.textContent = state.prefs.bigPicture ? 'Ligado' : 'Desligado';
    }
    const padBadge = $('#ob-pad-badge');
    if (padBadge) {
      const connected = $('#pad-indicator')?.classList.contains('connected');
      padBadge.textContent = connected ? `🎮 Controle Conectado (${$('#pad-label')?.textContent || 'XInput'})` : '⌨ Teclado ativo — conecte um controle para testar';
    }
    renderOnboardingScanStats();
  }

  function flashOnboardingPadKey(action) {
    const map = { lb: 'prevTab', rb: 'nextTab' };
    const act = map[action] || action;
    const keyEl = document.querySelector(`#ob-pad-buttons [data-ob-act="${act}"]`);
    if (keyEl) {
      keyEl.classList.add('lit');
      setTimeout(() => keyEl.classList.remove('lit'), 320);
    }
    const last = $('#ob-pad-last');
    if (last) last.textContent = `Último comando detectado: ${String(action).toUpperCase()} ✓`;
    triggerLumiBounce(`Opa! Recebi o comando <strong>${String(action).toUpperCase()}</strong> perfeitamente! Seu controle está 100% pronto para jogar.`);
    SFX.move();
  }

  function openOnboardingWizard() {
    obState.step = 0;
    renderOnboardingSkinGrid();
    updateOnboardingStepUi();
    $('#onboarding-modal')?.classList.remove('hidden');
    SFX.drawer();
  }

  function closeOnboardingWizard(markDone = true) {
    $('#onboarding-modal')?.classList.add('hidden');
    if (markDone && !state.prefs.onboardingCompleted) {
      state.prefs.onboardingCompleted = true;
      savePrefs();
    }
  }

  $('#btn-open-onboarding')?.addEventListener('click', openOnboardingWizard);
  $('#btn-ob-skip')?.addEventListener('click', () => { SFX.back(); closeOnboardingWizard(true); });
  $('#btn-ob-prev')?.addEventListener('click', () => { if (obState.step > 0) { obState.step--; SFX.move(); updateOnboardingStepUi(); } });
  $('#btn-ob-next')?.addEventListener('click', () => { if (obState.step < 3) { obState.step++; SFX.confirm(); updateOnboardingStepUi(); } });
  $('#btn-ob-finish')?.addEventListener('click', () => { SFX.confirm(); closeOnboardingWizard(true); showToast('🚀 Tudo pronto!', 'Bem-vindo ao LumeStation!'); });
  $('#btn-ob-rescan')?.addEventListener('click', async () => {
    SFX.confirm();
    const btn = $('#btn-ob-rescan');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Detectando jogos e lojas...'; }
    const res = await invoke('library:refresh');
    if (res?.games) state.games = res.games;
    if (res?.accounts) state.accounts = res.accounts;
    renderHome();
    renderLibrary();
    renderStores();
    renderOnboardingScanStats();
    if (btn) { btn.disabled = false; btn.textContent = '✓ Biblioteca Atualizada!'; setTimeout(() => { btn.textContent = '🔍 Detectar Jogos & Lojas Agora'; }, 2200); }
    showToast('Varredura concluída', `${state.games.length} jogo(s) detectados sem mover nenhum arquivo!`);
  });
  $('#btn-ob-open-stores')?.addEventListener('click', () => {
    closeOnboardingWizard(true);
    switchTab('lojas');
    applyStoresSubTab('accounts');
  });
  $('#btn-ob-bp-toggle')?.addEventListener('click', async () => {
    const next = !state.prefs.bigPicture;
    state.prefs.bigPicture = next;
    await invoke('window:bigpicture', { enabled: next });
    applyPrefs();
    updateOnboardingStepUi();
    if (next) SFX.bigPictureEnter(); else SFX.bigPictureExit();
  });

  function showReturnCurtain(closedGameName) {
    const splash = $('#orbit-launch-overlay');
    if (!splash || !closedGameName) return;
    $('#orbit-launch-title').textContent = 'Bem-vindo de volta ao LumeStation';
    $('#orbit-launch-pill').textContent = `✓ Sessão encerrada: ${closedGameName}`;
    splash.classList.remove('hidden');
    setTimeout(() => splash.classList.add('hidden'), 3000);
  }

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) stopXmbAmbient();
    else syncXmbAmbientAudio();
  });

  // Trophies Sync Button & Fase 2 Sub-tabs (Troféus | Meus Números | Galeria)
  $('#btn-trophies-sync')?.addEventListener('click', syncTrophies);

  const fase2State = { trTab: 'trophies', gallery: [], lightboxPath: null };

  function openShotLightbox(url, title, filePath) {
    const lb = $('#shot-lightbox');
    if (!lb) return;
    fase2State.lightboxPath = filePath || null;
    $('#shot-lb-img').src = url || '';
    $('#shot-lb-title').textContent = title || 'Captura de Tela';
    $('#btn-shot-lb-folder')?.classList.toggle('hidden', !filePath);
    lb.classList.remove('hidden');
    SFX.confirm();
  }

  function closeShotLightbox() {
    $('#shot-lightbox')?.classList.add('hidden');
    fase2State.lightboxPath = null;
  }

  $('#btn-shot-lb-close')?.addEventListener('click', () => { SFX.back(); closeShotLightbox(); });
  $('#shot-lightbox')?.addEventListener('click', (e) => { if (e.target.id === 'shot-lightbox') closeShotLightbox(); });
  $('#btn-shot-lb-folder')?.addEventListener('click', () => {
    if (fase2State.lightboxPath) invoke('screenshot:open-folder', { filePath: fase2State.lightboxPath });
  });

  function switchTrophySubTab(tab) {
    fase2State.trTab = tab;
    $$('#trophy-subtabs .pill').forEach((p) => p.classList.toggle('active', p.dataset.trTab === tab));
    $('#trofeus-panel-trophies')?.classList.toggle('hidden', tab !== 'trophies');
    $('#trofeus-panel-stats')?.classList.toggle('hidden', tab !== 'stats');
    $('#trofeus-panel-gallery')?.classList.toggle('hidden', tab !== 'gallery');
    $('#btn-trophies-sync')?.classList.toggle('hidden', tab !== 'trophies');
    if (tab === 'stats') loadPlaytimeStatsView();
    else if (tab === 'gallery') loadGalleryView();
  }

  $$('#trophy-subtabs .pill').forEach((p) => p.addEventListener('click', () => {
    SFX.move();
    switchTrophySubTab(p.dataset.trTab);
  }));

  async function loadPlaytimeStatsView() {
    const res = await invoke('stats:overview');
    const st = res?.stats;
    if (!st) return;

    const kpi = $('#stats-kpi-grid');
    if (kpi) {
      kpi.innerHTML = [
        ['⏱', `${st.totalHours.toLocaleString('pt-BR')} h`, 'Total de Horas Jogadas'],
        ['🎮', `${st.installedGames} / ${st.totalGames}`, 'Jogos Instalados / Total na Biblioteca'],
        ['🚀', `${st.totalSessions}`, 'Sessões Registradas'],
        ['⭐', escapeHtml(st.favoritePlatform || 'PC'), 'Plataforma Favorita']
      ].map(([ic, val, lbl]) => `
        <div class="stats-kpi">
          <div class="stats-kpi-ico">${ic}</div>
          <div><strong>${val}</strong><small>${lbl}</small></div>
        </div>`).join('');
    }

    const topEl = $('#stats-top-games');
    if (topEl) {
      if (!st.topGames?.length) {
        topEl.innerHTML = '<div class="empty-state">Jogue seus títulos pelo LumeStation (ou sincronize a Steam) para preencher o ranking!</div>';
      } else {
        topEl.innerHTML = st.topGames.map((g, i) => `
          <div class="stats-top-row">
            <span class="stats-rank">#${i + 1}</span>
            <img class="stats-top-cover" src="${escapeHtml(g.coverUrl || './lume-icon.svg')}" alt="" onerror="this.src='./lume-icon.svg'" />
            <div class="stats-top-info">
              <div class="stats-top-title">
                <strong>${escapeHtml(g.name)}</strong>
                <span>${g.totalMinutes >= 60 ? `${g.hours} h` : `${g.totalMinutes} min`}${g.plays ? ` · ${g.plays}x` : ''}</span>
              </div>
              <div class="stats-bar"><div class="stats-bar-fill" style="width:${g.barPct}%"></div></div>
            </div>
          </div>`).join('');
      }
    }

    const platEl = $('#stats-platforms');
    if (platEl) {
      platEl.innerHTML = (st.platforms || []).map((p) => `
        <div class="stats-plat-row">
          <div class="stats-plat-head">
            <strong>${escapeHtml(p.label)}</strong>
            <span style="color:var(--muted);">${p.installedCount} inst. / ${p.gameCount} total · <strong style="color:#38bdf8;">${p.hours} h (${p.sharePct}%)</strong></span>
          </div>
          <div class="stats-bar"><div class="stats-bar-fill" style="width:${Math.max(3, p.sharePct)}%"></div></div>
        </div>`).join('') || '<div class="empty-state">Sem dados de plataforma ainda.</div>';
    }

    const sesEl = $('#stats-sessions');
    if (sesEl) {
      if (!st.recentSessions?.length) {
        sesEl.innerHTML = '<div class="empty-state" style="padding:12px;">As próximas partidas abertas pelo LumeStation aparecerão aqui automaticamente.</div>';
      } else {
        sesEl.innerHTML = st.recentSessions.map((s) => {
          const dt = new Date(s.endedAt || s.startedAt).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
          return `<div class="stats-session-row">
            <strong>${escapeHtml(s.gameName)}</strong>
            <span style="color:var(--muted);">${escapeHtml(s.platformLabel)} · <strong style="color:#4ade80;">${s.durationMinutes} min</strong> · ${dt}</span>
          </div>`;
        }).join('');
      }
    }
  }

  function renderGalleryGrid(items) {
    const grid = $('#gal-grid');
    const sel = $('#gal-game-filter');
    const chip = $('#gal-count-chip');
    if (!grid) return;

    const all = items || fase2State.gallery || [];
    if (sel) {
      const prevVal = sel.value || 'all';
      const games = Array.from(new Set(all.map((x) => x.gameName))).sort((a, b) => a.localeCompare(b));
      sel.innerHTML = `<option value="all">Todos os Jogos (${all.length})</option>` +
        games.map((gn) => `<option value="${escapeHtml(gn)}">${escapeHtml(gn)}</option>`).join('');
      if (games.includes(prevVal)) sel.value = prevVal;
    }

    const filter = sel?.value || 'all';
    const filtered = filter === 'all' ? all : all.filter((x) => x.gameName === filter);
    if (chip) chip.textContent = `${filtered.length} captura(s)`;

    if (!filtered.length) {
      grid.innerHTML = `<div class="empty-state" style="grid-column:1/-1; padding:28px;">Nenhuma captura salva ainda.<br><br>Aperte <strong>Ctrl + Shift + S</strong>, <strong>Guide + RB</strong> no controle, ou clique em <strong>📸 Capturar Tela Agora</strong>!</div>`;
      return;
    }

    grid.innerHTML = filtered.map((s) => {
      const dt = new Date(s.capturedAt).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
      return `
        <div class="gal-card">
          <img class="gal-thumb" src="${escapeHtml(s.url)}" alt="${escapeHtml(s.gameName)}" loading="lazy" data-gal-view="${escapeHtml(s.id)}" />
          <div class="gal-foot">
            <div class="gal-meta">
              <strong>${escapeHtml(s.gameName)}</strong>
              <small>${s.width}×${s.height} · ${dt}</small>
            </div>
            <button class="btn-ghost compact" style="padding:5px 8px;" data-gal-open="${escapeHtml(s.id)}" title="Mostrar na pasta">📂</button>
            <button class="btn-ghost danger compact" style="padding:5px 8px;" data-gal-del="${escapeHtml(s.id)}" title="Excluir captura">🗑</button>
          </div>
        </div>`;
    }).join('');

    grid.querySelectorAll('[data-gal-view]').forEach((img) => img.addEventListener('click', () => {
      const hit = filtered.find((x) => x.id === img.dataset.galView);
      if (hit) openShotLightbox(hit.url, `${hit.gameName} (${hit.width}×${hit.height})`, hit.filePath);
    }));
    grid.querySelectorAll('[data-gal-open]').forEach((b) => b.addEventListener('click', () => {
      const hit = filtered.find((x) => x.id === b.dataset.galOpen);
      if (hit) invoke('screenshot:open-folder', { filePath: hit.filePath });
    }));
    grid.querySelectorAll('[data-gal-del]').forEach((b) => b.addEventListener('click', async () => {
      const r = await invoke('screenshot:delete', { id: b.dataset.galDel });
      if (r?.ok) {
        fase2State.gallery = r.items || [];
        renderGalleryGrid(fase2State.gallery);
        SFX.back();
      }
    }));
  }

  async function loadGalleryView() {
    const r = await invoke('screenshot:list', { game: 'all' });
    fase2State.gallery = r?.items || [];
    renderGalleryGrid(fase2State.gallery);
  }

  $('#gal-game-filter')?.addEventListener('change', () => renderGalleryGrid(fase2State.gallery));
  $('#btn-gal-folder')?.addEventListener('click', () => invoke('screenshot:open-folder', {}));
  $('#btn-gal-capture')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('screenshot:capture');
    if (r?.ok) {
      fase2State.gallery = r.gallery || fase2State.gallery;
      renderGalleryGrid(fase2State.gallery);
      showToast('📸 Captura Salva!', r.message || '');
    } else {
      showToast('Erro na Captura', r?.message || 'Falha ao capturar tela.');
    }
  });

  onEvent('gallery:added', (entry) => {
    if (!entry) return;
    fase2State.gallery = [entry, ...(fase2State.gallery || []).filter((x) => x.id !== entry.id)];
    if (state.activeTab === 'trofeus' && fase2State.trTab === 'gallery')
      renderGalleryGrid(fase2State.gallery);
  });

  // Export non-Steam game / Recomp / Emulator to Steam shortcuts.vdf (#19)
  $('#det-btn-export-steam')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const btn = $('#det-btn-export-steam');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Exportando p/ Steam...'; }
    const res = await invoke('steam:export-shortcut', { id: state.detailsGame.id });
    if (btn) {
      btn.disabled = false;
      btn.textContent = res?.ok ? '✓ Exportado para a Steam!' : '🎮 Exportar Atalho p/ Steam';
    }
    if (res?.ok) SFX.confirm();
    showToast(res?.ok ? 'Steam Shortcut Criado 🎮' : 'Exportar p/ Steam', res?.message || '');
  });

  // ═══════════════════ FASE 3: EMULATOR PROGRESS, PER-GAME MODS (#10) & CRASH DOCTOR (#18) ═══════════════════
  onEvent('emu:install-progress', (p) => {
    if (!p) return;
    $('#emu-install-progress')?.classList.remove('hidden');
    if ($('#emu-inst-label')) $('#emu-inst-label').textContent = p.message || 'Instalando emulador...';
    const pct = Math.max(0, Math.min(100, Number(p.pct) || 0));
    if ($('#emu-inst-pct')) $('#emu-inst-pct').textContent = `${pct}%`;
    if ($('#emu-inst-fill')) $('#emu-inst-fill').style.width = `${pct}%`;
  });

  function renderGameModsState(st) {
    const box = $('#det-mods-box');
    if (!box) return;
    if (!st) { box.classList.add('hidden'); return; }
    box.classList.remove('hidden');
    if ($('#det-launch-args')) $('#det-launch-args').value = st.launchArgs || '';
    if ($('#det-mods-dir')) $('#det-mods-dir').textContent = st.modsDir ? `Pasta: ${st.modsDir}` : 'Sem pasta local (somente parâmetros de execução)';
    const mods = st.mods || [];
    const activeCnt = mods.filter((m) => m.enabled).length;
    if ($('#det-mods-count')) $('#det-mods-count').textContent = `${activeCnt}/${mods.length} mod(s) ativo(s)`;
    const listEl = $('#det-mods-list');
    if (!listEl) return;
    if (!mods.length) {
      listEl.innerHTML = `<div class="empty-state" style="padding:10px; font-size:0.8rem;">Nenhum mod/textura HD encontrado ainda. Use <strong>＋ Importar Mod</strong> ou <strong>📂 Pasta Mods</strong> para adicionar.</div>`;
      return;
    }
    listEl.innerHTML = mods.map((m) => `
      <div class="mod-row ${m.enabled ? '' : 'disabled'}">
        <div class="mod-row-meta">
          <strong>${m.kind === 'folder' ? '📁' : '📦'} ${escapeHtml(m.name)}</strong>
          <small>${m.enabled ? '● Ativo' : '○ Desativado'} · ${formatBytes(m.sizeBytes) || (m.kind === 'folder' ? 'Pasta' : 'Arquivo')}</small>
        </div>
        <button class="toggle-btn ${m.enabled ? 'on' : ''}" data-mod-toggle="${escapeHtml(m.name)}" data-mod-next="${m.enabled ? '0' : '1'}">${m.enabled ? 'Ligado' : 'Desligado'}</button>
      </div>`).join('');

    listEl.querySelectorAll('[data-mod-toggle]').forEach((btn) => btn.addEventListener('click', async () => {
      if (!state.detailsGame) return;
      const r = await invoke('mods:toggle', {
        id: state.detailsGame.id,
        modName: btn.dataset.modToggle,
        enable: btn.dataset.modNext === '1'
      });
      if (r?.state) renderGameModsState(r.state);
      if (r?.ok) SFX.confirm();
      showToast('Mods do Jogo', r?.message || '');
    }));
  }

  async function loadGameModsPanel(game) {
    const box = $('#det-mods-box');
    if (!box) return;
    if (!game || (game.installed === false && game.platform !== 'emulator')) {
      box.classList.add('hidden');
      return;
    }
    const r = await invoke('mods:get', { id: game.id });
    if (state.detailsGame?.id !== game.id) return;
    if (r?.ok && r.state) renderGameModsState(r.state);
    else box.classList.add('hidden');
  }

  $('#btn-det-save-args')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const args = $('#det-launch-args')?.value || '';
    const r = await invoke('mods:save-config', { id: state.detailsGame.id, launchArgs: args });
    if (r?.state) renderGameModsState(r.state);
    if (r?.ok) SFX.confirm();
    showToast('Launch Options', r?.message || 'Parâmetros salvos!');
  });
  $('#btn-det-mod-import')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const r = await invoke('mods:import', { id: state.detailsGame.id });
    if (r?.cancelled) return;
    if (r?.state) renderGameModsState(r.state);
    if (r?.ok) SFX.confirm();
    showToast('Importar Mod', r?.message || '');
  });
  $('#btn-det-mod-folder')?.addEventListener('click', () => {
    if (state.detailsGame) invoke('mods:open-folder', { id: state.detailsGame.id });
  });
  $('#btn-det-mod-pickdir')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const r = await invoke('mods:pick-dir', { id: state.detailsGame.id });
    if (r?.cancelled) return;
    if (r?.state) renderGameModsState(r.state);
    if (r?.ok) SFX.confirm();
    showToast('Pasta de Mods', r?.message || '');
  });

  function renderCrashDoctorReport(rep) {
    if (!rep) return;
    if ($('#doctor-summary-text')) $('#doctor-summary-text').textContent = rep.summary || '';
    const rbBtn = $('#btn-update-rollback');
    if (rbBtn) {
      rbBtn.classList.toggle('hidden', !rep.rollbackAvailable);
      if (rep.rollbackVersion) rbBtn.textContent = `⏪ Reverter p/ v${rep.rollbackVersion}`;
    }
    const grid = $('#doctor-checks-list');
    if (grid) {
      const iconOf = (s) => s === 'ok' ? '✅' : (s === 'warn' ? '⚠' : '❌');
      grid.innerHTML = (rep.checks || []).map((c) => `
        <div class="doctor-check-card ${escapeHtml(c.status)}">
          <div class="doctor-check-head">
            <strong>${iconOf(c.status)} ${escapeHtml(c.title)}</strong>
          </div>
          <small>${escapeHtml(c.detail)}</small>
          ${c.actionUrl ? `<div style="margin-top:4px;"><button class="btn-ghost compact" data-doc-url="${escapeHtml(c.actionUrl)}">${escapeHtml(c.actionLabel || '⬇ Baixar')}</button></div>` : ''}
        </div>`).join('');
      grid.querySelectorAll('[data-doc-url]').forEach((b) => b.addEventListener('click', () => {
        invoke('shell:open-url', { url: b.dataset.docUrl });
      }));
    }
    const brokenBox = $('#doctor-broken-box');
    if (brokenBox) {
      const broken = rep.brokenGames || [];
      if (!broken.length) {
        brokenBox.classList.add('hidden');
      } else {
        brokenBox.classList.remove('hidden');
        brokenBox.innerHTML = `<strong>⚠ ${broken.length} jogo(s) com arquivo/ROM ausente no disco:</strong><ul>` +
          broken.map((g) => `<li><strong>${escapeHtml(g.name)}</strong> (${escapeHtml(g.platformLabel)}) — <code>${escapeHtml(g.missingPath)}</code></li>`).join('') +
          `</ul>`;
      }
    }
  }

  async function runCrashDoctor() {
    const btn = $('#btn-doctor-run');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Diagnosticando...'; }
    const r = await invoke('doctor:run');
    if (btn) { btn.disabled = false; btn.textContent = '🩺 Executar Diagnóstico'; }
    if (r?.ok && r.report) {
      renderCrashDoctorReport(r.report);
      SFX.confirm();
      showToast('🩺 Crash Doctor', r.report.summary || 'Diagnóstico concluído.');
    }
  }

  $('#btn-doctor-run')?.addEventListener('click', runCrashDoctor);
  $('#btn-update-rollback')?.addEventListener('click', async () => {
    if (!confirm('Deseja reverter o LumeStation Portable para a versão anterior salva no backup de Rollback? O app será reiniciado.')) return;
    const r = await invoke('update:rollback');
    showToast('Rollback LumeStation', r?.message || '');
  });

  // ═══════════════════ FASE 4: SAVE BACKUPS (#14), CLOUD SYNC (#16) & MULTI-LANGUAGE (#6) ═══════════════════
  $$('#lang-picker button').forEach((btn) => btn.addEventListener('click', () => {
    const lang = btn.dataset.lang || 'pt-BR';
    state.prefs.language = lang;
    savePrefs();
    applyPrefs();
    SFX.confirm();
    const names = { 'pt-BR': 'Português (BR)', 'en-US': 'English', 'es-ES': 'Español' };
    showToast('🌐 Idioma / Language', names[lang] || lang);
  }));

  $('#toggle-auto-save-backup')?.addEventListener('click', () => {
    state.prefs.autoSaveBackup = state.prefs.autoSaveBackup === false;
    savePrefs();
    applyPrefs();
    SFX.confirm();
    showToast('💾 Backup Automático de Saves', state.prefs.autoSaveBackup ? 'Ativado ao fechar cada jogo!' : 'Desativado.');
  });
  $('#btn-sys-open-saves')?.addEventListener('click', () => invoke('saves:open-root'));

  function renderGameSavesState(st) {
    const box = $('#det-saves-box');
    if (!box) return;
    if (!st) { box.classList.add('hidden'); return; }
    box.classList.remove('hidden');
    if ($('#det-saves-dir')) {
      $('#det-saves-dir').textContent = st.saveDir
        ? `Pasta de save: ${st.saveDir}${st.saveDirExists ? '' : ' (não encontrada)'}`
        : 'Pasta de save não detectada automaticamente — clique em 📁 Pasta de Save';
    }
    const list = st.backups || [];
    if ($('#det-saves-count')) $('#det-saves-count').textContent = `${list.length} backup(s)`;
    const listEl = $('#det-saves-list');
    if (!listEl) return;
    if (!list.length) {
      listEl.innerHTML = `<div class="empty-state" style="padding:10px; font-size:0.8rem;">Nenhum backup salvo ainda para este jogo. Clique em <strong>💾 Backup Agora</strong> ou jogue com o backup automático ativado.</div>`;
      return;
    }
    const trigLabel = (tr) => tr === 'auto' ? '⚡ Auto' : (tr === 'pre-restore' ? '🛡 Pré-Restauração' : '💾 Manual');
    listEl.innerHTML = list.map((b) => {
      const dt = b.createdAt ? new Date(b.createdAt).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
      return `
      <div class="mod-row">
        <div class="mod-row-meta">
          <strong>${trigLabel(b.trigger)} · ${escapeHtml(dt)}</strong>
          <small>${b.fileCount || 0} arquivo(s) · ${formatBytes(b.sizeBytes) || '0 KB'}</small>
        </div>
        <div class="save-row-actions">
          <button class="btn-primary compact" data-save-restore="${escapeHtml(b.id)}">⏪ Restaurar</button>
          <button class="btn-ghost compact" data-save-del="${escapeHtml(b.id)}" title="Remover backup">🗑</button>
        </div>
      </div>`;
    }).join('');

    listEl.querySelectorAll('[data-save-restore]').forEach((btn) => btn.addEventListener('click', async () => {
      if (!state.detailsGame) return;
      if (!confirm(`Restaurar este backup de save para "${state.detailsGame.name}"?\n\nUm backup de segurança do seu save atual será criado automaticamente antes de restaurar.`)) return;
      const r = await invoke('saves:restore', { id: state.detailsGame.id, backupId: btn.dataset.saveRestore });
      if (r?.state) renderGameSavesState(r.state);
      if (r?.ok) SFX.confirm();
      showToast('Restaurar Save 💾', r?.message || '');
    }));
    listEl.querySelectorAll('[data-save-del]').forEach((btn) => btn.addEventListener('click', async () => {
      if (!state.detailsGame) return;
      const r = await invoke('saves:delete', { id: state.detailsGame.id, backupId: btn.dataset.saveDel });
      if (r?.state) renderGameSavesState(r.state);
      SFX.back();
    }));
  }

  async function loadGameSavesPanel(game) {
    const box = $('#det-saves-box');
    if (!box) return;
    if (!game || (game.installed === false && game.platform !== 'emulator')) {
      box.classList.add('hidden');
      return;
    }
    const r = await invoke('saves:get', { id: game.id });
    if (state.detailsGame?.id !== game.id) return;
    if (r?.ok && r.state) renderGameSavesState(r.state);
    else box.classList.add('hidden');
  }

  $('#btn-det-save-now')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const btn = $('#btn-det-save-now');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Salvando...'; }
    const r = await invoke('saves:backup', { id: state.detailsGame.id });
    if (btn) { btn.disabled = false; btn.textContent = window.LumeI18n?.t('btn_save_backup_now', '💾 Backup Agora') || '💾 Backup Agora'; }
    if (r?.state) renderGameSavesState(r.state);
    if (r?.ok) SFX.confirm();
    showToast('Backup de Save 💾', r?.message || '');
  });
  $('#btn-det-save-pickdir')?.addEventListener('click', async () => {
    if (!state.detailsGame) return;
    const r = await invoke('saves:pick-dir', { id: state.detailsGame.id });
    if (r?.cancelled) return;
    if (r?.state) renderGameSavesState(r.state);
    if (r?.ok) SFX.confirm();
    showToast('Pasta de Save', r?.message || '');
  });
  $('#btn-det-save-openroot')?.addEventListener('click', () => invoke('saves:open-root'));

  onEvent('saves:backed-up', (entry) => {
    if (entry && state.detailsGame?.id === entry.gameId) loadGameSavesPanel(state.detailsGame);
  });

  // Cloud Sync UI (#16)
  let cloudSyncState = null;
  function renderCloudSyncPanel(st) {
    if (!st) return;
    cloudSyncState = st;
    const mode = st.mode || 'guest';
    $$('#cloud-mode-picker button').forEach((b) => b.classList.toggle('active', b.dataset.cmode === mode));
    $('#cloud-folder-box')?.classList.toggle('hidden', mode !== 'drive_folder');
    $('#cloud-oauth-box')?.classList.toggle('hidden', mode !== 'gdrive_oauth');
    if ($('#cloud-opt-saves')) $('#cloud-opt-saves').checked = st.includeSaveBackups !== false;

    const badge = $('#cloud-status-badge');
    if (badge) {
      badge.className = `tx-status-pill ${st.connected ? 'on' : ''}`;
      badge.textContent = mode === 'guest'
        ? '👤 Modo Convidado'
        : (st.connected ? `☁ Conectado (${st.lastPackageSizeKb > 0 ? st.lastPackageSizeKb + ' KB' : 'Pronto'})` : '○ Aguardando Config.');
    }
    const lastDt = st.lastSyncAt ? ` · Última sync: ${new Date(st.lastSyncAt).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })}` : '';
    if ($('#cloud-status-text')) $('#cloud-status-text').textContent = `${st.lastSyncStatus || ''}${lastDt}`;
    if ($('#cloud-folder-label')) $('#cloud-folder-label').textContent = st.syncFolderPath || (st.detectedCloudFolder ? `Detectado: ${st.detectedCloudFolder}` : 'Nenhuma pasta configurada.');

    const detBtn = $('#btn-cloud-use-detected');
    if (detBtn) {
      detBtn.classList.toggle('hidden', !st.detectedCloudFolder || st.syncFolderPath === st.detectedCloudFolder);
      if (st.detectedCloudFolder) detBtn.textContent = `⚡ Usar ${st.detectedCloudFolder}`;
    }
    $('#btn-cloud-disconnect')?.classList.toggle('hidden', !st.connected);
    if ($('#btn-cloud-upload')) $('#btn-cloud-upload').disabled = mode === 'guest';
    if ($('#btn-cloud-download')) $('#btn-cloud-download').disabled = mode === 'guest';
  }

  $$('#cloud-mode-picker button').forEach((btn) => btn.addEventListener('click', async () => {
    const mode = btn.dataset.cmode;
    const r = await invoke('cloud:configure', { mode });
    if (r?.status) renderCloudSyncPanel(r.status);
    SFX.move();
  }));
  $('#cloud-opt-saves')?.addEventListener('change', async (e) => {
    const r = await invoke('cloud:configure', { includeSaveBackups: !!e.target.checked });
    if (r?.status) renderCloudSyncPanel(r.status);
  });
  $('#btn-cloud-use-detected')?.addEventListener('click', async () => {
    if (!cloudSyncState?.detectedCloudFolder) return;
    const r = await invoke('cloud:configure', { mode: 'drive_folder', syncFolderPath: cloudSyncState.detectedCloudFolder });
    if (r?.status) renderCloudSyncPanel(r.status);
    SFX.confirm();
    showToast('☁ Pasta Nuvem Conectada', cloudSyncState.detectedCloudFolder);
  });
  $('#btn-cloud-pick-folder')?.addEventListener('click', async () => {
    const r = await invoke('cloud:pick-folder');
    if (r?.cancelled) return;
    if (r?.status) renderCloudSyncPanel(r.status);
    if (r?.ok) SFX.confirm();
    showToast('☁ Pasta Nuvem', r?.message || '');
  });
  $('#btn-cloud-save-oauth')?.addEventListener('click', async () => {
    const cid = $('#cloud-google-cid')?.value || '';
    const csec = $('#cloud-google-csec')?.value || '';
    const r = await invoke('cloud:configure', { mode: 'gdrive_oauth', googleClientId: cid, googleClientSecret: csec });
    if (r?.status) renderCloudSyncPanel(r.status);
    SFX.confirm();
    showToast('Google OAuth2', 'Credenciais salvas localmente.');
  });
  $('#btn-cloud-connect-google')?.addEventListener('click', async () => {
    const cid = $('#cloud-google-cid')?.value || '';
    const csec = $('#cloud-google-csec')?.value || '';
    if (cid) await invoke('cloud:configure', { mode: 'gdrive_oauth', googleClientId: cid, googleClientSecret: csec });
    showToast('Google Drive', 'Abrindo login seguro no navegador...');
    const r = await invoke('cloud:connect-google');
    if (r?.status) renderCloudSyncPanel(r.status);
    if (r?.ok) SFX.confirm();
    showToast('Google Drive', r?.message || '');
  });
  $('#btn-cloud-disconnect')?.addEventListener('click', async () => {
    const r = await invoke('cloud:disconnect');
    if (r?.status) renderCloudSyncPanel(r.status);
    SFX.back();
    showToast('Cloud Sync', r?.message || 'Modo Convidado ativado.');
  });
  $('#btn-cloud-upload')?.addEventListener('click', async () => {
    const btn = $('#btn-cloud-upload');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Enviando...'; }
    const r = await invoke('cloud:upload');
    if (btn) { btn.disabled = false; btn.textContent = window.LumeI18n?.t('btn_cloud_upload', '⬆ Enviar p/ Nuvem') || '⬆ Enviar p/ Nuvem'; }
    if (r?.status) renderCloudSyncPanel(r.status);
    if (r?.ok) SFX.confirm();
    showToast('☁ Cloud Sync (Upload)', r?.message || '');
  });
  $('#btn-cloud-download')?.addEventListener('click', async () => {
    if (!confirm('Restaurar preferências, estatísticas, configurações de mods e backups de save da nuvem para este PC?')) return;
    const btn = $('#btn-cloud-download');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Restaurando...'; }
    const r = await invoke('cloud:download');
    if (btn) { btn.disabled = false; btn.textContent = window.LumeI18n?.t('btn_cloud_download', '⬇ Restaurar da Nuvem') || '⬇ Restaurar da Nuvem'; }
    if (r?.status) renderCloudSyncPanel(r.status);
    if (r?.prefs) { state.prefs = { ...state.prefs, ...r.prefs }; applyPrefs(); }
    if (r?.ok) SFX.confirm();
    showToast('☁ Cloud Sync (Download)', r?.message || '');
  });

  // Profile Modal Events
  $('#btn-profile-close')?.addEventListener('click', closeProfileModal);
  $('#profile-modal')?.addEventListener('click', (e) => { if (e.target.id === 'profile-modal') closeProfileModal(); });
  $('#btn-create-profile')?.addEventListener('click', createProfile);
  $('#new-profile-name')?.addEventListener('keydown', (e) => { if (e.key === 'Enter') createProfile(); });
  $$('#new-profile-icons .mini-opt').forEach((b) => b.addEventListener('click', () => {
    state.newProfileIcon = b.dataset.icon;
    $$('#new-profile-icons .mini-opt').forEach((x) => x.classList.toggle('active', x === b));
  }));
  $$('#new-profile-colors .color-opt').forEach((b) => b.addEventListener('click', () => {
    state.newProfileColor = b.dataset.color;
    $$('#new-profile-colors .color-opt').forEach((x) => x.classList.toggle('active', x === b));
  }));
  $('#toggle-ask-profile')?.addEventListener('click', async () => {
    const next = !state.askProfileOnStartup;
    const res = await invoke('profile:ask-startup', { enabled: next });
    if (res && res.ok) {
      state.askProfileOnStartup = !!res.askProfileOnStartup;
      applyPrefs();
    }
  });
  $('#q-profiles')?.addEventListener('click', () => { toggleCentral(false); openProfileModal(); });

  $('#btn-play').addEventListener('click', () => launchGame(state.selectedGame));
  $('#btn-fav').addEventListener('click', () => toggleFavorite(state.selectedGame));
  $('#btn-covers').addEventListener('click', () => openCoversModal(state.selectedGame));
  $('#btn-folder').addEventListener('click', () => state.selectedGame && invoke('game:open-folder', { id: state.selectedGame.id }));
  $('#btn-remove').addEventListener('click', () => removeCustomGame(state.selectedGame));

  // Recomps Events
  function openRecompsWithSort(sort) {
    state.recompSort = sort;
    $$('#recomp-sort-pills button').forEach((b) => b.classList.toggle('active', b.dataset.rsort === sort));
    switchTab('recomps');
    loadRecompCatalog(false);
  }
  let recompTimer = null;
  $('#recomp-search').addEventListener('input', (e) => {
    state.recompSearch = e.target.value;
    clearTimeout(recompTimer);
    recompTimer = setTimeout(() => loadRecompCatalog(false), 200);
  });
  $$('#recomp-sort-pills button').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.recompSort = btn.dataset.rsort;
      $$('#recomp-sort-pills button').forEach((x) => x.classList.toggle('active', x === btn));
      SFX.move();
      loadRecompCatalog(false);
    });
  });
  $('#btn-lib-recomp-new')?.addEventListener('click', () => openRecompsWithSort('new'));
  $('#btn-lib-recomp-top')?.addEventListener('click', () => openRecompsWithSort('top-rated'));
  $('#btn-lib-recomp-all')?.addEventListener('click', () => openRecompsWithSort('popular'));
  $('#btn-recomp-add-local')?.addEventListener('click', addCustomGame);
  $('#btn-recomp-refresh').addEventListener('click', () => loadRecompCatalog(true));
  $('#btn-recomp-site').addEventListener('click', () => invoke('shell:open-url', { url: 'https://recomplauncher.com/' }));
  $('#btn-recomp-gh').addEventListener('click', () => invoke('recomp:open-releases', {}));

  // Library quick insert buttons for Emulators & Recomps (directed to their respective areas)
  $('#btn-lib-insert-emu')?.addEventListener('click', () => {
    switchTab('consoles');
    showToast('Área de Emuladores 🕹', 'Clique em "📂 ＋ ROMs" ou "⚙ ＋ Emulador" no console desejado.');
  });
  $('#btn-lib-insert-recomp')?.addEventListener('click', () => {
    switchTab('recomps');
    showToast('Área de Recomps ⚡', 'Baixe do catálogo RecompLauncher ou clique em "＋ Inserir Recomp Local (.exe)".');
  });
  $('#btn-lib-add-exe')?.addEventListener('click', addCustomGame);

  // Stores Sub-tabs, Live Deals & Comparison Modal Listeners
  $$('#stores-subtabs .pill').forEach((p) => p.addEventListener('click', () => {
    SFX.move();
    applyStoresSubTab(p.dataset.storesTab);
  }));
  let dealsSearchTimer = null;
  $('#deals-search')?.addEventListener('input', (e) => {
    state.dealsSearch = e.target.value;
    clearTimeout(dealsSearchTimer);
    dealsSearchTimer = setTimeout(() => loadStoreDeals(), 320);
  });
  $$('#deals-store-pills .pill').forEach((p) => p.addEventListener('click', () => {
    state.dealsStore = p.dataset.dstore;
    $$('#deals-store-pills .pill').forEach((x) => x.classList.toggle('active', x === p));
    SFX.move();
    loadStoreDeals();
  }));
  $$('#deals-sort-pills button').forEach((b) => b.addEventListener('click', () => {
    state.dealsSort = b.dataset.dsort;
    $$('#deals-sort-pills button').forEach((x) => x.classList.toggle('active', x === b));
    SFX.move();
    loadStoreDeals();
  }));
  $('#btn-deal-close')?.addEventListener('click', () => $('#deal-modal')?.classList.add('hidden'));
  $('#deal-modal')?.addEventListener('click', (e) => { if (e.target.id === 'deal-modal') $('#deal-modal').classList.add('hidden'); });
  $('#btn-deal-buy-best')?.addEventListener('click', () => {
    $('#deal-modal')?.classList.add('hidden');
    SFX.confirm();
    invoke('store:open-browser', { store: state.currentDealBestTab || 'steam', url: state.currentDealBestUrl || '' });
  });
  $('#btn-open-ggdeals-app')?.addEventListener('click', () => {
    SFX.confirm();
    invoke('store:open-browser', { store: 'ggdeals', url: 'https://gg.deals/br/deals/pc/' });
    showToast('GG.deals Brasil 🏆', 'Abrindo melhores promoções PC em R$ dentro do LumeStation...');
  });
  $('#btn-refresh-br-deals')?.addEventListener('click', () => {
    SFX.move();
    loadBrazilFeaturedDeals(true);
  });

  // Stores Scan & Store Library Filter Buttons
  $('#btn-stores-open-browser')?.addEventListener('click', () => {
    SFX.confirm();
    const st = state.selectedStorePanel && state.selectedStorePanel !== 'all' && state.selectedStorePanel !== 'custom' && state.selectedStorePanel !== 'recomp'
      ? state.selectedStorePanel : 'steam';
    invoke('store:open-browser', { store: st });
    showToast('Lojas Integradas 🛒', 'Navegue, resgate jogos grátis e compre direto pelo launcher!');
  });
  $('#btn-stores-scan-auto').addEventListener('click', () => openScanModal(true, false));
  $('#btn-stores-scan-folder').addEventListener('click', () => openScanModal(false, true));
  $('#store-lib-search')?.addEventListener('input', (e) => {
    state.storeLibSearch = e.target.value;
    renderStoreLibraryGrid();
  });
  $$('#store-lib-status-pills .pill').forEach((p) => p.addEventListener('click', () => {
    state.storeLibFilter = p.dataset.stFilter;
    $$('#store-lib-status-pills .pill').forEach((x) => x.classList.toggle('active', x === p));
    renderStoreLibraryGrid();
  }));

  // PC Scan Modal Events
  $('#btn-scan-close').addEventListener('click', closeScanModal);
  $('#btn-scan-cancel').addEventListener('click', closeScanModal);
  $('#scan-modal').addEventListener('click', (e) => { if (e.target.id === 'scan-modal') closeScanModal(); });
  $('#btn-scan-auto').addEventListener('click', () => runPcScan(false));
  $('#btn-scan-pick').addEventListener('click', () => runPcScan(true));
  $('#btn-scan-select-all').addEventListener('click', () => {
    if (state.scanSelected.size === state.scanCandidates.length) state.scanSelected.clear();
    else state.scanCandidates.forEach((c) => state.scanSelected.add(c.exePath));
    renderScanResults();
  });
  $('#btn-scan-import').addEventListener('click', importScannedGames);

  // SteamGridDB Covers Modal & Settings Events
  $('#btn-covers-close').addEventListener('click', closeCoversModal);
  $('#covers-modal').addEventListener('click', (e) => { if (e.target.id === 'covers-modal') closeCoversModal(); });
  // Compact Google / Web Cover Picker Modal listeners
  $('#btn-gcp-close')?.addEventListener('click', () => { closeGoogleCoverPicker(); SFX.back(); });
  $('#google-cover-picker-modal')?.addEventListener('click', (e) => { if (e.target.id === 'google-cover-picker-modal') { closeGoogleCoverPicker(); SFX.back(); } });
  $('#btn-gcp-search')?.addEventListener('click', () => { SFX.move(); loadCurrentGoogleCoverTarget($('#gcp-query')?.value || ''); });
  $('#gcp-query')?.addEventListener('keydown', (e) => { if (e.key === 'Enter') { SFX.move(); loadCurrentGoogleCoverTarget($('#gcp-query')?.value || ''); } });
  $('#btn-gcp-skip')?.addEventListener('click', () => { SFX.move(); gcpState.index++; loadCurrentGoogleCoverTarget(); });
  $('#btn-gcp-local')?.addEventListener('click', async () => {
    const cur = gcpState.queue[gcpState.index];
    if (!cur) return;
    const res = await invoke('covers:pick-local', { gameId: cur.id, kind: 'grid' });
    if (res && res.ok) {
      if (res.color) state.artColors[cur.id] = res.color;
      if (res.games) {
        state.games = res.games;
        renderHome();
        renderLibrary();
        renderStores();
        if (state.activeTab === 'consoles') renderConsolesView();
      }
      SFX.confirm();
      showToast('Capa local aplicada! 🎨', cur.name);
      gcpState.index++;
      loadCurrentGoogleCoverTarget();
    }
  });
  $('#btn-covers-search').addEventListener('click', searchCovers);
  $('#covers-query').addEventListener('keydown', (e) => { if (e.key === 'Enter') searchCovers(); });
  $('#btn-covers-save-key').addEventListener('click', () => saveSteamGridDbKey($('#covers-api-key').value));
  $('#btn-covers-get-key').addEventListener('click', () => invoke('shell:open-url', { url: 'https://www.steamgriddb.com/preferences/api' }));
  $('#btn-covers-local').addEventListener('click', pickLocalCover);
  $$('#covers-kind-picker button').forEach((btn) => {
    btn.addEventListener('click', () => {
      state.coversKind = btn.dataset.kind;
      $$('#covers-kind-picker button').forEach((x) => x.classList.toggle('active', x === btn));
      if (state.coversSelectedProvider) loadCoverAssets(state.coversSelectedProvider);
    });
  });
  $('#mp-prev')?.addEventListener('click', () => triggerMediaHotkey('prev'));
  $('#mp-playpause')?.addEventListener('click', () => triggerMediaHotkey('playpause'));
  $('#mp-next')?.addEventListener('click', () => triggerMediaHotkey('next'));
  $('#mp-min-btn')?.addEventListener('click', toggleMusicPlayerMinimized);
  $('#mp-art')?.addEventListener('click', () => {
    if ($('#lume-music-player')?.classList.contains('minimized')) toggleMusicPlayerMinimized();
    else triggerMediaHotkey('playpause');
  });
  $('#mp-source-pill')?.addEventListener('click', async () => {
    SFX.move();
    const res = await invoke('media:cycle-session');
    if (res?.media) renderMusicPlayer(res.media);
  });

  // Clicking the in-Lume player when overlay was hidden automatically re-enables the Always-On-Top Transparent Overlay!
  $('#lume-music-player')?.addEventListener('click', async (e) => {
    if (audioState.overlay.enabled || audioState.overlay.visible) return;
    if (e.target.closest('input')) return;
    SFX.confirm();
    const r = await invoke('audio:overlay-config', { enabled: true });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
    showToast('Player Sobreposto ✨', 'Sobreposição transparente reativada por cima dos jogos!');
  });

  // Audio Hub & Transparent Game Overlay Listeners
  $('#btn-ao-restore-bg')?.addEventListener('click', () => {
    SFX.confirm();
    invoke('audio:restore-service');
  });
  $$('[data-ao-corner]').forEach((b) => b.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audio:overlay-config', { corner: b.dataset.aoCorner, enabled: true });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
  }));
  $('#btn-ao-toggle')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('audio:overlay-config', { enabled: !audioState.overlay.enabled });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
  });
  $('#btn-ao-reset-pos')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audio:overlay-config', { resetPos: true, enabled: true });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
    showToast('Player Flutuante', 'Posição padrão restaurada.');
  });
  let aoOpacTimer = null;
  $('#ao-opacity-slider')?.addEventListener('input', (e) => {
    const pct = Number(e.target.value || 62);
    if ($('#ao-opacity-val')) $('#ao-opacity-val').textContent = `${pct}%`;
    clearTimeout(aoOpacTimer);
    aoOpacTimer = setTimeout(async () => {
      const r = await invoke('audio:overlay-config', { opacity: pct / 100 });
      if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
    }, 50);
  });
  $('#btn-ao-compact')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audio:overlay-config', { compact: !audioState.overlay.compact });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
  });
  $('#btn-ao-ghost')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audio:overlay-config', { ghost: !audioState.overlay.ghost });
    if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
  });

  $('#btn-la-add-folder')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('local-audio:add-folder');
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
    if (r?.ok) showToast('Músicas do PC', `${r.localAudio?.tracks?.length || 0} faixas carregadas!`);
  });
  $('#btn-la-add-files')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('local-audio:add-files');
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
    if (r?.ok) showToast('Músicas do PC', `${r.localAudio?.tracks?.length || 0} faixas na biblioteca!`);
  });
  $('#btn-la-shuffle')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('local-audio:cmd', { action: 'shuffle' });
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
  });
  $('#btn-la-repeat')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('local-audio:cmd', { action: 'repeat' });
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
  });
  $('#btn-la-stop')?.addEventListener('click', async () => {
    SFX.back();
    const r = await invoke('local-audio:cmd', { action: 'stop' });
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
    if (r?.media) renderMusicPlayer(r.media);
  });
  $('#btn-la-clear')?.addEventListener('click', async () => {
    SFX.back();
    const r = await invoke('local-audio:cmd', { action: 'clear' });
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
    if (r?.media) renderMusicPlayer(r.media);
    showToast('Músicas do PC', 'Lista local limpa.');
  });
  $('#btn-la-tagger')?.addEventListener('click', async () => {
    SFX.confirm();
    const pick = await invoke('tagger:pick-folder');
    if (pick?.ok && pick.folder) {
      openTaggerModal('folder', pick.folder, pick.guessArtist || '', pick.guessAlbum || '');
    }
  });
  $('#btn-la-lyrics')?.addEventListener('click', () => {
    SFX.confirm();
    const la = audioState.local;
    openLyricsModal(la?.artist || '', la?.title || '', la?.album || '', la?.durationSec || 0);
  });
  $('#la-search')?.addEventListener('input', (e) => {
    audioState.search = e.target.value || '';
    renderLocalAudioView();
  });

  // ── Audio CD (CD-DA) + 5-Source Tagger + Lyrics Listeners ──
  $('#btn-cd-scan')?.addEventListener('click', async () => {
    const btn = $('#btn-cd-scan');
    const drive = $('#cd-drive-select')?.value || '';
    SFX.confirm();
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Lendo CD...'; }
    const r = await invoke('audiocd:scan', { drive, forceOnline: true });
    if (btn) { btn.disabled = false; btn.textContent = '💿 Ler CD (Auto-Tag)'; }
    if (r?.audioCd) {
      renderAudioCdView(r.audioCd);
      if (r.audioCd.hasDisc) {
        showToast('💿 CD de Áudio', r.audioCd.autoTagMatched
          ? `${r.audioCd.artist} — ${r.audioCd.album} (${r.audioCd.tagSource})`
          : `${r.audioCd.tracks?.length || 0} faixas lidas! Use "🔍 Buscar Banda / Álbum" se quiser taguear manualmente.`);
      } else {
        showToast('💿 Drive de CD', r.audioCd.statusNote || 'Nenhum CD de áudio inserido.');
      }
    }
  });
  $('#btn-cd-manual-tag')?.addEventListener('click', () => {
    SFX.confirm();
    openTaggerModal('cd');
  });
  $('#btn-cd-eject')?.addEventListener('click', async () => {
    SFX.back();
    const r = await invoke('audiocd:cmd', { action: 'eject' });
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    showToast('💿 Drive de CD', 'Bandeja ejetada.');
  });
  $('#btn-cd-play')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('audiocd:cmd', { action: 'playpause' });
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    if (r?.media) renderMusicPlayer(r.media);
  });
  $('#btn-cd-prev')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audiocd:cmd', { action: 'prev' });
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    if (r?.media) renderMusicPlayer(r.media);
  });
  $('#btn-cd-next')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('audiocd:cmd', { action: 'next' });
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    if (r?.media) renderMusicPlayer(r.media);
  });
  $('#btn-cd-stop')?.addEventListener('click', async () => {
    SFX.back();
    const r = await invoke('audiocd:cmd', { action: 'stop' });
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    if (r?.media) renderMusicPlayer(r.media);
  });
  $('#btn-cd-lyrics')?.addEventListener('click', () => {
    SFX.confirm();
    const cd = audioState.cd;
    const curTr = (cd?.tracks || []).find((t) => t.trackNumber === cd?.currentTrack) || (cd?.tracks || [])[0];
    openLyricsModal(curTr?.artist || cd?.artist || '', curTr?.title || '', cd?.album || '', curTr?.durationSec || 0);
  });

  async function triggerCdRip(format) {
    if (!audioState.cd?.hasDisc) {
      showToast('💿 Ripar CD', 'Leia um CD de Áudio primeiro clicando em "Ler CD (Auto-Tag)".');
      return;
    }
    SFX.confirm();
    showToast('💾 Ripando CD', `Iniciando ripagem digital em ${format.toUpperCase()} com tags e capa...`);
    const r = await invoke('audiocd:rip', { format });
    if (r?.localAudio) renderLocalAudioView(r.localAudio);
    if (r?.audioCd) renderAudioCdView(r.audioCd);
    showToast(r?.ok ? '✅ Ripagem Concluída!' : '⚠️ Ripagem de CD', r?.message || 'Processo finalizado.');
  }
  $('#btn-cd-rip-flac')?.addEventListener('click', () => triggerCdRip('flac'));
  $('#btn-cd-rip-mp3')?.addEventListener('click', () => triggerCdRip('mp3'));
  $('#btn-cd-rip-wav')?.addEventListener('click', () => triggerCdRip('wav'));

  // Tagger Modal events
  $('#btn-tagger-close')?.addEventListener('click', () => { SFX.back(); closeTaggerModal(); });
  $('#tagger-modal')?.addEventListener('click', (e) => { if (e.target.id === 'tagger-modal') closeTaggerModal(); });
  $('#btn-tagger-search')?.addEventListener('click', () => { SFX.confirm(); runTaggerSearch(); });
  $('#tagger-artist')?.addEventListener('keydown', (e) => { if (e.key === 'Enter') runTaggerSearch(); });
  $('#tagger-album')?.addEventListener('keydown', (e) => { if (e.key === 'Enter') runTaggerSearch(); });
  $('#tagger-sources')?.querySelectorAll('[data-tag-src]').forEach((btn) => {
    btn.addEventListener('click', () => {
      SFX.move();
      audioState.tagger.source = btn.dataset.tagSrc || 'all';
      $('#tagger-sources')?.querySelectorAll('[data-tag-src]').forEach((b) => b.classList.toggle('active', b === btn));
      if (($('#tagger-artist')?.value || '').trim() || ($('#tagger-album')?.value || '').trim()) {
        runTaggerSearch();
      }
    });
  });
  $('#btn-tagger-pick-folder')?.addEventListener('click', async () => {
    SFX.confirm();
    const pick = await invoke('tagger:pick-folder');
    if (pick?.ok && pick.folder) {
      audioState.tagger.targetMode = 'folder';
      audioState.tagger.folder = pick.folder;
      if ($('#tagger-target-badge')) $('#tagger-target-badge').textContent = `📁 Alvo: Pasta Local — ${pick.folder}`;
      if ($('#tagger-artist') && pick.guessArtist) $('#tagger-artist').value = pick.guessArtist;
      if ($('#tagger-album') && pick.guessAlbum) $('#tagger-album').value = pick.guessAlbum;
    }
  });

  // Lyrics Modal events
  $('#btn-lyrics-close')?.addEventListener('click', () => { SFX.back(); closeLyricsModal(); });
  $('#lyrics-modal')?.addEventListener('click', (e) => { if (e.target.id === 'lyrics-modal') closeLyricsModal(); });
  $('#btn-lyrics-retry')?.addEventListener('click', () => {
    SFX.confirm();
    openLyricsModal($('#lyrics-artist-in')?.value || '', $('#lyrics-title-in')?.value || '');
  });
  $('#lyrics-title-in')?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') openLyricsModal($('#lyrics-artist-in')?.value || '', $('#lyrics-title-in')?.value || '');
  });

  // Music Player Seek Bar & Real Windows Volume Controls
  const seekSlider = $('#mp-seek');
  seekSlider?.addEventListener('mousedown', () => { mpTimeline.seeking = true; });
  seekSlider?.addEventListener('input', () => {
    mpTimeline.seeking = true;
    mpTimeline.pos = Number(seekSlider.value || 0);
    if ($('#mp-time-cur')) $('#mp-time-cur').textContent = fmtMediaSec(mpTimeline.pos);
  });
  seekSlider?.addEventListener('change', async () => {
    const target = Number(seekSlider.value || 0);
    mpTimeline.pos = target;
    mpTimeline.seeking = false;
    await invoke('media:seek', { position: target });
  });

  const volSlider = $('#mp-volume');
  let volTimer = null;
  volSlider?.addEventListener('input', () => {
    mpTimeline.volDragging = true;
    const pct = Number(volSlider.value || 0);
    if ($('#mp-vol-pct')) $('#mp-vol-pct').textContent = `${pct}%`;
    if ($('#mp-mute-btn')) $('#mp-mute-btn').textContent = pct === 0 ? '🔇' : (pct < 45 ? '🔉' : '🔊');
    clearTimeout(volTimer);
    volTimer = setTimeout(() => invoke('media:volume', { percent: pct }), 40);
  });
  volSlider?.addEventListener('change', () => {
    mpTimeline.volDragging = false;
    invoke('media:volume', { percent: Number(volSlider.value || 0) });
  });
  $('#mp-mute-btn')?.addEventListener('click', () => triggerMediaHotkey('mute'));

  // Multimídia & IPTV Event Listeners
  $$('#mm-subtabs .mm-tab').forEach((b) => b.addEventListener('click', () => {
    mmState.subTab = b.dataset.mmTab;
    mmState.category = 'all';
    $$('#mm-subtabs .mm-tab').forEach((x) => x.classList.toggle('active', x === b));
    SFX.move();
    renderMultimediaView();
  }));
  let mmSearchTimer = null;
  $('#mm-search')?.addEventListener('input', (e) => {
    mmState.search = e.target.value;
    clearTimeout(mmSearchTimer);
    mmSearchTimer = setTimeout(() => renderMultimediaView(), 220);
  });
  $('#mm-cat-search')?.addEventListener('input', (e) => {
    mmState.catSearch = e.target.value || '';
    renderMultimediaBrowse();
  });
  $('#mm-source-select')?.addEventListener('change', async (e) => {
    if (!e.target.value) return;
    showToast('IPTV', 'Carregando lista selecionada...');
    const r = await invoke('iptv:load', { sourceId: e.target.value });
    if (r?.overview) mmState.overview = r.overview;
    renderMultimediaView();
    if (r?.message) showToast('IPTV', r.message);
  });
  $('#btn-mm-sources')?.addEventListener('click', openIptvConfigModal);
  $('#btn-mm-empty-add')?.addEventListener('click', openIptvConfigModal);
  $('#btn-mm-empty-streamings')?.addEventListener('click', () => {
    mmState.subTab = 'streamings';
    $$('#mm-subtabs .mm-tab').forEach((x) => x.classList.toggle('active', x.dataset.mmTab === 'streamings'));
    renderMultimediaView();
  });
  $('#btn-stream-add-toggle')?.addEventListener('click', () => $('#stream-add-form')?.classList.toggle('hidden'));
  $('#btn-stream-cancel')?.addEventListener('click', () => $('#stream-add-form')?.classList.add('hidden'));
  $('#btn-stream-save')?.addEventListener('click', () => {
    const name = ($('#stream-new-name')?.value || '').trim();
    let url = ($('#stream-new-url')?.value || '').trim();
    if (!name || !url) { showToast('Streaming', 'Preencha o nome e a URL do site.'); return; }
    if (!/^https?:\/\//i.test(url)) url = `https://${url}`;
    const list = loadStreamingServices();
    list.push({
      id: `custom_${Date.now()}`,
      name,
      badge: name.slice(0, 2).toUpperCase(),
      rgb: '56, 189, 248',
      url,
      pinned: true,
      custom: true,
      desc: url.replace(/^https?:\/\//i, '')
    });
    saveStreamingServices(list);
    $('#stream-new-name').value = '';
    $('#stream-new-url').value = '';
    $('#stream-add-form')?.classList.add('hidden');
    SFX.confirm();
    showToast('Streaming adicionado! 🍿', `${name} fixado no menu TV e pronto para PIP sem bordas.`);
    renderStreamingsView();
  });
  $('#btn-mm-yt-pip')?.addEventListener('click', () => { SFX.confirm(); invoke('media:youtube-pip', {}); });
  $('#btn-mm-empty-ytpip')?.addEventListener('click', () => { SFX.confirm(); invoke('media:youtube-pip', {}); });
  $('#btn-mm-empty-yttv')?.addEventListener('click', () => { SFX.confirm(); invoke('media:youtube-tv'); });

  $('#btn-iptv-cfg-close')?.addEventListener('click', () => $('#iptv-config-modal')?.classList.add('hidden'));
  $('#iptv-config-modal')?.addEventListener('click', (e) => { if (e.target.id === 'iptv-config-modal') $('#iptv-config-modal').classList.add('hidden'); });
  $$('#iptv-type-picker button').forEach((b) => b.addEventListener('click', () => {
    mmState.iptvFormType = b.dataset.itype;
    $$('#iptv-type-picker button').forEach((x) => x.classList.toggle('active', x === b));
    const isM3u = mmState.iptvFormType === 'm3u';
    $('#iptv-xtream-fields')?.classList.toggle('hidden', isM3u);
    $('#iptv-m3u-actions')?.classList.toggle('hidden', !isM3u);
    $('#iptv-server').placeholder = isM3u
      ? 'URL da lista M3U/M3U8 (https://.../lista.m3u8) ou caminho do arquivo local'
      : 'Endereço / DNS (ex: http://servidor.com:8080)';
  }));
  $('#btn-iptv-pick-file')?.addEventListener('click', async () => {
    const r = await invoke('iptv:pick-m3u');
    if (r?.ok && r.path) {
      $('#iptv-server').value = r.path;
      if (!$('#iptv-name').value) $('#iptv-name').value = r.name || 'Lista M3U8 Local';
    }
  });
  $('#btn-iptv-save')?.addEventListener('click', async () => {
    const st = $('#iptv-form-status');
    st.textContent = 'Conectando ao servidor e carregando canais/filmes/séries...';
    const res = await invoke('iptv:add-source', {
      name: $('#iptv-name').value,
      type: mmState.iptvFormType,
      serverUrl: $('#iptv-server').value,
      username: $('#iptv-user').value,
      password: $('#iptv-pass').value
    });
    st.textContent = res?.message || '';
    if (res?.overview) mmState.overview = res.overview;
    renderIptvSourcesList();
    renderMultimediaView();
    if (res?.ok) {
      SFX.confirm();
      showToast('IPTV Conectado! 📡', res.message);
      $('#iptv-name').value = '';
      $('#iptv-server').value = '';
      $('#iptv-user').value = '';
      $('#iptv-pass').value = '';
      $('#iptv-config-modal')?.classList.add('hidden');
    }
  });

  $('#btn-ser-close')?.addEventListener('click', () => $('#iptv-series-modal')?.classList.add('hidden'));
  $('#iptv-series-modal')?.addEventListener('click', (e) => { if (e.target.id === 'iptv-series-modal') $('#iptv-series-modal').classList.add('hidden'); });
  $('#btn-ip-close')?.addEventListener('click', closeIptvPlayer);
  $('#btn-ip-mode')?.addEventListener('click', () => {
    const cur = mmState.currentStream;
    if (!cur) return;
    const nextMode = mmState.currentMode === 'hls' ? 'ts' : 'hls';
    SFX.move();
    showToast('Motor de Vídeo', nextMode === 'ts' ? 'Alternando para MPEG-TS...' : 'Alternando para HLS (.m3u8)...');
    openIptvPlayer(cur, 0, nextMode);
  });
  $('#btn-ip-external')?.addEventListener('click', async () => {
    const cur = mmState.currentStream;
    if (!cur?.streamUrl) return;
    SFX.confirm();
    const r = await invoke('iptv:open-external', { url: cur.streamUrl });
    if (r?.ok) showToast('Player Externo 🎬', `Abrindo no ${r.player || 'player do sistema'}...`);
    else showToast('Erro', r?.error || 'Não foi possível abrir o player externo.');
  });
  $('#ip-vol')?.addEventListener('input', (e) => {
    const vid = $('#iptv-video');
    if (vid) vid.volume = Math.max(0, Math.min(1, Number(e.target.value || 0) / 100));
  });
  $('#btn-ip-to-pip')?.addEventListener('click', () => {
    const cur = mmState.currentStream;
    const vid = $('#iptv-video');
    const pos = vid && Number.isFinite(vid.currentTime) ? vid.currentTime : 0;
    closeIptvPlayer();
    if (!cur) return;
    SFX.confirm();
    invoke('pip:open-stream', {
      id: cur.id, title: cur.title, kind: cur.kind, poster: cur.posterUrl || cur.backdropUrl || '', url: cur.streamUrl, pos
    });
    showToast('Transferido para PIP 🪟', 'Arraste pela barra superior ou redimensione pelas bordas!');
  });

  $('#btn-sys-sgdb-link').addEventListener('click', () => invoke('shell:open-url', { url: 'https://www.steamgriddb.com/preferences/api' }));
  $('#btn-sys-sgdb-save').addEventListener('click', () => saveSteamGridDbKey($('#sys-sgdb-key').value));
  $('#btn-sys-rawg-save')?.addEventListener('click', () => saveRawgApiKey($('#sys-rawg-key')?.value || ''));
  $('#btn-sys-rawg-link')?.addEventListener('click', () => invoke('shell:open-url', { url: 'https://rawg.io/apidocs' }));
  $$('#covers-provider-picker button').forEach((b) => b.addEventListener('click', () => {
    state.coversProvider = b.dataset.cprov || 'all';
    $$('#covers-provider-picker button').forEach((x) => x.classList.toggle('active', x === b));
    SFX.move();
    searchCovers();
  }));
  $('#btn-lib-auto-covers')?.addEventListener('click', runAutoCoversDownload);
  $('#btn-stores-auto-covers')?.addEventListener('click', runAutoCoversDownload);
  $('#btn-sys-auto-covers')?.addEventListener('click', runAutoCoversDownload);
  $('#btn-auto-covers-cancel')?.addEventListener('click', cancelAutoCoversDownload);

  // Context Menu Listeners
  window.addEventListener('click', (e) => {
    if (!e.target.closest('#game-context-menu')) closeContextMenu();
  });
  window.addEventListener('scroll', closeContextMenu, true);
  $$('#game-context-menu .ctx-item').forEach((btn) => {
    btn.addEventListener('click', () => {
      const g = state.ctxGame;
      const act = btn.dataset.ctx;
      closeContextMenu();
      if (!g) return;
      if (act === 'primary') launchGame(g);
      else if (act === 'details') openDetailsModal(g);
      else if (act === 'inspect3d') openShelf3DInspect(g, true);
      else if (act === 'cover-grid') openCoversModal(g, 'grid');
      else if (act === 'cover-hero') openCoversModal(g, 'hero');
      else if (act === 'cover-local-grid' || act === 'cover-local-hero') {
        state.coversGame = g;
        state.coversKind = act === 'cover-local-hero' ? 'hero' : 'grid';
        pickLocalCover();
      }
      else if (act === 'rename') openRenameGameModal(g);
      else if (act === 'folder') {
        invoke('game:open-folder', { id: g.id }).then((r) => {
          if (!r?.ok) showToast('Pasta não encontrada', 'Não foi possível localizar a pasta de instalação.');
        });
      }
      else if (act === 'fav') toggleFavorite(g);
      else if (act === 'remove') removeCustomGame(g);
    });
  });

  // 3D Physical Case Inspector Listeners
  $('#s3d-btn-close')?.addEventListener('click', () => { closeShelf3DInspect(); SFX.back(); });
  $('#s3d-btn-toggle-open')?.addEventListener('click', toggleShelf3DOpen);
  $('#s3d-btn-flip')?.addEventListener('click', toggleShelf3DFlip);
  $('#s3d-disc')?.addEventListener('click', () => launchWithDiscAnim(state.inspect3DGame));
  $('#s3d-disc-play')?.addEventListener('click', () => launchWithDiscAnim(state.inspect3DGame));
  $('#s3d-man-covers')?.addEventListener('click', () => { const g = state.inspect3DGame; closeShelf3DInspect(); if (g) openCoversModal(g, 'grid'); });
  $('#s3d-man-folder')?.addEventListener('click', () => { const g = state.inspect3DGame; if (g) invoke('game:open-folder', { id: g.id }); });
  $('#s3d-man-fav')?.addEventListener('click', () => { const g = state.inspect3DGame; if (g) { toggleFavorite(g); openShelf3DInspect(g, state.inspect3DOpened); } });
  $('#s3d-inspect-modal')?.addEventListener('click', (e) => { if (e.target.id === 's3d-inspect-modal' || e.target.id === 's3d-inspect-arena') { closeShelf3DInspect(); SFX.back(); } });

  // Details Modal Listeners
  $('#btn-details-close')?.addEventListener('click', closeDetailsModal);
  $('#det-btn-play')?.addEventListener('click', () => { const g = state.detailsGame; if (g) launchGame(g); });
  $('#det-btn-trophies')?.addEventListener('click', () => {
    const g = state.detailsGame;
    closeDetailsModal();
    if (g) state.selectedTrophyGameId = g.id;
    switchTab('trofeus');
  });
  $('#det-btn-covers')?.addEventListener('click', () => { const g = state.detailsGame; closeDetailsModal(); if (g) openCoversModal(g, 'grid'); });
  $('#det-btn-hero')?.addEventListener('click', () => { const g = state.detailsGame; closeDetailsModal(); if (g) openCoversModal(g, 'hero'); });
  $('#det-btn-rename')?.addEventListener('click', () => { const g = state.detailsGame; if (g) openRenameGameModal(g); });
  $('#det-btn-folder')?.addEventListener('click', () => { const g = state.detailsGame; if (g) invoke('game:open-folder', { id: g.id }); });
  $('#det-btn-fav')?.addEventListener('click', () => { const g = state.detailsGame; if (g) { toggleFavorite(g); openDetailsModal(g); } });

  // Rename Game Modal Listeners
  $('#btn-rename-close')?.addEventListener('click', () => { closeRenameGameModal(); SFX.back(); });
  $('#btn-rename-cancel')?.addEventListener('click', () => { closeRenameGameModal(); SFX.back(); });
  $('#btn-rename-save')?.addEventListener('click', saveRenameGame);
  $('#rename-game-input')?.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); saveRenameGame(); }
  });
  $('#rename-game-modal')?.addEventListener('click', (e) => {
    if (e.target.id === 'rename-game-modal') { closeRenameGameModal(); SFX.back(); }
  });

  $('#search-input').addEventListener('input', (e) => { state.searchQuery = e.target.value; renderLibrary(); });
  $$('#filter-pills .pill').forEach((p) => p.addEventListener('click', () => {
    const f = p.dataset.filter;
    if (f === 'all') {
      state.libStatus = 'all';
      state.libPlatform = 'all';
      state.libFilter = 'all';
    } else if (LIB_STATUS_FILTERS.has(f)) {
      state.libStatus = state.libStatus === f ? 'all' : f;
      state.libFilter = state.libStatus;
    } else {
      state.libPlatform = state.libPlatform === f ? 'all' : f;
      state.libFilter = state.libPlatform;
    }
    syncLibFilterPillsUi();
    SFX.move();
    renderLibrary();
  }));

  // Settings Controls (Skins, Big Picture, FPS, Toasts, Perf Mode)
  $$('#skin-picker button').forEach((b) => b.addEventListener('click', () => {
    state.prefs.skin = b.dataset.skinOpt;
    state.skinIndex = 0;
    SFX.confirm();
    savePrefs();
    renderHome();
    showToast('Skin aplicada', `Layout ativo: ${state.prefs.skin.toUpperCase()}`);
  }));

  $('#btn-bigpicture-mode')?.addEventListener('click', () => setBigPictureMode(!state.prefs.bigPicture));
  $('#btn-bph-exit')?.addEventListener('click', () => setBigPictureMode(false));
  $('#btn-bph-skin')?.addEventListener('click', () => openSkinSwitcher());
  $('#bp-skin-switcher')?.addEventListener('click', (e) => {
    if (e.target.id === 'bp-skin-switcher') closeSkinSwitcher(false);
  });
  $('#toggle-bigpicture')?.addEventListener('click', () => setBigPictureMode(!state.prefs.bigPicture));

  $('#toggle-fps-overlay')?.addEventListener('click', () => {
    SFX.confirm();
    applyFpsConfig({ enabled: !state.fps.enabled });
  });

  $$('#fps-style-picker button').forEach((b) => b.addEventListener('click', () => {
    SFX.move();
    applyFpsConfig({ style: b.dataset.fstyle });
  }));

  $$('#fps-corner-picker button').forEach((b) => b.addEventListener('click', () => {
    SFX.move();
    applyFpsConfig({ corner: b.dataset.fcorner });
  }));

  let _fpsVisualDebounce = null;
  function queueFpsVisualUpdate() {
    const scPct = Math.max(60, Math.min(160, Number($('#fps-scale-range')?.value || 100)));
    const opPct = Math.max(30, Math.min(100, Number($('#fps-opacity-range')?.value || 94)));
    if ($('#fps-scale-val')) $('#fps-scale-val').textContent = `${scPct}%`;
    if ($('#fps-opacity-val')) $('#fps-opacity-val').textContent = `${opPct}%`;
    clearTimeout(_fpsVisualDebounce);
    _fpsVisualDebounce = setTimeout(() => {
      applyFpsConfig({ scale: scPct / 100, opacity: opPct / 100 });
    }, 60);
  }
  $('#fps-scale-range')?.addEventListener('input', queueFpsVisualUpdate);
  $('#fps-opacity-range')?.addEventListener('input', queueFpsVisualUpdate);
  $('#btn-fps-reset-visual')?.addEventListener('click', () => {
    SFX.move();
    applyFpsConfig({ scale: 1.0, opacity: 0.94 });
  });

  $('#btn-install-presentmon')?.addEventListener('click', installPresentMon);
  $('#btn-grant-etw')?.addEventListener('click', async () => {
    SFX.confirm();
    const res = await invoke('fps:grant-etw');
    if (res) {
      if (res.hasEtwPermission !== undefined) state.fps.hasEtwPermission = !!res.hasEtwPermission;
      applyPrefs();
      showToast(res.ok ? 'ETW Liberado 🔑' : 'Permissão ETW', res.message || '');
    }
  });
  $('#btn-test-toast')?.addEventListener('click', () => { SFX.confirm(); invoke('toast:test'); });
  $('#toggle-native-toasts')?.addEventListener('click', () => {
    state.prefs.nativeToastsEnabled = !(state.prefs.nativeToastsEnabled !== false);
    savePrefs();
  });
  $('#toggle-auto-perf')?.addEventListener('click', () => {
    state.prefs.autoPerformanceMode = !(state.prefs.autoPerformanceMode !== false);
    savePrefs();
  });

  $$('#theme-picker button').forEach((b) => b.addEventListener('click', () => {
    state.prefs.theme = b.dataset.themeOpt;
    SFX.confirm();
    savePrefs();
  }));

  $$('#cover-picker button').forEach((b) => b.addEventListener('click', () => {
    state.prefs.coverStyle = b.dataset.coverOpt;
    SFX.confirm();
    savePrefs();
  }));

  $('#toggle-dynamic-glow').addEventListener('click', () => {
    state.prefs.dynamicCoverGlow = !(state.prefs.dynamicCoverGlow !== false);
    SFX.confirm();
    savePrefs();
  });
  $('#toggle-sounds').addEventListener('click', () => { state.prefs.sounds = !state.prefs.sounds; savePrefs(); });
  $('#toggle-bios').addEventListener('click', () => { state.prefs.bootBios = !state.prefs.bootBios; savePrefs(); });
  $('#toggle-fullscreen').addEventListener('click', toggleFullscreen);
  $('#toggle-clock').addEventListener('click', () => { state.prefs.clock24h = !state.prefs.clock24h; savePrefs(); });

  // Central Media & Quick Tiles
  $$('.media-bar [data-media]').forEach((b) => b.addEventListener('click', () => {
    SFX.move();
    invoke('media:cmd', { action: b.dataset.media });
  }));
  $('#q-youtube')?.addEventListener('click', () => { toggleCentral(false); SFX.confirm(); invoke('media:youtube-tv'); });
  $('#q-gamemode')?.addEventListener('click', () => { toggleCentral(false); toggleGameMode(); });
  $('#q-transmitir')?.addEventListener('click', () => { toggleCentral(false); switchTab('transmitir'); });
  $('#live-pill')?.addEventListener('click', () => { switchTab('transmitir'); applyTxSubTab('live'); });

  // Unified Console / Recomp & System Sub-tabs Listeners
  $$('#cr-subtabs .mm-tab').forEach((b) => b.addEventListener('click', () => {
    SFX.move();
    applyConsoleRecompSubTab(b.dataset.crTab);
  }));
  $$('#sys-subtabs .mm-tab').forEach((b) => b.addEventListener('click', () => {
    SFX.move();
    applySistemaSubTab(b.dataset.sysTab);
  }));
  applySistemaSubTab(state.sysSubTab || 'appearance');

  // Auto Live Metadata (Title / Game / PC Specs / GitHub Link) Listeners
  $('#bc-auto-meta')?.addEventListener('change', async () => {
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    SFX.move();
  });
  $('#bc-include-specs')?.addEventListener('change', async () => {
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    refreshLiveMetadataPreview(true);
    SFX.move();
  });
  $('#bc-title-template')?.addEventListener('input', () => refreshLiveMetadataPreview(false));
  $('#bc-desc-extra')?.addEventListener('input', () => refreshLiveMetadataPreview(false));
  $('#bc-title-template')?.addEventListener('change', () => invoke('broadcast:save-config', readBroadcastFormConfig()));
  $('#bc-desc-extra')?.addEventListener('change', () => invoke('broadcast:save-config', readBroadcastFormConfig()));
  $('#btn-bc-apply-meta')?.addEventListener('click', async () => {
    const btn = $('#btn-bc-apply-meta');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Aplicando...'; }
    const cfg = readBroadcastFormConfig();
    const r = await invoke('broadcast:apply-metadata', { config: cfg });
    if (btn) { btn.disabled = false; btn.textContent = '⚡ Aplicar no Painel Agora'; }
    if (r?.metadata) {
      if ($('#bc-meta-prev-title')) $('#bc-meta-prev-title').textContent = r.metadata.title || '';
      if ($('#bc-meta-prev-desc')) $('#bc-meta-prev-desc').textContent = r.metadata.description || '';
    }
    SFX.confirm();
    showToast('🤖 Metadados da Live', r?.message || 'Título, jogo e descrição enviados para o painel!');
  });

  // Transmitir (Remote Play + Live Broadcast) Event Listeners
  $$('#tx-subtabs .mm-tab').forEach((b) => b.addEventListener('click', () => {
    applyTxSubTab(b.dataset.txTab);
    SFX.move();
  }));
  $('#btn-tx-refresh')?.addEventListener('click', () => { SFX.move(); loadTransmitirView(); showToast('Transmitir', 'Status atualizado!'); });
  $('#btn-tx-diagnose')?.addEventListener('click', async () => {
    showToast('Calibrando Hardware & Rede', 'Medindo upload, latência e encoder da GPU...');
    const r = await invoke('remote:diagnose');
    if (r?.diag) renderTxDiag(r.diag);
    if (r?.status) renderRemoteStatus(r.status);
    SFX.confirm();
    showToast('Diagnóstico concluído!', r?.diag?.summary || '');
  });
  $('#btn-tx-copy-ip')?.addEventListener('click', () => {
    const ip = txState.remoteStatus?.lanIp || txState.diag?.lanIp || '';
    if (ip && navigator.clipboard) {
      navigator.clipboard.writeText(ip).catch(() => {});
      showToast('IP Copiado!', `Cole ${ip} no app Moonlight da sua TV, Xbox, Switch ou Tablet.`);
      SFX.confirm();
    }
  });

  // Consent-gated third-party installers
  $('#btn-apollo-install')?.addEventListener('click', () => requestThirdPartyConsent('apollo'));
  $('#btn-sunshine-install')?.addEventListener('click', () => requestThirdPartyConsent('sunshine'));
  $('#btn-parsec-install')?.addEventListener('click', () => requestThirdPartyConsent('parsec'));
  $('#btn-bc-install-obs-engine')?.addEventListener('click', () => requestThirdPartyConsent('obs'));
  $('#btn-bc-install-ffmpeg')?.addEventListener('click', () => requestThirdPartyConsent('ffmpeg'));
  $('#bc-capture')?.addEventListener('change', () => updateCaptureEngineBanner());
  $('#rec-capture')?.addEventListener('change', () => updateCaptureEngineBanner());
  $('#btn-bc-switch-obs')?.addEventListener('click', async () => {
    if ($('#bc-capture')) $('#bc-capture').value = 'obs';
    updateCaptureEngineBanner();
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    SFX.confirm();
    showToast('Motor OBS Selecionado 🎬', 'Captura Zero-Copy GPU ativada para transmissões em 60 FPS lisos!');
  });
  $('#btn-rec-switch-obs')?.addEventListener('click', async () => {
    if ($('#rec-capture')) $('#rec-capture').value = 'obs';
    updateCaptureEngineBanner();
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    SFX.confirm();
    showToast('Motor OBS Selecionado 🎬', 'Captura Zero-Copy GPU ativada para gravações em 60 FPS lisos!');
  });
  $('#btn-obs-install')?.addEventListener('click', () => requestThirdPartyConsent('obs'));
  $('#btn-hb-install')?.addEventListener('click', () => requestThirdPartyConsent('handbrake'));
  $('#btn-vdd-install')?.addEventListener('click', () => requestThirdPartyConsent('vdd'));

  // Virtual Display & Multi-Screen Controls
  $('#btn-vdd-clone')?.addEventListener('click', async () => {
    const r = await invoke('display:topology', { mode: 'clone' });
    if (r?.status) renderVirtualDisplayStatus(r.status);
    showToast('Telas Duplicadas', r?.message || '');
    SFX.confirm();
  });
  $('#btn-vdd-extend')?.addEventListener('click', async () => {
    const r = await invoke('display:topology', { mode: 'extend' });
    if (r?.status) renderVirtualDisplayStatus(r.status);
    showToast('Telas Estendidas', r?.message || '');
    SFX.move();
  });
  $('#btn-vdd-pc-off')?.addEventListener('click', async () => {
    const r = await invoke('display:monitor-off');
    if (r?.status) renderVirtualDisplayStatus(r.status);
    showToast('Monitor do PC Desligado', r?.message || '');
  });
  $('#btn-vdd-pc-on')?.addEventListener('click', async () => {
    const r = await invoke('display:monitor-restore');
    if (r?.status) renderVirtualDisplayStatus(r.status);
    showToast('Monitor Restaurado', r?.message || '');
    SFX.confirm();
  });

  // Contextual Help Center Listeners
  $('#btn-open-help')?.addEventListener('click', () => openHelpModal());
  $('#btn-tx-help')?.addEventListener('click', () => openHelpModal('transmitir'));
  $('#q-help')?.addEventListener('click', () => { toggleCentral(false); openHelpModal(); });
  $('#btn-help-close')?.addEventListener('click', () => { closeHelpModal(); SFX.back(); });
  $('#help-modal')?.addEventListener('click', (e) => { if (e.target.id === 'help-modal') { closeHelpModal(); SFX.back(); } });
  $$('#help-nav .help-nav-btn').forEach((b) => b.addEventListener('click', () => {
    renderHelpSection(b.dataset.helpSec);
    SFX.move();
  }));

  // Handheld Mode & Power Profile Listeners
  async function toggleHandheldMode() {
    const next = !(state.handheld?.enabled);
    const r = await invoke('handheld:toggle', { enabled: next });
    if (r?.status) renderHandheldStatus(r.status);
    SFX.confirm();
    showToast('Modo Portátil', next ? '📱 Otimização para Legion Go / ROG Ally / Steam Deck ativada!' : 'Modo Desktop restaurado.');
  }
  $('#toggle-handheld')?.addEventListener('click', toggleHandheldMode);
  $('#q-handheld')?.addEventListener('click', toggleHandheldMode);
  $('#battery-pill')?.addEventListener('click', () => switchTab('sistema'));
  $$('#handheld-power-picker button').forEach((b) => b.addEventListener('click', async () => {
    const r = await invoke('handheld:power', { profile: b.dataset.hhPwr });
    if (r?.status) renderHandheldStatus(r.status);
    SFX.confirm();
    showToast('Perfil de Energia', r?.message || '');
  }));

  // In-App Auto-Update Pop-in Listeners
  $('#btn-upd-close')?.addEventListener('click', () => { $('#update-popin')?.classList.add('hidden'); SFX.back(); });
  $('#btn-upd-later')?.addEventListener('click', () => { $('#update-popin')?.classList.add('hidden'); SFX.back(); });
  $('#btn-upd-now')?.addEventListener('click', async () => {
    const btn = $('#btn-upd-now');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Baixando atualização...'; }
    $('#upd-prog-wrap')?.classList.remove('hidden');
    const r = await invoke('update:apply');
    if (!r?.ok) {
      if (btn) { btn.disabled = false; btn.textContent = '⬇ Tentar Novamente'; }
      showToast('Erro na Atualização', r?.message || 'Não foi possível baixar a atualização.');
    } else {
      showToast('Atualizando LumeStation', r.message || 'Reiniciando para aplicar melhorias...');
    }
  });
  $('#btn-sys-check-update')?.addEventListener('click', async () => {
    showToast('Atualizações', 'Consultando última versão no GitHub...');
    const r = await invoke('update:check');
    const upd = r?.update;
    if (upd && upd.updateAvailable) {
      showUpdatePopin(upd);
    } else {
      SFX.confirm();
      showToast('LumeStation Atualizado!', `Você já está na versão mais recente (v${upd?.currentVersion || state.version || '2.7.02'}).`);
    }
  });

  // Output Quality -> smart default bitrate suggestion + Audio Mixer live sliders (Live & Independent Recording)
  $('#bc-quality')?.addEventListener('change', (e) => {
    const q = e.target.value;
    const br = $('#bc-bitrate');
    if (br) {
      if (q === 'ultra') br.value = '8000';
      else if (q === 'high') br.value = '6000';
      else if (q === 'medium') br.value = '4000';
      else if (q === 'low') br.value = '2500';
    }
  });
  $('#bc-audio-mode')?.addEventListener('change', updateAudioMixerVisibility);
  $('#rec-audio-mode')?.addEventListener('change', updateAudioMixerVisibility);
  $('#bc-sys-vol')?.addEventListener('input', (e) => {
    if ($('#bc-sys-vol-lbl')) $('#bc-sys-vol-lbl').textContent = `${e.target.value}%`;
  });
  $('#bc-mic-vol')?.addEventListener('input', (e) => {
    if ($('#bc-mic-vol-lbl')) $('#bc-mic-vol-lbl').textContent = `${e.target.value}%`;
  });
  $('#rec-sys-vol')?.addEventListener('input', (e) => {
    if ($('#rec-sys-vol-lbl')) $('#rec-sys-vol-lbl').textContent = `${e.target.value}%`;
  });
  $('#rec-mic-vol')?.addEventListener('input', (e) => {
    if ($('#rec-mic-vol-lbl')) $('#rec-mic-vol-lbl').textContent = `${e.target.value}%`;
  });

  // Local Maximum-Quality Recording & HandBrake Compression listeners
  $('#btn-rec-pick-folder')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:pick-rec-folder');
    if (r?.ok && r.overview) {
      renderBroadcastOverview(r.overview);
      SFX.confirm();
      showToast('Pasta de Gravação Atualizada', r.folder || '');
    }
  });
  $('#btn-rec-open-folder')?.addEventListener('click', () => invoke('broadcast:open-rec-folder'));
  $('#btn-rec-save')?.addEventListener('click', async () => {
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    SFX.confirm();
    showToast('Gravação Salva', 'Configurações independentes de gravação salvas no perfil.');
  });
  $('#btn-rec-refresh')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:rec-list');
    if (r?.recordings) renderRecordingsList(r.recordings);
    SFX.move();
  });
  async function toggleLocalRecording() {
    const isRec = !!txState.broadcastOv?.stats?.isRecording || !$('#btn-rec-stop')?.classList.contains('hidden');
    if (isRec) {
      const r = await invoke('broadcast:rec-stop');
      if (r?.overview) renderBroadcastOverview(r.overview);
      showToast('Gravação Salva!', r?.message || '');
      SFX.back();
      return;
    }
    const cfg = readBroadcastFormConfig();
    if (cfg.recCaptureEngine === 'obs') {
      if (!txState.broadcastOv?.obs?.installed) {
        requestThirdPartyConsent('obs');
        return;
      }
    } else if (!txState.broadcastOv?.ffmpegInstalled) {
      requestThirdPartyConsent('ffmpeg');
      return;
    }
    showToast('Iniciando Gravação...', cfg.recCaptureEngine === 'obs'
      ? 'Inicializando Motor OBS Zero-Copy GPU em qualidade máxima...'
      : 'Capturando em qualidade máxima na pasta escolhida...');
    const r = await invoke('broadcast:rec-start', { config: cfg });
    if (r?.overview) renderBroadcastOverview(r.overview);
    if (!r?.ok && r?.message === 'OBS_NOT_INSTALLED') {
      requestThirdPartyConsent('obs');
      return;
    }
    showToast(r?.ok ? '⏺ Gravando (Zero-Copy GPU)!' : 'Erro ao gravar', r?.message || '');
    if (r?.ok) SFX.confirm();
  }
  $('#btn-rec-start')?.addEventListener('click', toggleLocalRecording);
  $('#btn-rec-stop')?.addEventListener('click', toggleLocalRecording);
  $('#btn-bc-quick-rec')?.addEventListener('click', toggleLocalRecording);

  $('#btn-hb-pick-video')?.addEventListener('click', async () => {
    if (!txState.broadcastOv?.handBrakeInstalled) {
      requestThirdPartyConsent('handbrake');
      return;
    }
    const pick = await invoke('broadcast:hb-pick-video');
    if (pick?.ok && pick.path) startHandBrakeCompression(pick.path);
  });
  $('#btn-hb-cancel')?.addEventListener('click', async () => {
    await invoke('broadcast:hb-cancel');
    showToast('HandBrake', 'Compressão cancelada.');
    SFX.back();
  });
  $('#btn-consent-close')?.addEventListener('click', () => { closeConsentModal(); SFX.back(); });
  $('#btn-consent-cancel')?.addEventListener('click', () => { closeConsentModal(); SFX.back(); });
  $('#btn-consent-accept')?.addEventListener('click', executeConsentedInstall);
  $('#thirdparty-consent-modal')?.addEventListener('click', (e) => {
    if (e.target.id === 'thirdparty-consent-modal') { closeConsentModal(); SFX.back(); }
  });

  // Remote Play Host actions
  $('#btn-apollo-start')?.addEventListener('click', async () => {
    const r = await invoke('remote:start-host', { hostId: 'apollo' });
    if (r?.status) renderRemoteStatus(r.status);
    showToast('Apollo Host', r?.message || '');
  });
  $('#btn-apollo-stop')?.addEventListener('click', async () => {
    const r = await invoke('remote:stop-host', { hostId: 'apollo' });
    if (r?.status) renderRemoteStatus(r.status);
    showToast('Apollo Host', r?.message || '');
  });
  $('#btn-apollo-autoconfig')?.addEventListener('click', async () => {
    showToast('Auto-Configurando Apollo', 'Aplicando encoder GPU, rede e cadastro no Moonlight...');
    const r = await invoke('remote:auto-config', { hostId: 'apollo' });
    if (r?.status) renderRemoteStatus(r.status);
    showToast(r?.ok ? 'Apollo Calibrado!' : 'Aviso', r?.message || '');
  });
  $('#btn-apollo-pin')?.addEventListener('click', () => invoke('remote:open-pin', { url: 'https://localhost:47990/pin' }));
  $('#btn-sunshine-start')?.addEventListener('click', async () => {
    const r = await invoke('remote:start-host', { hostId: 'sunshine' });
    if (r?.status) renderRemoteStatus(r.status);
    showToast('Sunshine Host', r?.message || '');
  });
  $('#btn-sunshine-autoconfig')?.addEventListener('click', async () => {
    const r = await invoke('remote:auto-config', { hostId: 'sunshine' });
    if (r?.status) renderRemoteStatus(r.status);
    showToast(r?.ok ? 'Sunshine Calibrado!' : 'Aviso', r?.message || '');
  });
  $('#btn-sunshine-pin')?.addEventListener('click', () => invoke('remote:open-pin', { url: 'https://localhost:47990/pin' }));
  $('#btn-parsec-launch')?.addEventListener('click', async () => {
    const r = await invoke('remote:launch-parsec');
    if (r?.status) renderRemoteStatus(r.status);
    showToast('Parsec', r?.message || '');
  });
  $('#btn-parsec-tune')?.addEventListener('click', async () => {
    const r = await invoke('remote:auto-config');
    if (r?.status) renderRemoteStatus(r.status);
    showToast('Parsec Calibrado', r?.message || '');
  });

  // Live Broadcast actions (Mode 1 Console + Mode 2 OBS)
  $$('#bc-mode-picker button').forEach((b) => b.addEventListener('click', () => {
    applyBroadcastMode(b.dataset.bcMode);
    invoke('broadcast:save-config', readBroadcastFormConfig());
    SFX.move();
  }));
  $$('#bc-platforms .bc-plat-btn').forEach((b) => b.addEventListener('click', async () => {
    // Save current platform's key before switching so per-platform keys are never lost
    const prevCfg = readBroadcastFormConfig();
    await invoke('broadcast:save-config', prevCfg);

    const plat = b.dataset.bcPlat;
    applyBroadcastPlatform(plat);
    const savedKeys = txState.broadcastOv?.config?.platformStreamKeys || {};
    const savedUrls = txState.broadcastOv?.config?.platformServerUrls || {};
    if (prevCfg.platform && prevCfg.streamKey) savedKeys[prevCfg.platform] = prevCfg.streamKey;
    if (prevCfg.platform && prevCfg.customServerUrl) savedUrls[prevCfg.platform] = prevCfg.customServerUrl;
    if ($('#bc-stream-key')) $('#bc-stream-key').value = savedKeys[plat] || '';
    if ($('#bc-server-url')) $('#bc-server-url').value = savedUrls[plat] || '';
    if (plat === 'instagram' && $('#bc-aspect')) {
      $('#bc-aspect').value = '9:16';
      updateUltrawide169Ui(false);
    }
    const r = await invoke('broadcast:save-config', readBroadcastFormConfig());
    if (r?.config && txState.broadcastOv) txState.broadcastOv.config = r.config;
    if (r?.recommendation) renderBroadcastRecommendation(r.recommendation, txState.broadcastOv);
    SFX.move();
  }));
  $('#btn-bc-connect-account')?.addEventListener('click', async () => {
    const activePlat = $('#bc-platforms .bc-plat-btn.active')?.dataset.bcPlat || 'youtube';
    SFX.confirm();
    showToast('Conectando Conta...', 'Faça login no site oficial — o LumeStation capturará sua chave e configurará a live automaticamente!');
    await invoke('broadcast:connect-account', { platform: activePlat });
  });
  $('#btn-bc-open-studio')?.addEventListener('click', async () => {
    const activePlat = $('#bc-platforms .bc-plat-btn.active')?.dataset.bcPlat || 'youtube';
    SFX.move();
    await invoke('broadcast:open-studio', { platform: activePlat });
  });
  $('#btn-bc-test-rtmp')?.addEventListener('click', async () => {
    const cfg = readBroadcastFormConfig();
    showToast('Testando Conexão RTMP...', 'Validando chave e servidor da plataforma (2s)...');
    const r = await invoke('broadcast:test-rtmp', { config: cfg });
    if (r?.ok) SFX.confirm();
    showToast(r?.ok ? 'Conexão RTMP Aprovada!' : 'Falha na Conexão RTMP', r?.message || '');
  });
  $('#btn-bc-multistream-toggle')?.addEventListener('click', async () => {
    const next = !txState.multistreamEnabled;
    const chosen = $$('#bc-multi-targets [data-multi-plat]:checked').map((cb) => cb.dataset.multiPlat);
    updateMultistreamUi(next, chosen);
    const r = await invoke('broadcast:save-config', readBroadcastFormConfig());
    if (r?.config && txState.broadcastOv) txState.broadcastOv.config = r.config;
    SFX.confirm();
    showToast(
      next ? '📡 Multistream Ativado!' : 'Multistream Desativado',
      next ? 'Selecione 2+ plataformas com chave salva para transmitir simultaneamente!' : 'Transmitindo apenas para a plataforma selecionada.'
    );
  });
  $$('#bc-multi-targets [data-multi-plat]').forEach((cb) => cb.addEventListener('change', async () => {
    const chosen = $$('#bc-multi-targets [data-multi-plat]:checked').map((x) => x.dataset.multiPlat);
    updateMultistreamUi(txState.multistreamEnabled, chosen);
    const r = await invoke('broadcast:save-config', readBroadcastFormConfig());
    if (r?.config && txState.broadcastOv) txState.broadcastOv.config = r.config;
    SFX.move();
  }));

  $('#btn-bc-ultrawide-169')?.addEventListener('click', async () => {
    const next = !txState.ultrawide169;
    if (next) {
      if ($('#bc-aspect')) $('#bc-aspect').value = '16:9';
      const curRes = $('#bc-res')?.value || 'native';
      if (curRes === 'native' || curRes === '3440x1440' || curRes === '2560x1080') {
        if ($('#bc-res')) $('#bc-res').value = '1920x1080';
      }
    }
    updateUltrawide169Ui(next);
    const r = await invoke('broadcast:save-config', readBroadcastFormConfig());
    if (r?.recommendation) renderBroadcastRecommendation(r.recommendation, txState.broadcastOv);
    SFX.confirm();
    showToast(
      next ? '📺 Padrão 16:9 Ativado!' : 'Conversão 16:9 Desativada',
      next ? 'Saída convertida para 16:9 (YouTube/Twitch) com bordas pretas e sem achatar a imagem!' : 'Usando o formato selecionado manualmente.'
    );
  });
  $('#bc-aspect')?.addEventListener('change', (e) => {
    if (e.target.value !== '16:9' && txState.ultrawide169) updateUltrawide169Ui(false);
    else updateUltrawide169Ui(txState.ultrawide169);
  });
  $('#bc-res')?.addEventListener('change', () => updateUltrawide169Ui(txState.ultrawide169));
  $('#btn-bc-toggle-key')?.addEventListener('click', () => {
    const inp = $('#bc-stream-key');
    if (inp) inp.type = inp.type === 'password' ? 'text' : 'password';
  });
  $('#btn-bc-save')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:save-config', readBroadcastFormConfig());
    if (r?.recommendation) renderBroadcastRecommendation(r.recommendation, txState.broadcastOv);
    SFX.confirm();
    showToast('Live Salva', 'Configurações de transmissão salvas no perfil.');
  });
  async function runAutoOptimizeBroadcast() {
    showToast('Auto-Configurando Live', 'Medindo upload real, GPU e monitor para aplicar a melhor configuração...');
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    const r = await invoke('broadcast:auto-optimize');
    if (r?.diag) renderTxDiag(r.diag);
    if (r?.config && txState.broadcastOv) {
      txState.broadcastOv.config = r.config;
      if (r.recommendation) txState.broadcastOv.recommendation = r.recommendation;
      renderBroadcastOverview(txState.broadcastOv);
    }
    SFX.confirm();
    const uwTxt = r?.config?.ultrawideTo16x9Letterbox ? ' · 16:9 c/ bordas pretas' : '';
    showToast('Melhor Configuração Aplicada!', `${r?.config?.resolution}@${r?.config?.fps}fps · ${r?.config?.bitrateKbps} kbps (${(r?.config?.encoder || '').toUpperCase()}${uwTxt})`);
  }
  $('#btn-bc-apply-best')?.addEventListener('click', runAutoOptimizeBroadcast);
  $('#btn-bc-auto')?.addEventListener('click', runAutoOptimizeBroadcast);
  $('#btn-bc-start')?.addEventListener('click', async () => {
    const cfg = readBroadcastFormConfig();
    if (cfg.captureEngine === 'obs') {
      if (!txState.broadcastOv?.obs?.installed) {
        requestThirdPartyConsent('obs');
        return;
      }
    } else if (!txState.broadcastOv?.ffmpegInstalled) {
      requestThirdPartyConsent('ffmpeg');
      return;
    }
    showToast('Iniciando Live...', cfg.captureEngine === 'obs'
      ? 'Conectando via Motor OBS Zero-Copy GPU (60 FPS lisos)...'
      : 'Conectando ao servidor RTMP com aceleração GPU...');
    const r = await invoke('broadcast:start', { config: cfg });
    if (r?.overview) renderBroadcastOverview(r.overview);
    if (!r?.ok && r?.message === 'OBS_NOT_INSTALLED') {
      requestThirdPartyConsent('obs');
      return;
    }
    showToast(r?.ok ? '🔴 AO VIVO!' : 'Não foi possível iniciar', r?.message || '');
    if (r?.ok) SFX.confirm();
  });
  $('#btn-bc-stop')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:stop');
    if (r?.overview) renderBroadcastOverview(r.overview);
    showToast('Transmissão Encerrada', r?.message || '');
    SFX.back();
  });

  // Mode 2: OBS Studio WebSocket controls
  $('#btn-obs-autoconfig')?.addEventListener('click', async () => {
    await invoke('broadcast:save-config', readBroadcastFormConfig());
    showToast('OBS Studio', 'Gerando perfil calibrado LumeStation + ativando WebSocket v5...');
    const r = await invoke('broadcast:obs-autoconfig');
    if (r?.overview) renderBroadcastOverview(r.overview);
    showToast(r?.ok ? 'Perfil OBS Criado!' : 'Aviso', r?.message || '');
  });
  $('#btn-obs-launch')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:obs-launch', { minimized: false });
    if (r?.overview) renderBroadcastOverview(r.overview);
    showToast('OBS Studio', r?.message || '');
  });
  $('#btn-obs-connect')?.addEventListener('click', async () => {
    const host = ($('#obs-host')?.value || '127.0.0.1').trim();
    const port = Number($('#obs-port')?.value || 4455);
    const password = $('#obs-pass')?.value || '';
    const r = await invoke('broadcast:obs-connect', { host, port, password });
    if (r?.obs) renderObsState(r.obs);
    showToast(r?.ok ? 'OBS Conectado!' : 'Falha na conexão OBS', r?.message || '');
    if (r?.ok) SFX.confirm();
  });
  $('#btn-obs-disconnect')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:obs-disconnect');
    if (r?.overview) renderBroadcastOverview(r.overview);
    showToast('OBS Studio', 'Desconectado do OBS WebSocket.');
  });
  $('#btn-obs-toggle-stream')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:obs-action', { action: 'toggle-stream' });
    if (r?.obs) renderObsState(r.obs);
    showToast('OBS Live', r?.obs?.streaming ? '🔴 Transmissão iniciada no OBS!' : 'Transmissão encerrada no OBS.');
  });
  $('#btn-obs-toggle-rec')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:obs-action', { action: 'toggle-record' });
    if (r?.obs) renderObsState(r.obs);
    showToast('OBS Gravação', r?.obs?.recording ? '⏺ Gravando no OBS!' : 'Gravação salva no OBS.');
  });
  $('#btn-obs-refresh')?.addEventListener('click', async () => {
    const r = await invoke('broadcast:obs-action', { action: 'refresh' });
    if (r?.obs) renderObsState(r.obs);
    SFX.move();
  });
  $('#btn-game-mode-hdr')?.addEventListener('click', () => toggleGameMode());
  $('#btn-sys-gamemode')?.addEventListener('click', () => toggleGameMode());
  $('#btn-sys-gamemode-admin')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('gamemode:elevate');
    if (r && !r.ok) showToast('Modo Administrador', r.message || 'Elevação cancelada.');
  });
  $('#q-fps')?.addEventListener('click', () => { SFX.confirm(); applyFpsConfig({ enabled: !state.fps.enabled }); });
  $('#q-benchmarks')?.addEventListener('click', () => {
    SFX.confirm();
    const nextOn = !(state.fps.enabled && state.fps.style === 'benchmarks');
    applyFpsConfig({ enabled: nextOn, style: 'benchmarks' });
    showToast('Overlay Benchmarks', nextOn ? '📊 Layout RTSS Benchmarks ativado!' : 'Desativado');
  });
  $('#q-bigpicture')?.addEventListener('click', () => { toggleCentral(false); setBigPictureMode(!state.prefs.bigPicture); });
  $('#q-skin')?.addEventListener('click', () => { toggleCentral(false); openSkinSwitcher(); });
  $('#q-perf')?.addEventListener('click', () => { toggleCentral(false); invoke('perf:suspend'); });
  $('#q-fullscreen').addEventListener('click', toggleFullscreen);
  $('#q-sounds').addEventListener('click', () => { state.prefs.sounds = !state.prefs.sounds; savePrefs(); });
  $('#q-theme').addEventListener('click', () => {
    const next = THEMES[(THEMES.indexOf(state.prefs.theme) + 1) % THEMES.length];
    state.prefs.theme = next;
    savePrefs();
    showToast('Tema alterado', `Tema ativo: ${next.toUpperCase()}`);
  });
  $('#q-add').addEventListener('click', () => { toggleCentral(false); addCustomGame(); });

  $('#btn-focus-running')?.addEventListener('click', async () => {
    toggleCentral(false);
    SFX.confirm();
    await invoke('game:focus-running');
  });
  $('#btn-close-running').addEventListener('click', () => stopRunningGameFromUi(false));
  $('#btn-minimize')?.addEventListener('click', () => { toggleCentral(false); invoke('console-os:desktop'); });
  $('#btn-central-power')?.addEventListener('click', () => { toggleCentral(false); openPowerMenu(); });
  $('#btn-quit-hdr')?.addEventListener('click', () => openPowerMenu());
  $('#btn-cos-open-power')?.addEventListener('click', () => openPowerMenu());
  $('#help-search')?.addEventListener('input', (e) => filterHelpManual(e.target.value));

  // ═══════════════════ POWER MENU & WINDOWS SETTINGS SHORTCUTS ═══════════════════
  function openPowerMenu() {
    const isShell = !!cosState.consoleOs?.launchedInShellMode || !cosState.consoleOs?.explorerRunning;
    if ($('#pwr-modal-sub')) {
      $('#pwr-modal-sub').textContent = isShell
        ? 'Modo Shell Real ativo — clique em "Ir para o Windows" para carregar o Desktop (explorer.exe) na hora.'
        : 'Escolha o destino do console ou acesse Wi-Fi, Bluetooth, Som e Vídeo sem sair do LumeStation.';
    }
    $('#power-menu-modal')?.classList.remove('hidden');
    SFX.drawer();
  }
  function closePowerMenu() {
    $('#power-menu-modal')?.classList.add('hidden');
  }
  $('#btn-pwr-close')?.addEventListener('click', () => { closePowerMenu(); SFX.back(); });
  $('#power-menu-modal')?.addEventListener('click', (e) => { if (e.target.id === 'power-menu-modal') { closePowerMenu(); SFX.back(); } });
  $('#btn-pwr-manual')?.addEventListener('click', () => { closePowerMenu(); openHelpModal('consoleos'); });
  $$('[data-win-cfg]').forEach((b) => b.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('system:open-settings', { page: b.dataset.winCfg });
    if (r?.message) showToast('Sistema', r.message);
  }));
  $$('#pwr-grid [data-pwr-act]').forEach((b) => b.addEventListener('click', async () => {
    const act = b.dataset.pwrAct;
    if (act === 'quickresume') {
      closePowerMenu();
      triggerQuickResumeHibernate();
      return;
    }
    if (act === 'reboot-lume-os' && !confirm('Reiniciar o PC direto no LumeStation Console OS (sem explorer.exe) apenas para esta sessão?\n\nNa próxima vez que o PC for ligado, o Windows abrirá normalmente na Área de Trabalho!')) return;
    if (act === 'restart' && !confirm('Tem certeza que deseja REINICIAR o computador agora?')) return;
    if (act === 'shutdown' && !confirm('Tem certeza que deseja DESLIGAR o computador agora?')) return;
    closePowerMenu();
    SFX.confirm();
    const r = await invoke('system:power', { action: act });
    if (r?.consoleOs) renderConsoleOsPanel(r.consoleOs);
    if (r?.message) showToast('Energia', r.message);
  }));

  // ═══════════════════ QUICK RESUME (S4 HIBERNATION + 0% CPU INSTANT SUSPEND) ═══════════════════
  function renderQuickResumeUi(qr) {
    if (!qr) return;
    state.quickResume = qr;

    const badge = $('#qr-hib-badge');
    if (badge) {
      if (qr.antiCheatDetected) {
        badge.textContent = `🛡️ Anti-Cheat ativo (${qr.activeAntiCheat})`;
        badge.style.color = '#fbbf24';
      } else if (qr.hibernationEnabled) {
        badge.textContent = qr.gameSuspended ? `⏸ Pausado: ${qr.suspendedGameName || 'Jogo'}` : '✓ Hibernação S4 Pronta (0% bateria)';
        badge.style.color = qr.gameSuspended ? '#facc15' : '#4ade80';
      } else {
        badge.textContent = '⚠ Hibernação S4 Desativada';
        badge.style.color = '#f87171';
      }
    }
    $('#btn-qr-enable-hib')?.classList.toggle('hidden', !!qr.hibernationEnabled);

    const sBtn = $('#btn-qr-suspend');
    if (sBtn) {
      sBtn.textContent = qr.gameSuspended ? '▶ Retomar Jogo' : '⏸ Pausar (0% CPU)';
      sBtn.classList.toggle('btn-primary', !!qr.gameSuspended);
      sBtn.classList.toggle('btn-ghost', !qr.gameSuspended);
    }

    const pSub = $('#pwr-qr-sub');
    if (pSub) {
      pSub.textContent = state.running?.running && state.running?.name
        ? `Salva ${state.running.name} no SSD · 0% bateria`
        : 'Salva RAM/jogo no SSD · 0% bateria';
    }

    if (state.running?.running && $('#running-pill-name')) {
      $('#running-pill-name').textContent = qr.gameSuspended
        ? `⏸ PAUSADO · ${state.running.name || 'Jogo'}`
        : (state.running.name || 'Jogando');
    }
  }

  async function triggerQuickResumeSuspendToggle() {
    SFX.confirm();
    const r = await invoke('quickresume:toggle-suspend');
    if (r?.quickResume) renderQuickResumeUi(r.quickResume);
    showToast(r?.ok ? '⚡ Quick Suspend' : 'Aviso Quick Suspend', r?.message || '');
  }

  async function triggerQuickResumeHibernate() {
    SFX.confirm();
    const r = await invoke('quickresume:hibernate');
    if (r?.quickResume) renderQuickResumeUi(r.quickResume);
    if (r?.needEnableHibernate) {
      const want = confirm(
        'A Hibernação (S4) do Windows está desativada neste PC.\n\n' +
        'O Quick Resume usa a Hibernação S4 para salvar seu jogo no SSD com 0% de gasto de bateria na mochila!\n\n' +
        'Deseja ativar a Hibernação agora (executa powercfg /hibernate on)?'
      );
      if (want) {
        const er = await invoke('quickresume:enable-hibernate');
        if (er?.quickResume) renderQuickResumeUi(er.quickResume);
        showToast(er?.ok ? '⚡ Hibernação Ativada!' : 'Aviso', er?.message || '');
      }
      return;
    }
    if (r?.message) showToast('⚡ Quick Resume', r.message);
  }

  $('#btn-qr-suspend')?.addEventListener('click', triggerQuickResumeSuspendToggle);
  $('#btn-qr-hibernate')?.addEventListener('click', () => { toggleCentral(false); triggerQuickResumeHibernate(); });
  $('#btn-qr-hib-now')?.addEventListener('click', triggerQuickResumeHibernate);
  $('#btn-qr-enable-hib')?.addEventListener('click', async () => {
    SFX.confirm();
    const r = await invoke('quickresume:enable-hibernate');
    if (r?.quickResume) renderQuickResumeUi(r.quickResume);
    showToast(r?.ok ? '⚡ Hibernação S4 Ativada!' : 'Aviso', r?.message || '');
  });

  // ═══════════════════ QUICK RESUME WAKE PAUSE OVERLAY (WAITS FOR CONTROLLER RECONNECT!) ═══════════════════
  const qrWakeState = { open: false, gameId: null, gameName: '', gameStillAlive: true, padConnected: false, webPadTimer: null, prevWebBtn: false };

  function stopQrWakeWebGamepadPoll() {
    if (qrWakeState.webPadTimer) { clearInterval(qrWakeState.webPadTimer); qrWakeState.webPadTimer = null; }
    qrWakeState.prevWebBtn = false;
  }

  function startQrWakeWebGamepadPoll() {
    stopQrWakeWebGamepadPoll();
    // Dual-layer detection: WebView2 HTML5 Gamepad API (Windows.Gaming.Input + RawInput/HID)
    // complements native XInputBridge so Bluetooth/GameSir/DualSense/Switch controllers ALWAYS wake the screen!
    qrWakeState.webPadTimer = setInterval(() => {
      if (!qrWakeState.open) { stopQrWakeWebGamepadPoll(); return; }
      try {
        const pads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
        if (pads.length > 0) {
          const p = pads[0];
          if (!qrWakeState.padConnected) {
            updateQrWakePadUi(true, p.index || 0);
            SFX.confirm();
          }
          const aOrStart = !!(p.buttons?.[0]?.pressed || p.buttons?.[9]?.pressed);
          if (aOrStart && !qrWakeState.prevWebBtn) {
            qrWakeState.prevWebBtn = true;
            confirmQuickResumeWake();
            return;
          }
          qrWakeState.prevWebBtn = aOrStart;
        }
      } catch {}
    }, 150);
  }

  function updateQrWakePadUi(connected, slot) {
    qrWakeState.padConnected = !!connected;
    const pill = $('#qr-wake-pad-pill');
    const btn = $('#btn-qr-wake-resume');
    const desc = $('#qr-wake-desc');
    if (pill) {
      pill.classList.toggle('ready', !!connected);
      pill.classList.toggle('waiting', !connected);
      pill.textContent = connected
        ? `🟢 Controle #${(slot ?? 0) + 1} Conectado — Pronto!`
        : '🔴 Aguardando reconexão do controle...';
    }
    if (btn) {
      btn.classList.toggle('ready', !!connected);
      if (!qrWakeState.gameStillAlive) {
        btn.textContent = connected ? '▶ Reabrir Jogo Agora (Ⓐ / Start)' : '▶ Reabrir Jogo (Teclado/Mouse)';
      } else {
        btn.textContent = connected
          ? '▶ Despausar e Voltar ao Jogo (Ⓐ / Start)'
          : '⏳ Aguardando Controle... (ou clique p/ Teclado)';
      }
    }
    if (desc && qrWakeState.gameStillAlive) {
      desc.innerHTML = connected
        ? `<strong>Controle conectado e reconhecido!</strong> Aperte <strong>Ⓐ / Start</strong> no controle (ou clique no botão verde) para despausar e voltar para <strong>${escapeHtml(qrWakeState.gameName)}</strong>.`
        : `<strong>${escapeHtml(qrWakeState.gameName)}</strong> continua <strong>PAUSADO com segurança (0% CPU)</strong> após a hibernação. Ligue seu controle agora — o jogo só será despausado quando o controle conectar e você confirmar!`;
    }
  }

  function openQuickResumeWakeOverlay(info) {
    qrWakeState.open = true;
    qrWakeState.gameId = info?.gameId || null;
    qrWakeState.gameName = info?.gameName || 'Seu Jogo';
    qrWakeState.gameStillAlive = info?.gameStillAlive !== false;

    const gObj = (state.games || []).find((g) => g.id === qrWakeState.gameId);
    if ($('#qr-wake-title')) $('#qr-wake-title').textContent = qrWakeState.gameName;
    if ($('#qr-wake-cover')) $('#qr-wake-cover').src = gObj?.coverUrl || gObj?.headerUrl || './lume-icon.svg';
    if (!qrWakeState.gameStillAlive && $('#qr-wake-desc')) {
      $('#qr-wake-desc').innerHTML = `O jogo <strong>${escapeHtml(qrWakeState.gameName)}</strong> foi encerrado pelo Windows durante a hibernação. Conecte seu controle e aperte <strong>Ⓐ / Start</strong> para reabrir imediatamente!`;
    }

    const webPads = navigator.getGamepads ? Array.from(navigator.getGamepads()).filter(Boolean) : [];
    const curPadConnected = webPads.length > 0 || (typeof info?.controllerConnected === 'boolean'
      ? info.controllerConnected
      : ($('#pad-indicator')?.classList.contains('connected') || false));
    updateQrWakePadUi(curPadConnected, webPads[0]?.index || 0);
    $('#qr-wake-modal')?.classList.remove('hidden');
    startQrWakeWebGamepadPoll();
    SFX.drawer();
  }

  function closeQuickResumeWakeOverlay() {
    stopQrWakeWebGamepadPoll();
    qrWakeState.open = false;
    $('#qr-wake-modal')?.classList.add('hidden');
  }

  async function confirmQuickResumeWake() {
    if (!qrWakeState.open) return;
    const alive = qrWakeState.gameStillAlive;
    const gid = qrWakeState.gameId;
    closeQuickResumeWakeOverlay();
    SFX.confirm();
    if (alive) {
      const r = await invoke('quickresume:confirm-resume');
      if (r?.quickResume) renderQuickResumeUi(r.quickResume);
      showToast('⚡ QUICK RESUME', r?.message || 'Voltando ao jogo!');
    } else if (gid) {
      const gObj = (state.games || []).find((g) => g.id === gid);
      if (gObj) launchGame(gObj);
    }
  }

  $('#btn-qr-wake-resume')?.addEventListener('click', confirmQuickResumeWake);
  $('#btn-qr-wake-rescan')?.addEventListener('click', async () => {
    SFX.move();
    const r = await invoke('quickresume:refresh-gamepad');
    if (r?.gamepad) {
      renderGamepadStatus(!!r.gamepad.connected, r.gamepad.slot, r.gamepad.battery);
      updateQrWakePadUi(!!r.gamepad.connected, r.gamepad.slot);
      showToast('Controle XInput', r.gamepad.connected ? `🟢 Controle #${(r.gamepad.slot || 0) + 1} detectado!` : 'Nenhum controle XInput encontrado ainda — verifique Bluetooth/USB.');
    }
  });
  $('#btn-qr-wake-close-game')?.addEventListener('click', async () => {
    closeQuickResumeWakeOverlay();
    await invoke('quickresume:confirm-resume');
    setTimeout(() => stopRunningGameFromUi(false), 250);
  });

  onEvent('quickresume:state', (qr) => renderQuickResumeUi(qr));
  onEvent('quickresume:woke', (info) => {
    if (info?.quickResume) renderQuickResumeUi(info.quickResume);
    openQuickResumeWakeOverlay(info);
  });

  // ═══════════════════ 5-SECOND DUAL-CHOICE BOOT CHOOSER (SHELL MODE) ═══════════════════
  const bootChooserState = { open: false, choice: 'lume', timer: null, secsLeft: 5, isPreview: false };

  function setBootChooserChoice(opt) {
    bootChooserState.choice = opt === 'windows' ? 'windows' : 'lume';
    $('#btn-boot-lume')?.classList.toggle('active', bootChooserState.choice === 'lume');
    $('#btn-boot-windows')?.classList.toggle('active', bootChooserState.choice === 'windows');
  }

  function closeBootChooser(stayInLume = true) {
    if (bootChooserState.timer) { clearInterval(bootChooserState.timer); bootChooserState.timer = null; }
    bootChooserState.open = false;
    $('#shell-boot-chooser')?.classList.add('hidden');
    if (stayInLume && bootChooserState.isPreview) showToast('Prévia Concluída', 'Entrando no LumeStation (Console OS)!');
  }

  function confirmBootChooserChoice() {
    const ch = bootChooserState.choice;
    const isPrev = bootChooserState.isPreview;
    closeBootChooser(ch === 'lume');
    SFX.confirm();
    if (ch === 'windows') {
      if (isPrev) {
        showToast('Prévia — Windows Desktop', 'No boot real, esta opção abre o explorer.exe e fecha o LumeStation automaticamente!');
      } else {
        invoke('system:power', { action: 'boot-windows' });
      }
    }
  }

  function openBootChooser(isPreview = false) {
    bootChooserState.isPreview = !!isPreview;
    bootChooserState.open = true;
    bootChooserState.secsLeft = 5;
    setBootChooserChoice('lume');
    $('#shell-boot-chooser')?.classList.remove('hidden');
    const updateBar = () => {
      const pct = Math.max(0, Math.min(100, (bootChooserState.secsLeft / 5) * 100));
      if ($('#boot-countdown-bar')) $('#boot-countdown-bar').style.width = `${pct}%`;
      const targetName = bootChooserState.choice === 'windows' ? 'Windows (Desktop)' : 'LumeStation (Console OS)';
      if ($('#boot-countdown-txt')) $('#boot-countdown-txt').textContent = `Entrando em ${targetName} em ${bootChooserState.secsLeft}s... (← → ou Controle para trocar)`;
    };
    updateBar();
    if (bootChooserState.timer) clearInterval(bootChooserState.timer);
    bootChooserState.timer = setInterval(() => {
      bootChooserState.secsLeft--;
      if (bootChooserState.secsLeft <= 0) {
        confirmBootChooserChoice();
      } else {
        updateBar();
      }
    }, 1000);
  }

  $('#btn-boot-lume')?.addEventListener('click', () => { setBootChooserChoice('lume'); confirmBootChooserChoice(); });
  $('#btn-boot-windows')?.addEventListener('click', () => { setBootChooserChoice('windows'); confirmBootChooserChoice(); });
  $('#btn-cos-test-bootchooser')?.addEventListener('click', () => { SFX.confirm(); openBootChooser(true); });

  // ═══════════════════ CONSOLE OS & CONFIGURABLE GLOBAL HOTKEYS (v3.1.0 Phase 1) ═══════════════════
  const cosState = {
    consoleOs: null,
    hotkeys: null,
    recordingActionId: null
  };

  function domEventToWin32Vk(e) {
    const code = e.code || '';
    if (/^Key([A-Z])$/.test(code)) return { vk: code.charCodeAt(3), name: code[3] };
    if (/^Digit([0-9])$/.test(code)) return { vk: 0x30 + Number(code[5]), name: code[5] };
    if (/^F([1-9]|1[0-2])$/.test(code)) {
      const n = Number(code.slice(1));
      return { vk: 0x70 + (n - 1), name: `F${n}` };
    }
    const map = {
      Space: [0x20, 'Space'],
      Tab: [0x09, 'Tab'],
      Insert: [0x2D, 'Insert'],
      Delete: [0x2E, 'Delete'],
      Home: [0x24, 'Home'],
      End: [0x23, 'End'],
      PageUp: [0x21, 'PageUp'],
      PageDown: [0x22, 'PageDown'],
      ArrowUp: [0x26, '↑'],
      ArrowDown: [0x28, '↓'],
      ArrowLeft: [0x25, '←'],
      ArrowRight: [0x27, '→'],
      Pause: [0x13, 'Pause'],
      Backquote: [0xC0, '`'],
      Minus: [0xBD, '-'],
      Equal: [0xBB, '=']
    };
    if (map[code]) return { vk: map[code][0], name: map[code][1] };
    return null;
  }

  function stopHotkeyRecording() {
    if (!cosState.recordingActionId) return;
    cosState.recordingActionId = null;
    invoke('hotkeys:suspend', { suspended: false });
    renderHotkeysList();
  }

  function startHotkeyRecording(actionId) {
    if (cosState.recordingActionId === actionId) {
      stopHotkeyRecording();
      return;
    }
    cosState.recordingActionId = actionId;
    invoke('hotkeys:suspend', { suspended: true });
    renderHotkeysList();
  }

  function renderConsoleOsPanel(cos) {
    if (cos) cosState.consoleOs = cos;
    const c = cosState.consoleOs || {};
    const setT = (sel, on) => {
      const el = $(sel);
      if (!el) return;
      el.classList.toggle('on', !!on);
      el.textContent = on ? 'Ligado' : 'Desligado';
    };
    setT('#toggle-cos-enabled', !!c.enabled);
    setT('#toggle-cos-startup', !!c.startWithWindows);
    setT('#toggle-cos-shell', !!c.shellReplaceEnabled);
    setT('#toggle-cos-bootchooser', c.shellBootChooser !== false);
    setT('#toggle-cos-autogamemode', !!c.autoGameModeOnBoot);
    setT('#toggle-cos-returngame', c.returnToLumeOnGameExit !== false);

    const hdrCos = $('#btn-console-os-hdr');
    const hdrCosTxt = $('#btn-console-os-hdr-txt');
    if (hdrCos && hdrCosTxt) {
      hdrCos.classList.toggle('active', !!c.enabled);
      hdrCosTxt.textContent = c.enabled ? '🎮 Modo OS ON' : '🎮 Modo OS';
    }
    const qCos = $('#q-console-os');
    const qCosLbl = $('#q-console-os-lbl');
    if (qCos && qCosLbl) {
      qCos.classList.toggle('active', !!c.enabled);
      qCosLbl.textContent = c.enabled ? 'Modo OS ON' : 'Modo OS';
    }
  }

  function renderHotkeysList(hk) {
    if (hk) cosState.hotkeys = hk;
    const cfg = cosState.hotkeys;
    if (!cfg) return;

    const gBtn = $('#toggle-hk-global');
    if (gBtn) {
      gBtn.classList.toggle('on', cfg.globalEnabled !== false);
      gBtn.textContent = cfg.globalEnabled !== false ? 'Atalhos Ligados' : 'Atalhos Pausados';
    }

    $$('#hk-gamepad-qam-picker button').forEach((b) =>
      b.classList.toggle('active', b.dataset.gpQam === (cfg.gamepadQamMode || 'lb_rb_up'))
    );

    const box = $('#hotkeys-list');
    if (!box) return;
    const list = cfg.bindings || [];
    box.innerHTML = list.map((b) => {
      const isRec = cosState.recordingActionId === b.actionId;
      const hasConflict = !!b.conflictMessage;
      const statusHtml = hasConflict
        ? `<span class="hk-status err">⚠ ${escapeHtml(b.conflictMessage)}</span>`
        : (b.registered
            ? `<span class="hk-status ok">✓ Ativo no Windows</span>`
            : `<span class="hk-status off">○ Desativado</span>`);
      const btnText = isRec ? '⏺ Pressione a combinação...' : (b.displayText || 'Desativado');
      return `
        <div class="hotkey-row ${hasConflict ? 'conflict' : ''}">
          <div class="hk-info">
            <span class="hk-icon">${escapeHtml(b.icon || '⌨')}</span>
            <div>
              <strong>${escapeHtml(b.label)}</strong>
              <small>${escapeHtml(b.description || '')}</small>
              ${statusHtml}
            </div>
          </div>
          <div class="hk-controls">
            <button type="button" class="hk-record-btn ${isRec ? 'recording' : ''}" data-hk-rec="${escapeHtml(b.actionId)}" ${b.fixedEmergency ? 'disabled title="Atalho fixo de segurança do Console OS"' : ''}>${escapeHtml(btnText)}</button>
            ${!b.fixedEmergency ? `<button type="button" class="btn-ghost compact" data-hk-clear="${escapeHtml(b.actionId)}" title="Desativar este atalho">✕</button>` : ''}
          </div>
        </div>
      `;
    }).join('');

    box.querySelectorAll('[data-hk-rec]').forEach((btn) => btn.addEventListener('click', () => {
      SFX.move();
      startHotkeyRecording(btn.dataset.hkRec);
    }));
    box.querySelectorAll('[data-hk-clear]').forEach((btn) => btn.addEventListener('click', async () => {
      const aid = btn.dataset.hkClear;
      if (!cosState.hotkeys) return;
      const target = (cosState.hotkeys.bindings || []).find((x) => x.actionId === aid);
      if (!target) return;
      target.enabled = false;
      target.vk = 0;
      target.keyName = '';
      target.ctrl = false;
      target.alt = false;
      target.shift = false;
      target.win = false;
      const r = await invoke('hotkeys:save', cosState.hotkeys);
      if (r?.hotkeys) renderHotkeysList(r.hotkeys);
      SFX.back();
      showToast('Atalho Desativado', target.label);
    }));
  }

  window.addEventListener('keydown', async (e) => {
    if (!cosState.recordingActionId) return;
    e.preventDefault();
    e.stopImmediatePropagation();

    if (e.key === 'Escape') {
      stopHotkeyRecording();
      SFX.back();
      return;
    }

    // Ignore pure modifier presses until the actual key is pressed
    if (['Control', 'Shift', 'Alt', 'Meta'].includes(e.key)) return;

    const mapped = domEventToWin32Vk(e);
    if (!mapped) {
      showToast('Tecla não suportada', 'Use letras (A-Z), números (0-9), F1-F12, Home, End, Insert, Delete ou Setas.');
      return;
    }

    const isFnKey = mapped.vk >= 0x70 && mapped.vk <= 0x7B;
    if (!isFnKey && !e.ctrlKey && !e.altKey && !e.shiftKey) {
      showToast('Use um Modificador', 'Combine com Ctrl, Alt ou Shift (ou use uma tecla F1–F12) para não atrapalhar jogos!');
      return;
    }

    const aid = cosState.recordingActionId;
    cosState.recordingActionId = null;
    if (!cosState.hotkeys) return;
    const target = (cosState.hotkeys.bindings || []).find((x) => x.actionId === aid);
    if (!target) {
      invoke('hotkeys:suspend', { suspended: false });
      return;
    }

    target.ctrl = !!e.ctrlKey;
    target.alt = !!e.altKey;
    target.shift = !!e.shiftKey;
    target.win = false;
    target.vk = mapped.vk;
    target.keyName = mapped.name;
    target.enabled = true;

    const r = await invoke('hotkeys:save', cosState.hotkeys);
    if (r?.hotkeys) {
      renderHotkeysList(r.hotkeys);
      const updated = (r.hotkeys.bindings || []).find((x) => x.actionId === aid);
      if (updated?.conflictMessage) {
        showToast('Conflito de Atalho ⚠', `${updated.displayText}: ${updated.conflictMessage}`);
      } else {
        SFX.confirm();
        showToast('Atalho Global Salvo ✓', `${target.label} → ${updated?.displayText || ''}`);
      }
    }
  }, true);

  $('#btn-cos-test-qam')?.addEventListener('click', () => {
    SFX.confirm();
    invoke('qam:toggle');
  });
  $('#btn-cos-desktop')?.addEventListener('click', () => {
    SFX.back();
    invoke('console-os:desktop');
  });
  async function updateConsoleOsPatch(patch, toastTitle) {
    const r = await invoke('console-os:save', patch);
    if (r?.consoleOs) renderConsoleOsPanel(r.consoleOs);
    if (r?.prefs) {
      state.prefs = { ...state.prefs, ...r.prefs };
      if (typeof r.fullscreen === 'boolean') state.fullscreen = r.fullscreen;
      applyPrefs();
    }
    SFX.confirm();
    if (r?.message || toastTitle) showToast(toastTitle || 'Console OS', r?.message || 'Configuração aplicada!');
  }
  $('#toggle-cos-enabled')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.enabled);
    updateConsoleOsPatch({ enabled: next }, next ? '🎮 Modo Console OS Ativo!' : 'Modo Console OS Desativado');
  });
  const toggleConsoleOsQuick = () => {
    const next = !(cosState.consoleOs?.enabled);
    updateConsoleOsPatch({ enabled: next }, next ? '🎮 Modo Console OS Ativo!' : 'Modo Console OS Desativado');
  };
  $('#btn-console-os-hdr')?.addEventListener('click', toggleConsoleOsQuick);
  $('#q-console-os')?.addEventListener('click', () => { toggleCentral(false); toggleConsoleOsQuick(); });
  $('#toggle-cos-startup')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.startWithWindows);
    updateConsoleOsPatch({ startWithWindows: next }, 'Inicialização do Windows');
  });
  $('#toggle-cos-shell')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.shellReplaceEnabled);
    if (next) {
      const ok = confirm(
        'Ativar Modo Console OS Real (Substituir Área de Trabalho no Boot)?\n\n' +
        '• Ao ligar o PC nesta conta do Windows, o LumeStation abrirá direto em tela cheia (sem carregar o explorer.exe), igual ao Steam Deck.\n' +
        '• Se a Tela de Escolha (5s) estiver ligada, você poderá escolher pelo controle ou teclado entre LumeStation ou Windows Desktop.\n' +
        '• A qualquer momento, clique em ⏻ → "Ir para o Windows" ou aperte Ctrl + Alt + Shift + D para carregar o Windows normalmente.\n' +
        '• Em emergência extrema do Windows: Ctrl + Shift + Esc → Executar → explorer.exe.\n\n' +
        'Deseja ativar agora? (Reversível em 1 clique!)'
      );
      if (!ok) return;
    }
    updateConsoleOsPatch({ shellReplace: next }, next ? '🔥 Modo Console OS Real (Shell) Ativo!' : 'Modo Shell Desativado');
  });
  $('#toggle-cos-bootchooser')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.shellBootChooser !== false);
    updateConsoleOsPatch({ shellBootChooser: next }, 'Tela de Escolha no Boot');
  });
  $('#toggle-cos-autogamemode')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.autoGameModeOnBoot);
    updateConsoleOsPatch({ autoGameModeOnBoot: next }, 'Modo Jogo no Boot');
  });
  $('#toggle-cos-returngame')?.addEventListener('click', () => {
    const next = !(cosState.consoleOs?.returnToLumeOnGameExit !== false);
    updateConsoleOsPatch({ returnToLumeOnGameExit: next }, 'Retorno Automático ao Console');
  });
  $('#toggle-hk-global')?.addEventListener('click', async () => {
    if (!cosState.hotkeys) return;
    cosState.hotkeys.globalEnabled = cosState.hotkeys.globalEnabled === false;
    const r = await invoke('hotkeys:save', cosState.hotkeys);
    if (r?.hotkeys) renderHotkeysList(r.hotkeys);
    SFX.confirm();
    showToast('Atalhos Globais', cosState.hotkeys.globalEnabled ? 'Atalhos globais ativados!' : 'Atalhos globais pausados (emergência mantido).');
  });
  $('#btn-hk-reset')?.addEventListener('click', async () => {
    const r = await invoke('hotkeys:reset');
    if (r?.hotkeys) renderHotkeysList(r.hotkeys);
    SFX.confirm();
    showToast('Atalhos Restaurados ↺', 'Todos os atalhos voltaram ao padrão.');
  });
  $$('#hk-gamepad-qam-picker button').forEach((b) => b.addEventListener('click', async () => {
    if (!cosState.hotkeys) return;
    cosState.hotkeys.gamepadQamMode = b.dataset.gpQam;
    const r = await invoke('hotkeys:save', cosState.hotkeys);
    if (r?.hotkeys) renderHotkeysList(r.hotkeys);
    SFX.confirm();
    showToast('Controle Atualizado 🎮', b.textContent.trim());
  }));

  // ═══════════════════ SYSTEM OPTIMIZER & EXTREME GAME MODE UI (v3.1.0 Phase 2) ═══════════════════
  const optState = {
    ram: null,
    config: null,
    categories: []
  };

  function fmtMbGb(mb) {
    const n = Number(mb) || 0;
    return n >= 1024 ? `${(n / 1024).toFixed(2)} GB` : `${Math.round(n)} MB`;
  }

  function renderGameModeConfigUi() {
    const cfg = state.gameMode?.config || {};
    const prof = cfg.profile === 'extreme' ? 'extreme' : 'balanced';
    $$('#gm-profile-picker button').forEach((b) =>
      b.classList.toggle('active', b.dataset.gmProf === prof)
    );
    if ($('#gm-opt-browsers')) $('#gm-opt-browsers').checked = cfg.closeBrowsersInExtreme !== false;
    if ($('#gm-opt-ram')) $('#gm-opt-ram').checked = cfg.purgeStandbyRamOnEnable !== false;
    if ($('#gm-opt-explorer')) $('#gm-opt-explorer').checked = !!cfg.suspendExplorerInExtreme;
    if ($('#gm-custom-procs')) $('#gm-custom-procs').value = (cfg.customStopProcesses || []).join(', ');
  }

  function readGameModeConfigForm() {
    const prof = $('#gm-profile-picker button.active')?.dataset.gmProf || 'balanced';
    const rawCustom = ($('#gm-custom-procs')?.value || '')
      .split(/[,;\n]+/)
      .map((s) => s.trim())
      .filter(Boolean);
    return {
      profile: prof,
      closeBrowsersInExtreme: !!$('#gm-opt-browsers')?.checked,
      purgeStandbyRamOnEnable: !!$('#gm-opt-ram')?.checked,
      suspendExplorerInExtreme: !!$('#gm-opt-explorer')?.checked,
      customStopProcesses: rawCustom
    };
  }

  function renderOptimizerRam(ram, cfg) {
    if (ram) optState.ram = ram;
    if (cfg) optState.config = cfg;
    const r = optState.ram;
    const c = optState.config || {};
    if (r) {
      if ($('#opt-ram-used')) $('#opt-ram-used').textContent = fmtMbGb(r.usedMb);
      if ($('#opt-ram-avail')) $('#opt-ram-avail').textContent = fmtMbGb(r.availableMb);
      if ($('#opt-ram-cache')) $('#opt-ram-cache').textContent = fmtMbGb(r.standbyCacheMb);
      if ($('#opt-ram-total')) $('#opt-ram-total').textContent = `${fmtMbGb(r.totalMb)} (${r.memoryLoadPercent || 0}%)`;
      if ($('#opt-ram-bar')) $('#opt-ram-bar').style.width = `${Math.max(0, Math.min(100, r.memoryLoadPercent || 0))}%`;
      if ($('#opt-ram-admin-hint')) {
        $('#opt-ram-admin-hint').textContent = r.isAdmin
          ? '✓ Modo Admin ativo — Purga real da Standby Memory List (ISLC) desbloqueada!'
          : 'Limpa Working Sets normalmente. Clique em "🛡️ Admin" no Modo Jogo acima para desbloquear também a purga da Standby List (ISLC).';
      }
    }
    const tBtn = $('#toggle-opt-auto-ram');
    if (tBtn) {
      tBtn.classList.toggle('on', !!c.autoCleanRamEnabled);
      tBtn.textContent = c.autoCleanRamEnabled ? 'Ligado' : 'Desligado';
    }
    if ($('#opt-auto-threshold') && c.autoCleanMinFreeGb) {
      $('#opt-auto-threshold').value = String(Math.round(c.autoCleanMinFreeGb));
    }
  }

  function renderCacheCategories(cats) {
    optState.categories = cats || [];
    const box = $('#opt-cache-list');
    if (!box) return;
    if (!optState.categories.length) {
      box.innerHTML = `<div class="empty-state" style="padding:14px;">Nenhuma categoria encontrada.</div>`;
      return;
    }
    const totalMb = optState.categories.reduce((acc, c) => acc + (Number(c.sizeMb) || 0), 0);
    if ($('#opt-cache-summary')) {
      $('#opt-cache-summary').textContent = `Análise concluída: ${fmtMbGb(totalMb)} encontrados nas categorias abaixo. Marque o que deseja limpar.`;
    }
    box.innerHTML = optState.categories.map((c) => `
      <label class="opt-cache-row ${c.advancedWarning ? 'warn' : ''}">
        <div style="display:flex; gap:10px; align-items:flex-start; min-width:0; flex:1;">
          <input type="checkbox" data-opt-cat="${escapeHtml(c.id)}" ${c.defaultSelected ? 'checked' : ''} style="margin-top:3px;" />
          <div>
            <strong>${escapeHtml(c.label)}</strong>
            <small>${escapeHtml(c.description || '')}${c.fileCount > 0 ? ` · ${c.fileCount} arquivos` : ''}</small>
          </div>
        </div>
        <span class="opt-cache-size">${c.id === 'recycle_bin' ? 'Lixeira' : fmtMbGb(c.sizeMb)}</span>
      </label>
    `).join('');
  }

  $$('#gm-profile-picker button').forEach((b) => b.addEventListener('click', async () => {
    $$('#gm-profile-picker button').forEach((x) => x.classList.toggle('active', x === b));
    const r = await invoke('gamemode:save-config', readGameModeConfigForm());
    if (r?.gameMode) { state.gameMode = r.gameMode; renderGameModeUI(); }
    SFX.confirm();
    showToast('Perfil Modo Jogo', b.dataset.gmProf === 'extreme'
      ? '🔥 Modo Jogo EXTREMO selecionado (mais agressivo, 100% reversível)!'
      : '⚖ Modo Jogo Equilibrado selecionado.');
  }));
  $('#btn-gm-save-cfg')?.addEventListener('click', async () => {
    const r = await invoke('gamemode:save-config', readGameModeConfigForm());
    if (r?.gameMode) { state.gameMode = r.gameMode; renderGameModeUI(); renderGameModeConfigUi(); }
    SFX.confirm();
    showToast('Modo Jogo Salvo ✓', 'Opções do perfil salvas e prontas para a próxima ativação.');
  });
  ['#gm-opt-browsers', '#gm-opt-ram', '#gm-opt-explorer'].forEach((sel) => {
    $(sel)?.addEventListener('change', async () => {
      const r = await invoke('gamemode:save-config', readGameModeConfigForm());
      if (r?.gameMode) state.gameMode = r.gameMode;
    });
  });

  $('#btn-opt-refresh-ram')?.addEventListener('click', async () => {
    const r = await invoke('optimizer:status');
    if (r?.ok) renderOptimizerRam(r.ram, r.config);
    SFX.move();
  });
  $('#btn-opt-clean-ram')?.addEventListener('click', async () => {
    const btn = $('#btn-opt-clean-ram');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Limpando RAM...'; }
    const r = await invoke('optimizer:clean-ram');
    if (btn) { btn.disabled = false; btn.textContent = '🧹 Limpar RAM Agora'; }
    if (r?.ram) renderOptimizerRam(r.ram, r.config);
    SFX.confirm();
    showToast('Limpeza de RAM 🧹', r?.result?.message || 'Memória otimizada!');
  });
  async function saveAutoRamConfig(nextEnabled) {
    const cfg = {
      autoCleanRamEnabled: typeof nextEnabled === 'boolean' ? nextEnabled : !!(optState.config?.autoCleanRamEnabled),
      autoCleanMinFreeGb: Number($('#opt-auto-threshold')?.value || 4),
      autoCleanIntervalSeconds: 45
    };
    const r = await invoke('optimizer:save-config', cfg);
    if (r?.config) renderOptimizerRam(r.ram, r.config);
    SFX.confirm();
    showToast('Auto-Otimizador RAM', cfg.autoCleanRamEnabled
      ? `Ativo! Limpará automaticamente se a RAM livre cair abaixo de ${cfg.autoCleanMinFreeGb} GB.`
      : 'Auto-limpeza em segundo plano desativada.');
  }
  $('#toggle-opt-auto-ram')?.addEventListener('click', () => saveAutoRamConfig(!(optState.config?.autoCleanRamEnabled)));
  $('#opt-auto-threshold')?.addEventListener('change', () => {
    if (optState.config?.autoCleanRamEnabled) saveAutoRamConfig(true);
  });

  $('#btn-opt-scan-cache')?.addEventListener('click', async () => {
    const box = $('#opt-cache-list');
    if (box) box.innerHTML = `<div class="empty-state" style="padding:14px;">🔍 Analisando arquivos temporários, dumps e cache...</div>`;
    const r = await invoke('optimizer:scan-cache');
    if (r?.ok) renderCacheCategories(r.categories || []);
    SFX.move();
  });
  $('#btn-opt-clean-cache')?.addEventListener('click', async () => {
    const selected = $$('#opt-cache-list [data-opt-cat]:checked').map((el) => el.dataset.optCat);
    if (!selected.length) {
      showToast('Selecione categorias', 'Clique em "🔍 Analisar Cache" e marque ao menos uma opção.');
      return;
    }
    const btn = $('#btn-opt-clean-cache');
    if (btn) { btn.disabled = true; btn.textContent = '⏳ Limpando...'; }
    const r = await invoke('optimizer:clean-cache', { categories: selected });
    if (btn) { btn.disabled = false; btn.textContent = '🗑 Limpar Selecionados'; }
    if (r?.result?.updatedCategories) renderCacheCategories(r.result.updatedCategories);
    SFX.confirm();
    showToast('Cache Limpo 🗑', r?.result?.message || 'Arquivos temporários removidos!');
  });

  // ═══════════════════ VIRTUAL MEMORY (PAGEFILE) & RECOMP VRAM/FPS OPTIMIZER ═══════════════════
  const vmemState = {
    snapshot: null,
    recomps: []
  };

  function renderVirtualMemoryPanel(vm) {
    if (!vm) return;
    vmemState.snapshot = vm;
    if ($('#vmem-commit-used')) $('#vmem-commit-used').textContent = `${fmtMbGb(vm.commitTotalMb)} / ${fmtMbGb(vm.commitLimitMb)}`;
    if ($('#vmem-commit-free')) $('#vmem-commit-free').textContent = fmtMbGb(vm.commitFreeMb);
    if ($('#vmem-pagefile-active')) $('#vmem-pagefile-active').textContent = fmtMbGb(vm.pagefileActiveMb);
    if ($('#vmem-paging-mode')) $('#vmem-paging-mode').textContent = vm.pagingSummary || vm.pagingMode || '--';
    if ($('#vmem-bar')) $('#vmem-bar').style.width = `${Math.max(0, Math.min(100, vm.commitLoadPercent || 0))}%`;

    const hBox = $('#vmem-health-box');
    if (hBox) {
      hBox.className = `vmem-health ${vm.health || 'healthy'}`;
    }
    if ($('#vmem-headline')) {
      $('#vmem-headline').textContent = vm.rebootPending
        ? '🔄 Alteração salva — reinicie o PC para ativar o novo tamanho do Pagefile!'
        : (vm.headline || 'Memória Virtual');
    }
    if ($('#vmem-diagnosis')) $('#vmem-diagnosis').textContent = vm.diagnosis || '';

    const sel = $('#vmem-drive-select');
    if (sel && Array.isArray(vm.drives) && vm.drives.length) {
      const prev = sel.value || vm.recommendedDrive || 'C';
      sel.innerHTML = vm.drives.map((d) =>
        `<option value="${escapeHtml(d.drive)}">${escapeHtml(d.drive)}: (${escapeHtml(d.label)}) · ${Number(d.freeGb).toFixed(1)} GB livres${d.hasPagefile ? ' ★' : ''}</option>`
      ).join('');
      if (vm.drives.some((d) => d.drive === prev)) sel.value = prev;
      else if (vm.recommendedDrive) sel.value = vm.recommendedDrive;
    }
  }

  function renderRecompOptTargets(targets) {
    vmemState.recomps = Array.isArray(targets) ? targets : [];
    const box = $('#recomp-opt-list');
    if (!box) return;
    if (!vmemState.recomps.length) {
      box.innerHTML = `<div class="empty-state" style="padding:14px;">Nenhum Recomp Larp / VODKA / StivenLVDK detectado automaticamente. Clique em <strong>📂 Escolher Pasta</strong> para selecionar manualmente.</div>`;
      return;
    }
    box.innerHTML = vmemState.recomps.map((t) => {
      const upBad = String(t.upscalerMode || '').toLowerCase() === 'native';
      return `
      <div class="recomp-opt-card ${t.isOptimized ? 'optimized' : ''}">
        <div class="recomp-opt-info">
          <strong>${t.isOptimized ? '✅' : '🎮'} ${escapeHtml(t.name)} <span style="opacity:.65;font-weight:600;font-size:.76rem;">(${escapeHtml(t.engine)})</span></strong>
          <span class="recomp-opt-path">${escapeHtml(t.rootDir)}</span>
          <div class="recomp-opt-badges">
            <span class="recomp-badge">🖥 ${escapeHtml(t.resolution)}</span>
            <span class="recomp-badge ${upBad ? 'warn' : 'ok'}">✨ ${escapeHtml(String(t.upscaler).toUpperCase())} · ${escapeHtml(t.upscalerMode)}</span>
            <span class="recomp-badge">📦 Stream: ${escapeHtml(t.streamBudget)}</span>
            <span class="recomp-badge ${String(t.vrsEnabled).toLowerCase() === 'on' ? 'ok' : ''}">⚡ VRS: ${escapeHtml(t.vrsEnabled)}</span>
            <span class="recomp-badge ${t.copySlabOptimized ? 'ok' : ''}">🧠 Copy-Slab: ${t.copySlabOptimized ? 'ON' : 'OFF'}</span>
            ${t.gpuVramGb ? `<span class="recomp-badge">🎛 ${escapeHtml(t.gpuDetected)} (${t.gpuVramGb} GB)</span>` : ''}
          </div>
          <small style="display:block;margin-top:6px;font-size:0.74rem;color:var(--muted);">${escapeHtml(t.statusNote || '')}</small>
        </div>
        <div class="recomp-opt-btns">
          <button class="btn-primary compact" data-recomp-apply="balanced" data-recomp-dir="${escapeHtml(t.rootDir)}">✨ Otimizar (Qualidade + FPS)</button>
          <button class="btn-ghost compact" data-recomp-apply="ultra_vram" data-recomp-dir="${escapeHtml(t.rootDir)}">🚀 Ultra Leve (6–8 GB)</button>
          ${t.hasBackup ? `<button class="btn-ghost compact" data-recomp-restore="${escapeHtml(t.rootDir)}">↩ Restaurar Original</button>` : ''}
        </div>
      </div>`;
    }).join('');
  }

  async function scanRecompOptTargets(silent = false) {
    const box = $('#recomp-opt-list');
    if (box && !silent) box.innerHTML = `<div class="empty-state" style="padding:14px;">🔍 Procurando instalações de Recomps (Larp / VODKA / StivenLVDK)...</div>`;
    const r = await invoke('recomp-opt:scan');
    if (r?.ok) renderRecompOptTargets(r.targets || []);
  }

  $('#btn-vmem-refresh')?.addEventListener('click', async () => {
    const r = await invoke('vmem:status');
    if (r?.virtualMemory) renderVirtualMemoryPanel(r.virtualMemory);
    SFX.move();
  });

  $$('[data-vmem-mode]').forEach((btn) => btn.addEventListener('click', async () => {
    const mode = btn.dataset.vmemMode;
    const drive = $('#vmem-drive-select')?.value || 'C';
    const labelMap = {
      recomp_safe: `Perfil Recomp Seguro (16–32 GB no disco ${drive}:)`,
      recomp_heavy: `Perfil Recomp Pesado (24–48 GB no disco ${drive}:)`,
      auto: 'Gerenciado automaticamente pelo Windows'
    };
    const origTxt = btn.textContent;
    btn.disabled = true;
    btn.textContent = '⏳ Aplicando (UAC)...';
    const r = await invoke('vmem:apply-pagefile', { mode, drive });
    btn.disabled = false;
    btn.textContent = origTxt;
    if (r?.virtualMemory) renderVirtualMemoryPanel(r.virtualMemory);
    if (r?.ok) {
      SFX.confirm();
      showToast('Memória Virtual Atualizada 🧠', r.message || `${labelMap[mode]} aplicado!`);
    } else {
      SFX.back();
      showToast('Memória Virtual', r?.message || 'Não foi possível aplicar a configuração.');
    }
  }));

  $('#btn-recomp-opt-scan')?.addEventListener('click', () => {
    SFX.move();
    scanRecompOptTargets(false);
  });

  $('#btn-recomp-opt-pick')?.addEventListener('click', async () => {
    const r = await invoke('recomp-opt:pick-folder');
    if (r?.canceled) return;
    if (r?.targets) renderRecompOptTargets(r.targets);
    SFX.confirm();
    if (r?.message) showToast('Otimizador de Recomps', r.message);
  });

  $('#recomp-opt-list')?.addEventListener('click', async (ev) => {
    const applyBtn = ev.target.closest('[data-recomp-apply]');
    if (applyBtn) {
      const preset = applyBtn.dataset.recompApply;
      const rootDir = applyBtn.dataset.recompDir;
      const orig = applyBtn.textContent;
      applyBtn.disabled = true;
      applyBtn.textContent = '⏳ Otimizando...';
      const r = await invoke('recomp-opt:apply', { rootDir, preset });
      applyBtn.disabled = false;
      applyBtn.textContent = orig;
      if (r?.ok) {
        SFX.confirm();
        showToast('Recomp Otimizado ✨', r.message || 'Perfil aplicado com backup!');
        await scanRecompOptTargets(true);
      } else {
        SFX.back();
        showToast('Erro ao otimizar', r?.message || 'Falha ao aplicar perfil.');
      }
      return;
    }
    const restBtn = ev.target.closest('[data-recomp-restore]');
    if (restBtn) {
      const rootDir = restBtn.dataset.recompRestore;
      restBtn.disabled = true;
      const r = await invoke('recomp-opt:restore', { rootDir });
      restBtn.disabled = false;
      if (r?.ok) {
        SFX.confirm();
        showToast('Backup Restaurado ↩', r.message || 'Configurações originais restauradas!');
        await scanRecompOptTargets(true);
      } else {
        SFX.back();
        showToast('Restauração', r?.message || 'Não foi possível restaurar.');
      }
    }
  });

  // ═══════════════════ FRAME GENERATION (MFG SUPER MOTION — v3.1.0 Phase 3) ═══════════════════
  const fgState = {
    status: null
  };

  function updateDetailsFrameGenButton(gameId) {
    const btn = $('#det-btn-framegen');
    if (!btn || !gameId) return;
    const ov = fgState.status?.config?.gameOverrides || {};
    const key = Object.keys(ov).find((k) => k.toLowerCase() === String(gameId).toLowerCase());
    const active = !!(key && ov[key]?.autoEnable);
    btn.classList.toggle('btn-primary', active);
    btn.classList.toggle('btn-ghost', !active);
    const mul = fgState.status?.multiplierLabel || 'x2';
    btn.textContent = active
      ? `⚡ Frame Gen Automático: ATIVO (${mul})`
      : '⚡ Frame Gen Automático: Desligado';
  }

  function renderFrameGenPanel(st) {
    if (!st) return;
    fgState.status = st;
    const pill = $('#fg-status-pill');
    if (pill) {
      pill.textContent = st.motionActive
        ? `● ${st.statusText}`
        : (st.installed ? `● ${st.statusText}` : '○ Não instalado');
      pill.className = `tx-status-pill ${st.motionActive ? 'on' : (st.installed ? 'ready' : '')}`;
    }

    $('#btn-fg-install')?.classList.toggle('hidden', !!st.installed);
    $('#btn-fg-toggle-live')?.classList.toggle('hidden', !st.installed);
    $('#btn-fg-launch')?.classList.toggle('hidden', !st.installed);
    $('#btn-fg-stop')?.classList.toggle('hidden', !st.appRunning);

    const tBtn = $('#btn-fg-toggle-live');
    if (tBtn) tBtn.textContent = st.motionActive ? '⏸ Pausar Frame Gen' : '⚡ Ativar Frame Gen Agora';

    const cfg = st.config || {};
    if ($('#fg-generator')) $('#fg-generator').value = String(cfg.generator ?? 3);
    if ($('#fg-multiplier')) $('#fg-multiplier').value = String(cfg.multiplier ?? 2);
    if ($('#fg-upscaler')) $('#fg-upscaler').value = String(cfg.upscaler ?? 0);
    if ($('#fg-capture-api')) $('#fg-capture-api').value = String(cfg.captureApi ?? 1);
    if ($('#fg-low-latency')) $('#fg-low-latency').checked = cfg.lowLatency !== false;
    if ($('#fg-vrr')) $('#fg-vrr').checked = cfg.vrr !== false;
    if ($('#fg-start-min')) $('#fg-start-min').checked = cfg.startMinimized !== false;

    if (state.detailsGame) updateDetailsFrameGenButton(state.detailsGame.id);

    const hdrFg = $('#btn-framegen-hdr');
    const hdrFgTxt = $('#btn-framegen-hdr-txt');
    if (hdrFg && hdrFgTxt) {
      hdrFg.classList.toggle('active', !!st.motionActive);
      const mul = st.multiplierLabel || 'x2';
      hdrFgTxt.textContent = st.motionActive
        ? `⚡ FPS Gen ON · ${mul}`
        : (st.installed ? `⚡ FPS Gen (${mul})` : '⚡ FPS Gen');
    }
    const qFg = $('#q-framegen');
    const qFgLbl = $('#q-framegen-lbl');
    if (qFg && qFgLbl) {
      qFg.classList.toggle('active', !!st.motionActive);
      qFgLbl.textContent = st.motionActive ? `FPS Gen ${st.multiplierLabel || 'x2'}` : 'FPS Gen';
    }
  }

  function readFrameGenFormConfig() {
    return {
      customExePath: fgState.status?.config?.customExePath || '',
      generator: Number($('#fg-generator')?.value ?? 3),
      multiplier: Number($('#fg-multiplier')?.value ?? 2),
      upscaler: Number($('#fg-upscaler')?.value ?? 0),
      captureApi: Number($('#fg-capture-api')?.value ?? 1),
      lowLatency: !!$('#fg-low-latency')?.checked,
      vrr: !!$('#fg-vrr')?.checked,
      startMinimized: !!$('#fg-start-min')?.checked,
      gameOverrides: fgState.status?.config?.gameOverrides || {}
    };
  }

  $('#btn-fg-install')?.addEventListener('click', () => requestThirdPartyConsent('mfgsm'));
  $('#btn-fg-pick-exe')?.addEventListener('click', async () => {
    const r = await invoke('framegen:pick-exe');
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    if (r?.ok) { SFX.confirm(); showToast('MFG Super Motion ⚡', r.message || 'Vinculado!'); }
  });
  $('#btn-fg-save')?.addEventListener('click', async () => {
    const r = await invoke('framegen:save-config', readFrameGenFormConfig());
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    SFX.confirm();
    showToast('MFG Super Motion Sincronizado ✓', 'Configurações gravadas no preferences.json oficial!');
  });
  ['#fg-generator', '#fg-multiplier', '#fg-upscaler', '#fg-capture-api', '#fg-low-latency', '#fg-vrr', '#fg-start-min'].forEach((sel) => {
    $(sel)?.addEventListener('change', async () => {
      const r = await invoke('framegen:save-config', readFrameGenFormConfig());
      if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    });
  });
  $('#btn-fg-launch')?.addEventListener('click', async () => {
    const r = await invoke('framegen:launch', { minimized: false });
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    SFX.confirm();
    showToast('MFG Super Motion', r?.message || '');
  });
  const toggleFrameGenQuick = async () => {
    const r = await invoke('framegen:toggle-motion');
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    if (!r?.ok && r?.message === 'MFGSM_NOT_INSTALLED') {
      requestThirdPartyConsent('mfgsm');
      return;
    }
    SFX.confirm();
    showToast('Gerador de Quadros ⚡', r?.message || '');
  };
  $('#btn-fg-toggle-live')?.addEventListener('click', toggleFrameGenQuick);
  $('#btn-framegen-hdr')?.addEventListener('click', toggleFrameGenQuick);
  $('#btn-framegen-hdr')?.addEventListener('contextmenu', async (e) => {
    e.preventDefault();
    const r = await invoke('framegen:cycle-mul', { delta: 1 });
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    SFX.move();
    showToast(`⚡ Frame Gen ${r?.frameGen?.multiplierLabel || ''}`, r?.message || '');
  });
  $('#q-framegen')?.addEventListener('click', () => { toggleCentral(false); toggleFrameGenQuick(); });
  $('#btn-fg-stop')?.addEventListener('click', async () => {
    const r = await invoke('framegen:stop');
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    SFX.back();
    showToast('MFG Super Motion', r?.message || 'Encerrado.');
  });
  $('#det-btn-framegen')?.addEventListener('click', async () => {
    const g = state.detailsGame;
    if (!g) return;
    if (!fgState.status?.installed) {
      requestThirdPartyConsent('mfgsm');
      return;
    }
    const r = await invoke('framegen:toggle-game', { gameId: g.id });
    if (r?.frameGen) renderFrameGenPanel(r.frameGen);
    SFX.confirm();
    showToast('Frame Gen por Jogo ⚡', r?.enabled
      ? `Ativação automática ligada para ${g.name}!`
      : `Ativação automática desligada para ${g.name}.`);
  });

  onEvent('framegen:status', (st) => renderFrameGenPanel(st));

  onEvent('optimizer:ram-update', (d) => {
    if (d) renderOptimizerRam(d.ram, d.config);
  });

  onEvent('fps:state', (f) => {
    if (!f) return;
    state.fps = { ...state.fps, ...f };
    applyPrefs();
  });
  onEvent('gamemode:update', (gm) => {
    if (!gm) return;
    state.gameMode = gm;
    renderGameModeUI();
  });

  // Bootstrap
  async function init() {
    updateClock();
    const data = await invoke('bootstrap');
    if (data && Array.isArray(data.games)) {
      state.games = data.games;
      if (data.emulators) state.emulators = data.emulators;
      if (data.fps) state.fps = data.fps;
      if (data.activeProfile) state.activeProfile = data.activeProfile;
      if (data.profiles) state.profiles = data.profiles;
      if (typeof data.askProfileOnStartup === 'boolean') state.askProfileOnStartup = data.askProfileOnStartup;
      if (data.accounts) state.accounts = data.accounts;
      if (data.trophies) state.trophies = data.trophies;
      if (data.storage) state.storage = data.storage;
      if (data.artColors) state.artColors = data.artColors;
      if (data.version) {
        state.version = data.version;
        const verEl = $('#app-credit-ver');
        if (verEl) verEl.textContent = `v${data.version}`;
        const biosVer = $('#bios-ver-tag');
        if (biosVer) biosVer.textContent = `FIRMWARE v${data.version} · CONSOLE OS EDITION`;
      }
      if (data.prefs) state.prefs = { ...state.prefs, ...data.prefs };
      state.fullscreen = !!data.fullscreen;
      applyPrefs();
      renderSysInfo(data.sysinfo);
      renderRunning(data.running);
      renderHome();
      renderStores();
      renderConsolesView();
      renderTrophiesView();

      renderGamepadStatus(!!data.gamepad?.connected, data.gamepad?.slot, data.gamepad?.battery);
      if (data.streamProxyBase) mmState.proxyBase = data.streamProxyBase.replace(/\/+$/, '');
      if (data.gameMode) state.gameMode = data.gameMode;
      if (data.handheld) renderHandheldStatus(data.handheld);
      if (data.virtualDisplay) renderVirtualDisplayStatus(data.virtualDisplay);
      if (data.consoleOs) renderConsoleOsPanel(data.consoleOs);
      if (data.quickResume) renderQuickResumeUi(data.quickResume);
      if (data.hotkeys) renderHotkeysList(data.hotkeys);
      if (data.optimizer) renderOptimizerRam(data.optimizer.ram, data.optimizer.config);
      if (data.virtualMemory) renderVirtualMemoryPanel(data.virtualMemory);
      setTimeout(() => scanRecompOptTargets(true), 1800);
      if (data.frameGen) renderFrameGenPanel(data.frameGen);
      if (data.cloudSync) renderCloudSyncPanel(data.cloudSync);
      state.portable = !!data.portable;
      renderGameModeUI();
      renderGameModeConfigUi();
      renderTvPinnedStreamings();
      loadEpicFreeGames(false);
      if (data.rolledBack) {
        setTimeout(() => showToast('⏪ Rollback Automático Concluído', 'A versão anterior funcional do LumeStation foi restaurada automaticamente com segurança.'), 2600);
      }
      if (data.media) renderMusicPlayer(data.media);
      if (data.localAudio) audioState.local = data.localAudio;
      if (data.audioCd) audioState.cd = data.audioCd;
      if (data.audioOverlay) syncAudioOverlayUi(data.audioOverlay);
      setTimeout(() => invoke('media:state').then((r) => {
        if (r?.media) renderMusicPlayer(r.media);
        if (r?.audioOverlay) syncAudioOverlayUi(r.audioOverlay);
      }), 900);

      if (data.consoleOs?.launchedOneShotShell) {
        hideBios();
        setTimeout(() => showToast('🎮 Modo Console OS (Sessão Única)', 'Iniciado sem explorer.exe para máximo desempenho! No próximo boot o Windows voltará normal para sua família.'), 900);
      } else if (data.consoleOs?.launchedInShellMode && data.consoleOs?.shellBootChooser !== false) {
        hideBios();
        openBootChooser(false);
      } else if (!state.prefs.bootBios) {
        hideBios();
        if (state.askProfileOnStartup && state.profiles.length > 1) openProfileModal();
        else if (!state.prefs.onboardingCompleted && state.games.length === 0) openOnboardingWizard();
      } else {
        setTimeout(() => {
          hideBios();
          if (state.askProfileOnStartup && state.profiles.length > 1) openProfileModal();
          else if (!state.prefs.onboardingCompleted && state.games.length === 0) openOnboardingWizard();
        }, 2300);
      }
    } else {
      applyPrefs();
      renderHome();
      setTimeout(hideBios, 1800);
    }
  }

  // ═══════════════════ AUTO-ADAPTIVE RESOLUTION & COVER ZOOM ENGINE (16:9 / 16:10 / 21:9 / 4:3) ═══════════════════
  function applyAdaptiveDisplayLayout() {
    const w = Math.max(320, window.innerWidth || screen.width || 1920);
    const h = Math.max(320, window.innerHeight || screen.height || 1080);
    const aspect = w / h;

    let vpTier = 'standard-hd';
    if (aspect >= 2.02 && w >= 2200) vpTier = 'ultrawide';
    else if (w < 1260) vpTier = 'narrow';
    else if (w < 1720) vpTier = 'compact-hd';

    let aspectTag = 'standard';
    if (aspect >= 2.02) aspectTag = 'ultrawide';
    else if (aspect < 1.48) aspectTag = 'square-4x3';

    document.body.dataset.viewport = vpTier;
    document.body.dataset.aspect = aspectTag;

    // Auto-calculate proportional cover card zoom so covers NEVER look huge on 16:9 / 4:3 / laptops
    // nor tiny on 4K / 21:9 ultrawide monitors (while honoring Poster / Square / Wide + Big Picture mode!)
    const coverStyle = state.prefs?.coverStyle || 'poster';
    const isBigPic = !!state.prefs?.bigPicture;
    const isHandheld = document.body.classList.contains('handheld-mode');

    const rootStyle = document.documentElement.style;
    const targetCols = vpTier === 'ultrawide' ? 9.2
      : vpTier === 'standard-hd' ? (isBigPic ? 6.2 : 7.4)
      : vpTier === 'compact-hd' ? (isBigPic ? 5.2 : 6.2)
      : (isBigPic ? 4.2 : 4.8);

    const usableW = Math.max(300, w * 0.916 - (targetCols * 16));
    const idealCardW = usableW / targetCols;

    let cardW, cardH;
    if (coverStyle === 'square') {
      const hCap = h * (isBigPic ? 0.25 : 0.22);
      const size = Math.round(Math.max(124, Math.min(260, idealCardW, hCap)));
      cardW = size;
      cardH = size;
    } else if (coverStyle === 'wide') {
      const hCap = h * (isBigPic ? 0.21 : 0.185);
      cardW = Math.round(Math.max(196, Math.min(360, idealCardW * 1.48, hCap * (16 / 9))));
      cardH = Math.round(cardW * 9 / 16);
    } else {
      // Poster 2:3 (default)
      const hCap = h * (isBigPic ? 0.30 : (isHandheld ? 0.28 : 0.265));
      const wFromH = hCap * (2 / 3);
      cardW = Math.round(Math.max(120, Math.min(238, idealCardW, wFromH)));
      cardH = Math.round(cardW * 1.5);
    }

    rootStyle.setProperty('--card-w', `${cardW}px`);
    rootStyle.setProperty('--card-h', `${cardH}px`);
  }

  let adaptiveResizeTimer = null;
  window.addEventListener('resize', () => {
    clearTimeout(adaptiveResizeTimer);
    adaptiveResizeTimer = setTimeout(applyAdaptiveDisplayLayout, 90);
  });

  applyAdaptiveDisplayLayout();
  init();
})();
