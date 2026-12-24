(() => {
  'use strict';

  const DICT = {
    'pt-BR': {
      // Primary Nav
      nav_inicio: 'Jogos',
      nav_trofeus: 'Perfil',
      nav_consoles: 'Console / Recomp',
      nav_recomps: 'Recomps',
      nav_lojas: 'Lojas',
      nav_biblioteca: 'Biblioteca',
      nav_multimidia: 'Multimídia',
      nav_transmitir: 'Transmitir',
      // Subnav
      sub_welcome: 'Início',
      sub_add: 'Adicionar jogos',
      sub_scan: 'Varrer PC',
      sub_installed: 'Instalados',
      sub_cloud: 'Para Instalar',
      sub_favs: 'Favoritos',
      sub_refresh: '↻ Atualizar',
      // Top Controls & Mode Badges
      btn_play: '▶ Jogar',
      btn_install: '⬇ Instalar',
      btn_fav: 'Favorito',
      btn_covers: 'Capas',
      btn_folder: 'Pasta',
      btn_exit: 'Sair',
      bp_enter: 'Big Picture',
      bp_exit: 'Modo Desktop',
      // Welcome Hub
      hub_trophies: 'Troféus',
      hub_storage: 'Armazenamento',
      hub_recent_played: 'Jogado recentemente',
      hub_discover: 'Descobrir mais',
      hub_epic_free: 'Grátis da Semana',
      hub_recent_row: 'Jogados Recentemente',
      // Trophies / Stats / Gallery subtabs
      tr_tab_trophies: '🏆 Troféus & Conquistas',
      tr_tab_stats: '📊 Meus Números',
      tr_tab_gallery: '📸 Galeria de Capturas',
      // Section Headings
      sec_consoles: '🕹 Sistemas, Consoles & Emuladores',
      sec_recomps: 'Recompilações Nativas para PC',
      sec_stores: '🛒 Lojas, Ofertas & Contas',
      sec_library: 'Sua Biblioteca',
      sec_system: 'Configurações do Sistema',
      sec_doctor: 'Diagnóstico de Saúde Gamer & Recuperação Segura',
      sec_cloud: 'Sincronização na Nuvem (Google Drive & Modo Convidado)',
      sec_saves: '💾 Backups de Save (Versionados)',
      sec_mods: '🧩 Mods, Texturas HD & Parâmetros de Execução',
      sec_testers: 'Agradecimentos Especiais aos Beta Testers',
      // Buttons
      btn_doctor_run: '🩺 Executar Diagnóstico',
      btn_cloud_upload: '⬆ Enviar p/ Nuvem',
      btn_cloud_download: '⬇ Restaurar da Nuvem',
      btn_save_backup_now: '💾 Backup Agora',
      btn_save_pick_dir: '📁 Pasta de Save',
      btn_sys_check_update: '🔄 Verificar Atualizações',
      btn_emu_refresh: '↻ Re-escanear Emuladores & BIOS',
      btn_export_steam: '🎮 Exportar Atalho p/ Steam',
      // Settings Labels
      lbl_language: '🌐 Idioma da Interface',
      lbl_language_sub: 'Alterna instantaneamente entre Português (BR), English e Español',
      lbl_autosave: '💾 Backup Automático de Saves ao Fechar Jogo',
      lbl_autosave_sub: 'Salva automaticamente até 10 versões compactadas do save quando você encerra uma partida',
      // Footer Hints
      hint_select: 'Selecionar',
      hint_details: 'Detalhes / Resumo',
      hint_back: 'Voltar',
      hint_options: 'Opções',
      hint_help: 'Ajuda',
      hint_search: 'Pesquisar',
      hint_sections: 'Seções',
      hint_music: 'Música',
      hint_skin: 'Skin',
      hint_player: 'Player',
      hint_central: 'Central',
      // Curtain
      curtain_back_title: 'Bem-vindo de volta ao LumeStation',
      curtain_back_sub: 'Sessão encerrada — biblioteca pronta!'
    },
    'en-US': {
      nav_inicio: 'Games',
      nav_trofeus: 'Profile',
      nav_consoles: 'Console / Recomp',
      nav_recomps: 'Recomps',
      nav_lojas: 'Stores',
      nav_biblioteca: 'Library',
      nav_multimidia: 'Media',
      nav_transmitir: 'Stream',
      sub_welcome: 'Home',
      sub_add: 'Add Games',
      sub_scan: 'Scan PC',
      sub_installed: 'Installed',
      sub_cloud: 'To Install',
      sub_favs: 'Favorites',
      sub_refresh: '↻ Refresh',
      btn_play: '▶ Play',
      btn_install: '⬇ Install',
      btn_fav: 'Favorite',
      btn_covers: 'Artwork',
      btn_folder: 'Folder',
      btn_exit: 'Exit',
      bp_enter: 'Big Picture',
      bp_exit: 'Desktop Mode',
      hub_trophies: 'Trophies',
      hub_storage: 'Storage',
      hub_recent_played: 'Recently Played',
      hub_discover: 'Discover More',
      hub_epic_free: 'Free This Week',
      hub_recent_row: 'Recently Played',
      tr_tab_trophies: '🏆 Trophies & Achievements',
      tr_tab_stats: '📊 My Stats',
      tr_tab_gallery: '📸 Screenshot Gallery',
      sec_consoles: '🕹 Systems, Consoles & Emulators',
      sec_recomps: 'Native PC Recompilations',
      sec_stores: '🛒 Stores, Deals & Accounts',
      sec_library: 'Your Library',
      sec_system: 'System Settings',
      sec_doctor: 'Gaming Health Diagnostics & Safe Recovery',
      sec_cloud: 'Cloud Sync (Google Drive & Guest Mode)',
      sec_saves: '💾 Save Backups (Versioned)',
      sec_mods: '🧩 Mods, HD Textures & Launch Options',
      sec_testers: 'Special Thanks to Our Beta Testers',
      btn_doctor_run: '🩺 Run Diagnostics',
      btn_cloud_upload: '⬆ Upload to Cloud',
      btn_cloud_download: '⬇ Restore from Cloud',
      btn_save_backup_now: '💾 Backup Now',
      btn_save_pick_dir: '📁 Save Folder',
      btn_sys_check_update: '🔄 Check for Updates',
      btn_emu_refresh: '↻ Rescan Emulators & BIOS',
      btn_export_steam: '🎮 Export Shortcut to Steam',
      lbl_language: '🌐 Interface Language',
      lbl_language_sub: 'Instantly switch between Português (BR), English, and Español',
      lbl_autosave: '💾 Automatic Save Backup on Game Exit',
      lbl_autosave_sub: 'Automatically stores up to 10 compressed save snapshots whenever a game session ends',
      hint_select: 'Select',
      hint_details: 'Details / Summary',
      hint_back: 'Back',
      hint_options: 'Options',
      hint_help: 'Help',
      hint_search: 'Search',
      hint_sections: 'Sections',
      hint_music: 'Music',
      hint_skin: 'Skin',
      hint_player: 'Player',
      hint_central: 'Hub',
      curtain_back_title: 'Welcome back to LumeStation',
      curtain_back_sub: 'Session finished — your library is ready!'
    },
    'es-ES': {
      nav_inicio: 'Juegos',
      nav_trofeus: 'Perfil',
      nav_consoles: 'Console / Recomp',
      nav_recomps: 'Recomps',
      nav_lojas: 'Tiendas',
      nav_biblioteca: 'Biblioteca',
      nav_multimidia: 'Multimedia',
      nav_transmitir: 'Transmitir',
      sub_welcome: 'Inicio',
      sub_add: 'Añadir juegos',
      sub_scan: 'Escanear PC',
      sub_installed: 'Instalados',
      sub_cloud: 'Por Instalar',
      sub_favs: 'Favoritos',
      sub_refresh: '↻ Actualizar',
      btn_play: '▶ Jugar',
      btn_install: '⬇ Instalar',
      btn_fav: 'Favorito',
      btn_covers: 'Carátulas',
      btn_folder: 'Carpeta',
      btn_exit: 'Salir',
      bp_enter: 'Big Picture',
      bp_exit: 'Modo Escritorio',
      hub_trophies: 'Trofeos',
      hub_storage: 'Almacenamiento',
      hub_recent_played: 'Jugado recientemente',
      hub_discover: 'Descubrir más',
      hub_epic_free: 'Gratis de la Semana',
      hub_recent_row: 'Jugados Recientemente',
      tr_tab_trophies: '🏆 Trofeos y Logros',
      tr_tab_stats: '📊 Mis Números',
      tr_tab_gallery: '📸 Galería de Capturas',
      sec_consoles: '🕹 Sistemas, Consolas y Emuladores',
      sec_recomps: 'Recompilaciones Nativas para PC',
      sec_stores: '🛒 Tiendas, Ofertas y Cuentas',
      sec_library: 'Tu Biblioteca',
      sec_system: 'Ajustes del Sistema',
      sec_doctor: 'Diagnóstico Gamer y Recuperación Segura',
      sec_cloud: 'Sincronización en la Nube (Google Drive y Modo Invitado)',
      sec_saves: '💾 Copias de Partidas Guardadas',
      sec_mods: '🧩 Mods, Texturas HD y Opciones de Lanzamiento',
      sec_testers: 'Agradecimientos Especiales a los Beta Testers',
      btn_doctor_run: '🩺 Ejecutar Diagnóstico',
      btn_cloud_upload: '⬆ Subir a la Nube',
      btn_cloud_download: '⬇ Restaurar de la Nube',
      btn_save_backup_now: '💾 Respaldar Ahora',
      btn_save_pick_dir: '📁 Carpeta de Saves',
      btn_sys_check_update: '🔄 Buscar Actualizaciones',
      btn_emu_refresh: '↻ Re-escanear Emuladores y BIOS',
      btn_export_steam: '🎮 Exportar Acceso a Steam',
      lbl_language: '🌐 Idioma de la Interfaz',
      lbl_language_sub: 'Cambia al instante entre Português (BR), English y Español',
      lbl_autosave: '💾 Respaldo Automático de Saves al Cerrar Juego',
      lbl_autosave_sub: 'Guarda automáticamente hasta 10 versiones comprimidas de tus partidas al cerrar un juego',
      hint_select: 'Seleccionar',
      hint_details: 'Detalles / Resumen',
      hint_back: 'Volver',
      hint_options: 'Opciones',
      hint_help: 'Ayuda',
      hint_search: 'Buscar',
      hint_sections: 'Secciones',
      hint_music: 'Música',
      hint_skin: 'Skin',
      hint_player: 'Reproductor',
      hint_central: 'Central',
      curtain_back_title: 'Bienvenido de nuevo a LumeStation',
      curtain_back_sub: 'Sesión finalizada — ¡tu biblioteca está lista!'
    }
  };

  let currentLang = 'pt-BR';

  function t(key, fallback) {
    const pack = DICT[currentLang] || DICT['pt-BR'];
    return pack[key] || DICT['pt-BR'][key] || fallback || key;
  }

  function setText(sel, key) {
    const el = document.querySelector(sel);
    if (el) el.textContent = t(key, el.textContent);
  }

  function applyLanguage(lang) {
    currentLang = DICT[lang] ? lang : 'pt-BR';
    document.documentElement.lang = currentLang;

    // Primary nav tabs
    const navKeys = ['inicio', 'trofeus', 'consoles', 'lojas', 'biblioteca', 'multimidia', 'transmitir'];
    navKeys.forEach((k) => setText(`#nav-tabs .pnav-item[data-tab="${k}"]`, `nav_${k}`));

    // Subnav bar under Jogos
    const subKeys = ['welcome', 'add', 'scan', 'installed', 'cloud', 'favs', 'refresh'];
    subKeys.forEach((k) => setText(`#subnav-bar .subnav-item[data-sub="${k}"]`, `sub_${k}`));

    // Trophies subtabs
    setText('#trofeus-subtabs button[data-tr-tab="trophies"]', 'tr_tab_trophies');
    setText('#trofeus-subtabs button[data-tr-tab="stats"]', 'tr_tab_stats');
    setText('#trofeus-subtabs button[data-tr-tab="gallery"]', 'tr_tab_gallery');

    // Main section headings & key buttons
    setText('#cr-panel-consoles .recomp-banner h2', 'sec_consoles');
    setText('#btn-emu-refresh', 'btn_emu_refresh');
    setText('#cr-panel-recomps .recomp-banner h2', 'sec_recomps');
    setText('#crash-doctor-panel h3', 'sec_doctor');
    setText('#btn-doctor-run', 'btn_doctor_run');
    setText('#cloud-sync-panel h3', 'sec_cloud');
    setText('#btn-cloud-upload', 'btn_cloud_upload');
    setText('#btn-cloud-download', 'btn_cloud_download');
    setText('#btn-sys-check-update', 'btn_sys_check_update');
    setText('#det-mods-box .det-syn-head strong', 'sec_mods');
    setText('#det-saves-box .det-syn-head strong', 'sec_saves');
    setText('#btn-det-save-now', 'btn_save_backup_now');
    setText('#btn-det-save-pickdir', 'btn_save_pick_dir');
    setText('.testers-panel h3', 'sec_testers');

    // Elements with explicit data-i18n attributes
    document.querySelectorAll('[data-i18n]').forEach((el) => {
      const k = el.getAttribute('data-i18n');
      if (k) el.textContent = t(k, el.textContent);
    });

    // Update language picker active state
    document.querySelectorAll('#lang-picker button').forEach((b) => {
      b.classList.toggle('active', b.dataset.lang === currentLang);
    });
  }

  window.LumeI18n = {
    t,
    applyLanguage,
    getLanguage: () => currentLang,
    supported: ['pt-BR', 'en-US', 'es-ES']
  };
})();
