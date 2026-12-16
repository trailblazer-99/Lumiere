(() => {
  const THEME_STORAGE_KEY = 'lumiere-portal-theme';
  const WATCHLIST_KEY = 'lumiere_web_watchlist_v1';
  const root = document.documentElement;

  // 1. Theme Controller + Adaptive Dark/Light Lumiere Icons
  const themeButtons = Array.from(document.querySelectorAll('[data-theme-choice]'));
  function effectiveTheme() {
    const attr = root.getAttribute('data-theme');
    if (attr === 'dark' || attr === 'light') return attr;
    return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  }
  function applyTheme(choice) {
    const valid = choice === 'light' || choice === 'dark' ? choice : 'auto';
    if (valid === 'auto') root.removeAttribute('data-theme');
    else root.setAttribute('data-theme', valid);
    try { localStorage.setItem(THEME_STORAGE_KEY, valid); } catch { }
    for (const btn of themeButtons) {
      btn.setAttribute('aria-pressed', btn.getAttribute('data-theme-choice') === valid ? 'true' : 'false');
    }
    const isDark = effectiveTheme() === 'dark';
    const iconSrc = isDark ? './assets/lumiere-dark-small.png' : './assets/lumiere-light-small.png';
    const tImg = document.getElementById('title-brand-img');
    const hImg = document.getElementById('home-brand-img');
    if (tImg) tImg.src = iconSrc;
    if (hImg) hImg.src = iconSrc;
    const qBtn = document.getElementById('quick-theme-btn');
    if (qBtn) qBtn.textContent = isDark ? 'Light' : 'Dark';
  }

  let savedTheme = 'auto';
  try { savedTheme = localStorage.getItem(THEME_STORAGE_KEY) || 'auto'; } catch { }
  applyTheme(savedTheme);
  for (const btn of themeButtons) {
    btn.addEventListener('click', () => applyTheme(btn.getAttribute('data-theme-choice') || 'auto'));
  }
  document.getElementById('quick-theme-btn')?.addEventListener('click', () => {
    applyTheme(effectiveTheme() === 'dark' ? 'light' : 'dark');
  });

  // 2. Architecture Detection
  (async () => {
    const chip = document.getElementById('detected-arch-chip');
    const adv = document.getElementById('arm64-advisory');
    let arm = false;
    try {
      if (navigator.userAgentData?.getHighEntropyValues) {
        const h = await navigator.userAgentData.getHighEntropyValues(['architecture']);
        if (h.architecture?.toLowerCase().includes('arm')) arm = true;
      } else if (/arm|aarch64/i.test(navigator.userAgent || '')) arm = true;
    } catch { }
    if (chip && arm) chip.textContent = 'Detected: ARM64 Windows — Quick Install recommended';
    if (adv && arm) adv.hidden = false;
  })();

  // 3. State & Azure TMDB Posters Data
  const AUDIO_TRACKS = [
    { id: 'a1', title: 'Midnight Telemetry', artist: 'Signal Ensemble', folder: 'Music\\Lossless', duration: '04:19', accent: 'linear-gradient(135deg, #0f6cbd, #4f46e5)' },
    { id: 'a2', title: 'Solaris Horizon', artist: 'Aurora Project', folder: 'Music\\Hi-Res', duration: '05:02', accent: 'linear-gradient(135deg, #9a3412, #ea580c)' },
    { id: 'a3', title: 'Mica Glass Echoes', artist: 'Klara Lindqvist', folder: 'Downloads\\FLAC', duration: '03:44', accent: 'linear-gradient(135deg, #065f46, #0284c7)' },
  ];

  let movies = [];
  let tvShows = [];
  let searchResults = [];
  let featuredHero = null;
  let localFiles = [];
  let watchlist = [];
  try {
    const raw = localStorage.getItem(WATCHLIST_KEY);
    if (raw) watchlist = JSON.parse(raw) || [];
  } catch { }

  let activeNav = 'home';
  let selectedGenre = '';
  let selectedSort = 'trending';
  let activeMedia = { id: 'seed-1', title: 'Lumière Cinema', subtitle: 'Azure TMDB', posterUrl: null, backdropUrl: null, accentGradient: 'linear-gradient(135deg, #27272a, #18181b)', durationText: '04:20' };
  let playerMode = 'hdr-lab';
  let activeTrackIdx = 0;
  let isPlaying = false;
  let currentSec = 0;
  let durationSec = 260;

  function fmtClock(secTotal) {
    if (!Number.isFinite(secTotal) || secTotal <= 0) return '00:00';
    const r = Math.floor(secTotal);
    return `${String(Math.floor(r / 60)).padStart(2, '0')}:${String(r % 60).padStart(2, '0')}`;
  }

  async function loadAzurePosters(q = '') {
    const isLocalHost = window.location.hostname === '127.0.0.1' || window.location.hostname === 'localhost';
    let loaded = false;

    if (isLocalHost) {
      try {
        const qs = new URLSearchParams({ action: 'showcase', sort: selectedSort });
        if (q.trim()) qs.set('q', q.trim());
        if (selectedGenre) qs.set('genre', selectedGenre);
        const r = await fetch(`http://127.0.0.1:3000/api/tmdb?${qs.toString()}`);
        if (r.ok) {
          const d = await r.json();
          if (d?.connected) {
            movies = d.movies || [];
            tvShows = d.tvShows || [];
            featuredHero = d.featuredHero || movies[0] || null;
            searchResults = d.searchResults || [];
            loaded = true;
          }
        }
      } catch { }
    }

    if (!loaded) {
      try {
        const snap = await fetch('./posters.json');
        if (snap.ok) {
          const s = await snap.json();
          movies = s.movies || [];
          tvShows = s.tvShows || [];
          featuredHero = s.featuredHero || movies[0] || null;
          if (q.trim()) {
            searchResults = [...movies, ...tvShows].filter((i) => i.title.toLowerCase().includes(q.trim().toLowerCase()));
          }
          if (s.sampleEpisode) renderSampleEpisodeSnapshot(s.sampleEpisode);
          loaded = true;
        }
      } catch { }
    }

    if (loaded && (!activeMedia.posterUrl && !activeMedia.localObjectUrl) && (featuredHero || movies[0])) {
      activeMedia = featuredHero || movies[0];
      renderNowPlaying();
      renderGlassBar();
    }

    const badge = document.getElementById('settings-tmdb-badge');
    if (badge) {
      badge.className = loaded ? 'badge badge-success' : 'badge badge-warning';
      badge.textContent = loaded ? 'Azure LumiereProxy Connected' : 'Offline Preview';
    }
    renderGrids();
  }

  function createMediaCard(item) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'media-card-btn';
    btn.setAttribute('aria-label', item.title);

    const art = document.createElement('div');
    art.className = 'media-card-art';
    if (!item.posterUrl) art.style.background = item.accentGradient || 'linear-gradient(135deg, #27272a, #18181b)';
    if (item.posterUrl) {
      const img = document.createElement('img');
      img.className = 'media-card-img';
      img.src = item.posterUrl;
      img.alt = item.title;
      img.loading = 'lazy';
      art.appendChild(img);
    }

    const ov = document.createElement('div');
    ov.className = 'hover-overlay';
    const play = document.createElement('span');
    play.className = 'hover-play-circle';
    play.textContent = '▶';
    ov.appendChild(play);
    art.appendChild(ov);

    const title = document.createElement('span');
    title.style.fontSize = '13px';
    title.style.fontWeight = '600';
    title.style.whiteSpace = 'nowrap';
    title.style.overflow = 'hidden';
    title.style.textOverflow = 'ellipsis';
    title.textContent = item.title;

    const sub = document.createElement('span');
    sub.style.fontSize = '12px';
    sub.style.color = 'var(--colorNeutralForeground3)';
    sub.style.whiteSpace = 'nowrap';
    sub.style.overflow = 'hidden';
    sub.style.textOverflow = 'ellipsis';
    sub.textContent = item.subtitle || item.year || '';

    btn.appendChild(art);
    btn.appendChild(title);
    btn.appendChild(sub);
    btn.addEventListener('click', () => openDetails(item));
    return btn;
  }

  async function openDetails(item) {
    if (item.localObjectUrl) {
      activeMedia = item;
      playerMode = 'local-video';
      isPlaying = true;
      renderNowPlaying();
      renderGlassBar();
      switchAppNav('nowPlaying');
      return;
    }

    let detailData = { item, trailerKey: item.trailerKey || null, cast: [] };
    if ((window.location.hostname === '127.0.0.1' || window.location.hostname === 'localhost') && item.tmdbId) {
      try {
        const res = await fetch(`http://127.0.0.1:3000/api/tmdb?action=details&type=${item.mediaType}&id=${item.tmdbId}`);
        if (res.ok) detailData = await res.json();
      } catch { }
    }

    const viewDetails = document.getElementById('view-details');
    if (!viewDetails) return;
    hideAllViews();
    viewDetails.hidden = false;
    viewDetails.textContent = '';

    const hero = document.createElement('div');
    hero.className = 'details-hero';
    if (detailData.item.backdropUrl) {
      const bg = document.createElement('img');
      bg.src = detailData.item.backdropUrl;
      bg.alt = '';
      bg.style.position = 'absolute';
      bg.style.inset = '0';
      bg.style.width = '100%';
      bg.style.height = '100%';
      bg.style.objectFit = 'cover';
      bg.style.opacity = '0.34';
      bg.style.filter = 'blur(4px)';
      hero.appendChild(bg);
    }

    const scrim = document.createElement('div');
    scrim.style.position = 'absolute';
    scrim.style.inset = '0';
    scrim.style.background = 'linear-gradient(180deg, rgba(15,18,24,0.45) 0%, rgba(15,18,24,0.94) 95%)';
    hero.appendChild(scrim);

    const topRow = document.createElement('div');
    topRow.style.position = 'relative';
    topRow.style.zIndex = '2';
    const backBtn = document.createElement('button');
    backBtn.type = 'button';
    backBtn.className = 'btn btn-secondary btn-sm';
    backBtn.textContent = '← Back';
    backBtn.addEventListener('click', () => switchAppNav(activeNav));
    topRow.appendChild(backBtn);
    hero.appendChild(topRow);

    const split = document.createElement('div');
    split.className = 'details-split';

    const leftCol = document.createElement('div');
    leftCol.style.display = 'flex';
    leftCol.style.flexDirection = 'column';
    leftCol.style.gap = '10px';
    const pBox = document.createElement('div');
    pBox.className = 'details-poster';
    if (detailData.item.posterUrl) {
      const pImg = document.createElement('img');
      pImg.src = detailData.item.posterUrl;
      pImg.alt = detailData.item.title;
      pImg.style.width = '100%';
      pImg.style.height = '100%';
      pImg.style.objectFit = 'cover';
      pBox.appendChild(pImg);
    }
    const wlBtn = document.createElement('button');
    wlBtn.type = 'button';
    wlBtn.className = 'btn btn-primary btn-sm';
    const updateWlLabel = () => {
      const saved = watchlist.some((w) => w.id === detailData.item.id);
      wlBtn.textContent = saved ? 'Saved in Watchlist' : '+ Add to Watchlist';
    };
    updateWlLabel();
    wlBtn.addEventListener('click', () => {
      const exists = watchlist.some((w) => w.id === detailData.item.id);
      watchlist = exists ? watchlist.filter((w) => w.id !== detailData.item.id) : [detailData.item, ...watchlist];
      try { localStorage.setItem(WATCHLIST_KEY, JSON.stringify(watchlist)); } catch { }
      updateWlLabel();
      renderGrids();
    });
    leftCol.appendChild(pBox);
    leftCol.appendChild(wlBtn);
    split.appendChild(leftCol);

    const info = document.createElement('div');
    info.style.display = 'flex';
    info.style.flexDirection = 'column';
    info.style.gap = '10px';

    if (detailData.item.logoUrl) {
      const lImg = document.createElement('img');
      lImg.src = detailData.item.logoUrl;
      lImg.alt = detailData.item.title;
      lImg.style.maxHeight = '56px';
      lImg.style.maxWidth = '280px';
      lImg.style.objectFit = 'contain';
      lImg.style.alignSelf = 'flex-start';
      info.appendChild(lImg);
    } else {
      const h2 = document.createElement('h2');
      h2.style.margin = '0';
      h2.style.color = '#ffffff';
      h2.textContent = detailData.item.title;
      info.appendChild(h2);
    }

    const meta = document.createElement('span');
    meta.style.fontSize = '12px';
    meta.style.color = 'rgba(255,255,255,0.85)';
    meta.textContent = `${detailData.item.mediaType.toUpperCase()} • ${detailData.item.subtitle}${detailData.item.runtimeText ? ` • ${detailData.item.runtimeText}` : ''}`;
    info.appendChild(meta);

    const ov = document.createElement('p');
    ov.style.margin = '0';
    ov.style.fontSize = '13px';
    ov.style.color = 'rgba(255,255,255,0.9)';
    ov.style.maxWidth = '600px';
    ov.textContent = detailData.item.overview || '';
    info.appendChild(ov);

    const ctaRow = document.createElement('div');
    ctaRow.style.display = 'flex';
    ctaRow.style.gap = '10px';
    ctaRow.style.flexWrap = 'wrap';
    if (detailData.trailerKey) {
      const trBtn = document.createElement('button');
      trBtn.type = 'button';
      trBtn.className = 'btn btn-primary btn-sm';
      trBtn.textContent = '▶ Watch Official Trailer';
      trBtn.addEventListener('click', () => {
        activeMedia = detailData.item;
        playerMode = 'trailer';
        const ifr = document.getElementById('trailer-iframe');
        if (ifr) ifr.src = `https://www.youtube.com/embed/${detailData.trailerKey}?autoplay=1&rel=0`;
        document.getElementById('mode-trailer-btn').hidden = false;
        isPlaying = true;
        renderNowPlaying();
        renderGlassBar();
        switchAppNav('nowPlaying');
      });
      ctaRow.appendChild(trBtn);
    }
    const npBtn = document.createElement('button');
    npBtn.type = 'button';
    npBtn.className = detailData.trailerKey ? 'btn btn-secondary btn-sm' : 'btn btn-primary btn-sm';
    npBtn.textContent = 'Open in Now Playing Theater';
    npBtn.addEventListener('click', () => {
      activeMedia = detailData.item;
      playerMode = 'hdr-lab';
      isPlaying = true;
      renderNowPlaying();
      renderGlassBar();
      switchAppNav('nowPlaying');
    });
    ctaRow.appendChild(npBtn);
    info.appendChild(ctaRow);

    split.appendChild(info);
    hero.appendChild(split);
    viewDetails.appendChild(hero);
  }

  function renderGrids() {
    const hTv = document.getElementById('home-tv-grid');
    const hMov = document.getElementById('home-movies-grid');
    const catGrid = document.getElementById('catalog-grid');
    const catHero = document.getElementById('catalog-hero');
    const catTitle = document.getElementById('catalog-title');
    const wlGrid = document.getElementById('watchlist-grid');
    const wlEmpty = document.getElementById('watchlist-empty');
    const locSec = document.getElementById('local-files-section');
    const locGrid = document.getElementById('local-files-grid');

    if (locSec && locGrid) {
      locSec.hidden = localFiles.length === 0;
      locGrid.textContent = '';
      localFiles.forEach((f) => locGrid.appendChild(createMediaCard(f)));
    }
    if (hTv) { hTv.textContent = ''; tvShows.slice(0, 6).forEach((t) => hTv.appendChild(createMediaCard(t))); }
    if (hMov) { hMov.textContent = ''; movies.slice(0, 6).forEach((m) => hMov.appendChild(createMediaCard(m))); }
    if (catTitle) catTitle.textContent = activeNav === 'tv' ? 'TV Shows' : 'Movies';
    if (catGrid) {
      const q = document.getElementById('app-search-input')?.value.trim() || '';
      const list = activeNav === 'tv' ? tvShows : (q && searchResults.length > 0 ? searchResults : movies);
      catGrid.textContent = '';
      list.forEach((item) => catGrid.appendChild(createMediaCard(item)));
    }
    if (catHero) {
      const showHero = activeNav === 'movies' && featuredHero && !(document.getElementById('app-search-input')?.value.trim());
      catHero.hidden = !showHero;
      if (showHero) {
        catHero.textContent = '';
        if (featuredHero.backdropUrl) {
          const bg = document.createElement('img');
          bg.src = featuredHero.backdropUrl;
          bg.alt = '';
          bg.style.position = 'absolute';
          bg.style.inset = '0';
          bg.style.width = '100%';
          bg.style.height = '100%';
          bg.style.objectFit = 'cover';
          catHero.appendChild(bg);
        }
        const grad = document.createElement('div');
        grad.style.position = 'absolute';
        grad.style.inset = '0';
        grad.style.background = 'linear-gradient(90deg, rgba(9,13,22,0.92) 0%, rgba(9,13,22,0.58) 50%, rgba(9,13,22,0.2) 100%)';
        catHero.appendChild(grad);
        const content = document.createElement('div');
        content.style.position = 'relative';
        content.style.zIndex = '2';
        content.style.maxWidth = '500px';
        content.style.display = 'flex';
        content.style.flexDirection = 'column';
        content.style.gap = '10px';
        if (featuredHero.logoUrl) {
          const lImg = document.createElement('img');
          lImg.src = featuredHero.logoUrl;
          lImg.alt = featuredHero.title;
          lImg.style.maxHeight = '52px';
          lImg.style.maxWidth = '260px';
          lImg.style.objectFit = 'contain';
          lImg.style.alignSelf = 'flex-start';
          content.appendChild(lImg);
        } else {
          const h2 = document.createElement('h3');
          h2.style.margin = '0';
          h2.style.fontSize = '22px';
          h2.textContent = featuredHero.title;
          content.appendChild(h2);
        }
        const ov = document.createElement('p');
        ov.style.margin = '0';
        ov.style.fontSize = '13px';
        ov.style.color = 'rgba(255,255,255,0.88)';
        ov.textContent = (featuredHero.overview || '').slice(0, 150) + '...';
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'btn btn-primary btn-sm';
        btn.style.width = 'fit-content';
        btn.textContent = '▶ View Details & Trailer';
        btn.addEventListener('click', () => openDetails(featuredHero));
        content.appendChild(ov);
        content.appendChild(btn);
        catHero.appendChild(content);
      }
    }
    if (wlGrid && wlEmpty) {
      wlEmpty.hidden = watchlist.length > 0;
      wlGrid.textContent = '';
      watchlist.forEach((w) => wlGrid.appendChild(createMediaCard(w)));
    }
  }

  // 4. Local File Picker & Drag/Drop
  function handleLocalFiles(files) {
    if (!files || files.length === 0) return;
    const added = Array.from(files).map((f, i) => {
      const url = URL.createObjectURL(f);
      const isAudio = f.type.startsWith('audio/') || /\.(mp3|flac|wav|m4a|ogg)$/i.test(f.name);
      return {
        id: `loc-${Date.now()}-${i}`,
        mediaType: isAudio ? 'music' : 'local',
        title: f.name.replace(/\.[^/.]+$/, ''),
        subtitle: isAudio ? 'Local Audio File' : 'Local Video File',
        posterUrl: null,
        backdropUrl: null,
        accentGradient: 'linear-gradient(135deg, #0f6cbd, #1e293b)',
        localObjectUrl: url,
      };
    });
    localFiles = [...added, ...localFiles];
    activeMedia = added[0];
    currentSec = 0;
    isPlaying = true;
    const vidEl = document.getElementById('local-video-el');
    const audEl = document.getElementById('local-audio-player');
    if (added[0].mediaType === 'music') {
      playerMode = 'audio';
      if (audEl) { audEl.src = added[0].localObjectUrl; audEl.play().catch(() => {}); }
    } else {
      playerMode = 'local-video';
      document.getElementById('mode-local-btn').hidden = false;
      if (vidEl) { vidEl.src = added[0].localObjectUrl; vidEl.play().catch(() => {}); }
    }
    renderGrids();
    renderNowPlaying();
    renderGlassBar();
    switchAppNav('nowPlaying');
  }

  const picker = document.getElementById('local-file-picker');
  document.getElementById('open-local-btn')?.addEventListener('click', () => picker?.click());
  document.getElementById('open-video-btn')?.addEventListener('click', () => picker?.click());
  picker?.addEventListener('change', (e) => handleLocalFiles(e.target.files));
  document.getElementById('app')?.addEventListener('dragover', (e) => e.preventDefault());
  document.getElementById('app')?.addEventListener('drop', (e) => {
    e.preventDefault();
    handleLocalFiles(e.dataTransfer.files);
  });

  // 5. Navigation & Filters
  function hideAllViews() {
    for (const id of ['view-details', 'view-home', 'view-catalog', 'view-videos', 'view-playlists', 'view-music', 'view-nowPlaying', 'view-settings']) {
      const el = document.getElementById(id);
      if (el) el.hidden = true;
    }
  }
  function switchAppNav(id) {
    activeNav = id;
    hideAllViews();
    document.querySelectorAll('[data-app-nav]').forEach((t) => {
      t.setAttribute('aria-selected', t.getAttribute('data-app-nav') === id ? 'true' : 'false');
    });
    if (id === 'movies' || id === 'tv') {
      const c = document.getElementById('view-catalog');
      if (c) c.hidden = false;
      renderGrids();
    } else {
      const p = document.getElementById(`view-${id}`);
      if (p) p.hidden = false;
    }
  }
  for (const t of document.querySelectorAll('[data-app-nav]')) {
    t.addEventListener('click', () => switchAppNav(t.getAttribute('data-app-nav')));
  }
  for (const j of document.querySelectorAll('[data-jump-nav]')) {
    j.addEventListener('click', () => switchAppNav(j.getAttribute('data-jump-nav')));
  }
  document.getElementById('pane-toggle-btn')?.addEventListener('click', () => {
    document.getElementById('app-shell-grid')?.classList.toggle('is-collapsed');
  });
  document.getElementById('app-search-form')?.addEventListener('submit', (e) => {
    e.preventDefault();
    const q = document.getElementById('app-search-input')?.value || '';
    switchAppNav('movies');
    loadAzurePosters(q);
  });
  for (const gBtn of document.querySelectorAll('[data-genre-id]')) {
    gBtn.addEventListener('click', () => {
      selectedGenre = gBtn.getAttribute('data-genre-id') || '';
      document.querySelectorAll('[data-genre-id]').forEach((b) => b.setAttribute('aria-pressed', b === gBtn ? 'true' : 'false'));
      loadAzurePosters(document.getElementById('app-search-input')?.value || '');
    });
  }
  document.getElementById('rail-reset-btn')?.addEventListener('click', () => {
    selectedGenre = '';
    selectedSort = 'trending';
    const inp = document.getElementById('app-search-input');
    if (inp) inp.value = '';
    loadAzurePosters('');
  });
  document.getElementById('rail-surprise-btn')?.addEventListener('click', () => {
    const pool = [...movies, ...tvShows];
    if (pool.length) openDetails(pool[Math.floor(Math.random() * pool.length)]);
  });
  document.getElementById('rail-refresh-btn')?.addEventListener('click', () => loadAzurePosters(document.getElementById('app-search-input')?.value || ''));
  document.getElementById('rail-toprated-btn')?.addEventListener('click', () => {
    selectedSort = selectedSort === 'top_rated' ? 'trending' : 'top_rated';
    loadAzurePosters(document.getElementById('app-search-input')?.value || '');
  });

  // 6. Episode Resolver & Snapshot Renderer
  function renderSampleEpisodeSnapshot(ep) {
    const pEl = document.getElementById('ep-poster');
    const lEl = document.getElementById('ep-logo');
    const sEl = document.getElementById('ep-still');
    const kEl = document.getElementById('ep-kind');
    const subEl = document.getElementById('ep-sub');
    const tEl = document.getElementById('ep-title');
    const oEl = document.getElementById('ep-overview');
    const stEl = document.getElementById('ep-steps');

    if (kEl) kEl.textContent = 'TV Episode (Azure TMDB)';
    if (tEl) tEl.textContent = ep.showTitle || 'Star Wars: Visions';
    if (subEl) subEl.textContent = ep.episodeLabel || '';
    if (oEl) oEl.textContent = ep.overview || '';
    if (lEl && ep.logoUrl) { lEl.src = ep.logoUrl; lEl.hidden = false; }
    if (sEl && ep.stillUrl) { sEl.src = ep.stillUrl; sEl.hidden = false; }
    if (pEl && ep.posterUrl) {
      pEl.textContent = '';
      const img = document.createElement('img');
      img.src = ep.posterUrl;
      img.alt = ep.showTitle;
      img.style.width = '100%';
      img.style.height = '100%';
      img.style.objectFit = 'cover';
      pEl.appendChild(img);
    }
    if (stEl) {
      stEl.textContent = '';
      ['Parsed show & episode tokens', 'Matched TMDB TV ID 114478 via Azure LumiereProxy', 'Loaded Series Poster, Clearlogo & Episode Still'].forEach((s) => {
        const li = document.createElement('li');
        li.textContent = s;
        stEl.appendChild(li);
      });
    }
  }

  document.getElementById('ep-match-btn')?.addEventListener('click', async () => {
    const q = document.getElementById('ep-input')?.value || '';
    if (window.location.hostname === '127.0.0.1' || window.location.hostname === 'localhost') {
      try {
        const res = await fetch(`http://127.0.0.1:3000/api/tmdb?action=episode&query=${encodeURIComponent(q)}`);
        if (res.ok) {
          const ep = await res.json();
          renderSampleEpisodeSnapshot(ep);
        }
      } catch { }
    }
  });
  for (const sb of document.querySelectorAll('[data-ep-sample]')) {
    sb.addEventListener('click', () => {
      const q = sb.getAttribute('data-ep-sample') || '';
      const inp = document.getElementById('ep-input');
      if (inp) inp.value = q;
      document.getElementById('ep-match-btn')?.click();
    });
  }

  // 7. Music + 10-Band EQ + Now Playing + Transport
  function renderMusic() {
    const host = document.getElementById('music-track-list');
    if (!host) return;
    host.textContent = '';
    AUDIO_TRACKS.forEach((trk, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = playerMode === 'audio' && activeTrackIdx === idx ? 'track-row is-active' : 'track-row';
      btn.innerHTML = '';
      const th = document.createElement('div');
      th.style.width = '34px'; th.style.height = '34px'; th.style.borderRadius = '6px'; th.style.background = trk.accent;
      th.style.color = '#fff'; th.style.display = 'flex'; th.style.alignItems = 'center'; th.style.justifyContent = 'center'; th.textContent = '♫';
      const tl = document.createElement('strong'); tl.style.fontSize = '13px'; tl.textContent = trk.title;
      const bd = document.createElement('span'); bd.className = 'badge hide-mobile'; bd.textContent = trk.folder;
      const ar = document.createElement('span'); ar.className = 'hide-mobile'; ar.style.fontSize = '12px'; ar.textContent = trk.artist;
      const du = document.createElement('span'); du.style.fontSize = '12px'; du.textContent = trk.duration;
      btn.appendChild(th); btn.appendChild(tl); btn.appendChild(bd); btn.appendChild(ar); btn.appendChild(du);
      btn.addEventListener('click', () => {
        activeTrackIdx = idx; playerMode = 'audio'; isPlaying = true; currentSec = 10; durationSec = 259;
        renderMusic(); renderNowPlaying(); renderGlassBar();
      });
      host.appendChild(btn);
    });
  }

  const EQ_BANDS = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
  const EQ_LABELS = ['31', '62', '125', '250', '500', '1k', '2k', '4k', '8k', '16k'];
  const EQ_PRESETS = { Flat: [0,0,0,0,0,0,0,0,0,0], 'Bass Boost': [6,5,4,2,0,-1,0,1,2,2], Rock: [4,3,1,-2,-1,2,4,5,5,4], 'Vocal Boost': [-3,-2,0,2,5,6,4,2,0,-1] };
  let eqGains = [...EQ_PRESETS['Bass Boost']];
  let eqAudioCtx = null; let eqFilters = []; let eqTimer = null;

  const eqGrid = document.getElementById('eq-sliders-grid');
  function syncEq() {
    document.querySelectorAll('[data-eq-db]').forEach((el, i) => { const v = eqGains[i] || 0; el.textContent = `${v > 0 ? `+${v}` : v}dB`; });
    document.querySelectorAll('[data-eq-range]').forEach((el, i) => { el.value = String(eqGains[i] || 0); if (eqFilters[i] && eqAudioCtx) eqFilters[i].gain.setTargetAtTime(eqGains[i], eqAudioCtx.currentTime, 0.04); });
  }
  if (eqGrid) {
    EQ_BANDS.forEach((_, idx) => {
      const col = document.createElement('div'); col.className = 'eq-col';
      const db = document.createElement('span'); db.style.fontSize = '11px'; db.style.fontWeight = '700'; db.style.color = 'var(--colorBrandForeground1)'; db.setAttribute('data-eq-db', String(idx));
      const inp = document.createElement('input'); inp.type = 'range'; inp.min = '-12'; inp.max = '12'; inp.value = String(eqGains[idx]); inp.className = 'eq-range-v'; inp.setAttribute('data-eq-range', String(idx));
      inp.addEventListener('input', () => { eqGains[idx] = Number(inp.value); syncEq(); });
      const lbl = document.createElement('span'); lbl.style.fontSize = '11px'; lbl.textContent = EQ_LABELS[idx];
      col.appendChild(db); col.appendChild(inp); col.appendChild(lbl); eqGrid.appendChild(col);
    });
    syncEq();
  }
  for (const pb of document.querySelectorAll('[data-eq-preset]')) {
    pb.addEventListener('click', () => {
      const name = pb.getAttribute('data-eq-preset');
      if (EQ_PRESETS[name]) { eqGains = [...EQ_PRESETS[name]]; document.getElementById('eq-preset-badge').textContent = `Preset: ${name}`; document.querySelectorAll('[data-eq-preset]').forEach((b) => b.setAttribute('aria-pressed', b === pb ? 'true' : 'false')); syncEq(); }
    });
  }
  document.getElementById('eq-audio-btn')?.addEventListener('click', async (e) => {
    const btn = e.currentTarget;
    if (eqAudioCtx) { clearInterval(eqTimer); eqAudioCtx.close().catch(() => {}); eqAudioCtx = null; btn.textContent = 'Hear Live EQ Shaping'; return; }
    try {
      eqAudioCtx = new window.AudioContext(); await eqAudioCtx.resume();
      const master = eqAudioCtx.createGain(); master.gain.value = 0.08; master.connect(eqAudioCtx.destination);
      eqFilters = EQ_BANDS.map((f, i) => { const flt = eqAudioCtx.createBiquadFilter(); flt.type = i === 0 ? 'lowshelf' : i === 9 ? 'highshelf' : 'peaking'; flt.frequency.value = f; flt.gain.value = eqGains[i]; return flt; });
      for (let i = 0; i < 9; i++) eqFilters[i].connect(eqFilters[i + 1]);
      eqFilters[9].connect(master);
      const pulse = () => { if (!eqAudioCtx) return; const now = eqAudioCtx.currentTime; [110, 164.81, 220, 329.63].forEach((freq) => { const o = eqAudioCtx.createOscillator(); const g = eqAudioCtx.createGain(); o.frequency.setValueAtTime(freq, now); g.gain.setValueAtTime(0.0001, now); g.gain.exponentialRampToValueAtTime(0.24, now + 0.08); g.gain.exponentialRampToValueAtTime(0.0001, now + 1.2); o.connect(g); g.connect(eqFilters[0]); o.start(now); o.stop(now + 1.25); }); };
      pulse(); eqTimer = setInterval(pulse, 1300); btn.textContent = 'Stop Audio Preview';
    } catch { }
  });

  // HDR Lab + Visualizer + Transport
  let hdrSplit = 58; let hdrOp = 'ACES';
  const HDR_BG = { ACES: 'linear-gradient(135deg, #0b1f44 0%, #7c2d12 48%, #be185d 100%)', 'BT.2408': 'linear-gradient(135deg, #0a2442 0%, #9a3412 52%, #b45309 100%)', Reinhard: 'linear-gradient(135deg, #1b2845 0%, #6d3b47 54%, #9d4e4e 100%)', Clip: 'linear-gradient(135deg, #101d3b 0%, #dc2626 58%, #fef08a 100%)' };
  function renderHdr() {
    const lyr = document.getElementById('hdr-layer'); const div = document.getElementById('hdr-divider'); const rng = document.getElementById('hdr-split-range');
    if (lyr) { lyr.style.clipPath = `inset(0 ${100 - hdrSplit}% 0 0)`; lyr.style.background = HDR_BG[hdrOp]; }
    if (div) div.style.left = `${hdrSplit}%`;
    if (rng) rng.value = String(hdrSplit);
    document.getElementById('hdr-split-label').textContent = `Split (${hdrSplit}%)`;
    document.getElementById('hdr-left-badge').textContent = `HDR Tone-Mapped (${hdrOp})`;
  }
  document.getElementById('hdr-split-range')?.addEventListener('input', (e) => { hdrSplit = Number(e.target.value); renderHdr(); });
  for (const ob of document.querySelectorAll('[data-hdr-op]')) { ob.addEventListener('click', () => { hdrOp = ob.getAttribute('data-hdr-op'); document.querySelectorAll('[data-hdr-op]').forEach((b) => b.setAttribute('aria-pressed', b === ob ? 'true' : 'false')); renderHdr(); }); }

  const visHost = document.getElementById('np-visualizer');
  const VIS_BASE = [26,48,74,58,86,62,42,78,92,68,52,84,66,44,58,36];
  if (visHost) VIS_BASE.forEach(() => { const d = document.createElement('div'); d.style.borderRadius = '4px'; d.style.background = 'linear-gradient(180deg, #60a5fa, #0f6cbd)'; d.style.transition = 'height 260ms ease'; visHost.appendChild(d); });

  function renderNowPlaying() {
    const trk = AUDIO_TRACKS[activeTrackIdx] || AUDIO_TRACKS[0];
    document.getElementById('np-title').textContent = playerMode === 'audio' ? trk.title : activeMedia.title;
    document.getElementById('np-sub').textContent = playerMode === 'audio' ? `${trk.artist}` : (activeMedia.subtitle || '');
    document.getElementById('np-local-video-pane').hidden = playerMode !== 'local-video';
    document.getElementById('np-trailer-pane').hidden = playerMode !== 'trailer';
    document.getElementById('np-hdr-pane').hidden = playerMode !== 'hdr-lab';
    document.getElementById('np-audio-pane').hidden = playerMode !== 'audio';
    const amb = document.getElementById('np-ambient-img');
    const url = activeMedia.backdropUrl || activeMedia.posterUrl;
    if (amb) { if (url) { amb.src = url; amb.hidden = false; } else amb.hidden = true; }
    if (visHost) Array.from(visHost.children).forEach((b, i) => { b.style.height = `${isPlaying ? Math.min(96, Math.max(22, ((VIS_BASE[i] + Math.floor(currentSec) * ((i % 3) + 1)) % 76) + 20)) : 22}%`; });
  }
  for (const nb of document.querySelectorAll('[data-np-mode]')) { nb.addEventListener('click', () => { playerMode = nb.getAttribute('data-np-mode'); document.querySelectorAll('[data-np-mode]').forEach((b) => b.setAttribute('aria-pressed', b === nb ? 'true' : 'false')); renderNowPlaying(); renderGlassBar(); }); }

  function renderGlassBar() {
    const trk = AUDIO_TRACKS[activeTrackIdx] || AUDIO_TRACKS[0];
    document.getElementById('glass-title').textContent = playerMode === 'audio' ? trk.title : activeMedia.title;
    document.getElementById('glass-sub').textContent = playerMode === 'audio' ? trk.artist : (activeMedia.subtitle || '');
    document.getElementById('glass-play-btn').textContent = isPlaying ? '❚❚' : '▶';
    document.getElementById('glass-elapsed').textContent = fmtClock(currentSec);
    document.getElementById('glass-duration').textContent = fmtClock(durationSec);
    const sl = document.getElementById('glass-slider'); sl.max = String(Math.max(1, durationSec)); sl.value = String(Math.min(durationSec, Math.floor(currentSec)));
    const th = document.getElementById('glass-thumb'); th.textContent = '';
    const u = playerMode === 'audio' ? null : (activeMedia.posterUrl || activeMedia.backdropUrl);
    if (u) { const im = document.createElement('img'); im.src = u; im.alt = ''; im.style.width = '100%'; im.style.height = '100%'; im.style.objectFit = 'cover'; th.appendChild(im); } else th.textContent = '♫';
  }
  document.getElementById('glass-play-btn')?.addEventListener('click', () => { isPlaying = !isPlaying; renderGlassBar(); renderNowPlaying(); });
  document.getElementById('glass-prev-btn')?.addEventListener('click', () => { const pool = [...movies, ...tvShows]; if (pool.length) { activeMedia = pool[(pool.findIndex((i) => i.id === activeMedia.id) - 1 + pool.length) % pool.length]; playerMode = 'hdr-lab'; currentSec = 0; renderNowPlaying(); renderGlassBar(); } });
  document.getElementById('glass-next-btn')?.addEventListener('click', () => { const pool = [...movies, ...tvShows]; if (pool.length) { activeMedia = pool[(pool.findIndex((i) => i.id === activeMedia.id) + 1) % pool.length]; playerMode = 'hdr-lab'; currentSec = 0; renderNowPlaying(); renderGlassBar(); } });
  document.getElementById('glass-slider')?.addEventListener('input', (e) => { currentSec = Number(e.target.value); renderGlassBar(); });
  setInterval(() => { if (isPlaying && playerMode !== 'local-video') { currentSec = currentSec + 1 >= durationSec ? 0 : currentSec + 1; renderGlassBar(); renderNowPlaying(); } }, 1000);

  // Install Pivots + Copy + Releases
  const installTabs = Array.from(document.querySelectorAll('[data-install-tab]'));
  installTabs.forEach((tab) => tab.addEventListener('click', () => {
    installTabs.forEach((t) => { const a = t === tab; t.setAttribute('aria-selected', a ? 'true' : 'false'); const p = document.getElementById(t.getAttribute('aria-controls') || ''); if (p) p.hidden = !a; });
  }));
  for (const cb of document.querySelectorAll('[data-copy-target]')) {
    cb.addEventListener('click', async () => { const t = document.getElementById(cb.getAttribute('data-copy-target') || ''); if (!t) return; try { await navigator.clipboard.writeText(t.textContent.trim()); cb.textContent = 'Copied'; setTimeout(() => { cb.textContent = 'Copy Command'; }, 2000); } catch { } });
  }
  let allReleases = []; let relChannel = 'all';
  function renderReleases() {
    const g = document.getElementById('releases-grid'); if (!g) return; g.textContent = '';
    const f = allReleases.filter((r) => relChannel === 'stable' ? !r.prerelease : relChannel === 'preview' ? !!r.prerelease : true);
    if (!f.length) { const d = document.createElement('article'); d.className = 'release-card'; d.textContent = 'No releases in this channel yet.'; g.appendChild(d); return; }
    f.slice(0, 4).forEach((rel) => {
      const c = document.createElement('article'); c.className = 'release-card';
      const top = document.createElement('div'); top.className = 'release-top';
      const h3 = document.createElement('h3'); h3.className = 'release-title'; h3.textContent = rel.name || rel.tag;
      const bd = document.createElement('span'); bd.className = rel.prerelease ? 'badge badge-warning' : 'badge badge-success'; bd.textContent = rel.prerelease ? 'Pre-release (Test)' : 'Stable';
      top.appendChild(h3); top.appendChild(bd); c.appendChild(top);
      const m = document.createElement('div'); m.className = 'release-meta'; m.textContent = [rel.date, rel.bundleSize].filter(Boolean).join(' • '); c.appendChild(m);
      const act = document.createElement('div'); act.style.display = 'flex'; act.style.gap = '8px';
      if (rel.bundleUrl) { const b = document.createElement('a'); b.className = 'btn btn-primary btn-sm'; b.href = rel.bundleUrl; b.textContent = 'Download Bundle'; act.appendChild(b); }
      c.appendChild(act); g.appendChild(c);
    });
  }
  for (const ch of document.querySelectorAll('[data-release-channel]')) {
    ch.addEventListener('click', () => { relChannel = ch.getAttribute('data-release-channel'); document.querySelectorAll('[data-release-channel]').forEach((b) => b.setAttribute('aria-pressed', b === ch ? 'true' : 'false')); renderReleases(); });
  }
  (async () => {
    try { const r = await fetch('./releases.json'); if (r.ok) { const d = await r.json(); if (d.releases?.length) { allReleases = d.releases; renderReleases(); } } } catch { }
    try {
      const api = await fetch('https://api.github.com/repos/trailblazer-99/Lumiere/releases?per_page=6');
      if (api.ok) {
        const items = await api.json();
        allReleases = items.map((r) => { const b = (r.assets || []).find((a) => a.name?.endsWith('.msixbundle')); return { tag: r.tag_name, name: r.name, date: r.published_at?.slice(0, 10) || '', prerelease: !!r.prerelease, bundleUrl: b ? b.browser_download_url : r.html_url, bundleSize: b ? `${(b.size / 1048576).toFixed(1)} MB` : '' }; });
        renderReleases();
      }
    } catch { }
  })();

  renderMusic();
  renderHdr();
  renderNowPlaying();
  renderGlassBar();
  loadAzurePosters('');
})();
