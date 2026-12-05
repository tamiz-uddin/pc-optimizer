(() => {
  'use strict';

  /* ---------- Theme Toggle ---------- */
  const root = document.documentElement;
  const themeBtn = document.getElementById('themeToggle');
  const savedTheme = localStorage.getItem('pco-theme');
  if (savedTheme === 'light' || savedTheme === 'dark') {
    root.setAttribute('data-theme', savedTheme);
  }

  function updateThemeIcon() {
    if (!themeBtn) return;
    const isLight = root.getAttribute('data-theme') === 'light';
    themeBtn.setAttribute('aria-label', isLight ? 'Switch to dark mode' : 'Switch to light mode');
    themeBtn.innerHTML = isLight
      ? '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>'
      : '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="5"/><line x1="12" y1="1" x2="12" y2="3"/><line x1="12" y1="21" x2="12" y2="23"/><line x1="4.22" y1="4.22" x2="5.64" y2="5.64"/><line x1="18.36" y1="18.36" x2="19.78" y2="19.78"/><line x1="1" y1="12" x2="3" y2="12"/><line x1="21" y1="12" x2="23" y2="12"/><line x1="4.22" y1="19.78" x2="5.64" y2="18.36"/><line x1="18.36" y1="5.64" x2="19.78" y2="4.22"/></svg>';
  }

  updateThemeIcon();
  themeBtn?.addEventListener('click', () => {
    const next = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
    root.setAttribute('data-theme', next);
    localStorage.setItem('pco-theme', next);
    updateThemeIcon();
  });

  /* ---------- Mobile Menu ---------- */
  const mobileBtn = document.getElementById('mobileMenuBtn');
  const mobileDrawer = document.getElementById('mobileDrawer');
  mobileBtn?.addEventListener('click', () => {
    mobileDrawer?.classList.toggle('open');
  });
  mobileDrawer?.querySelectorAll('a').forEach(link => {
    link.addEventListener('click', () => mobileDrawer.classList.remove('open'));
  });

  /* ---------- Hero Interactive Screenshot Switcher ---------- */
  const screens = {
    dashboard: {
      src: 'screenshots/dashboard.png',
      title: 'Real-Time Dashboard',
      desc: '270° radial gauges, gradient sparklines, live titlebar CPU/RAM telemetry, and drive capacity bars.'
    },
    agent: {
      src: 'screenshots/ai-agent.png',
      title: 'Autonomous AI Agent (Ctrl+K)',
      desc: '10 read-only tools, 14 reversible actions, collapsible execution traces, Before → After verification, and inline Undo.'
    },
    health: {
      src: 'screenshots/health.png',
      title: 'Health & Security + AI Doctor',
      desc: 'Instant native Defender/Firewall checks, SMART disk & battery wear, crash diagnostics, and HTML report export.'
    },
    processes: {
      src: 'screenshots/processes.png',
      title: 'Processes & Efficiency Mode',
      desc: 'Live CPU, RAM, and per-app GPU %, Windows 11 EcoQoS throttling, and offline memory-leak detection.'
    },
    cleaner: {
      src: 'screenshots/cleaner.png',
      title: 'Link-Safe Cleaner',
      desc: 'Handle-based TOCTOU-safe cleaning for user temp, GPU shaders, browsers, 9 dev caches, and elevated Windows targets.'
    },
    performance: {
      src: 'screenshots/performance.png',
      title: 'Power & Reversible Performance Profiles',
      desc: 'Game, Focus, and Battery Saver presets with EcoQoS auto-throttling and trigger-app auto-switching.'
    }
  };

  const heroImg = document.getElementById('heroScreenImg');
  const heroTitle = document.getElementById('heroScreenTitle');
  const heroDesc = document.getElementById('heroScreenDesc');
  const heroTabs = document.querySelectorAll('.showcase-tab');

  heroTabs.forEach(tab => {
    tab.addEventListener('click', () => {
      const key = tab.getAttribute('data-screen');
      const data = key ? screens[key] : null;
      if (!data || !heroImg) return;

      heroTabs.forEach(t => t.classList.remove('active'));
      tab.classList.add('active');

      heroImg.style.opacity = '0.35';
      setTimeout(() => {
        heroImg.src = data.src;
        heroImg.alt = `PC Optimizer 4 — ${data.title}`;
        if (heroTitle) heroTitle.textContent = data.title;
        if (heroDesc) heroDesc.textContent = data.desc;
        heroImg.style.opacity = '1';
      }, 90);
    });
  });

  /* ---------- AI Provider Switcher ---------- */
  const providers = {
    offline: {
      title: 'Built-in Offline Smart Agent — Zero Setup, Zero Internet',
      text: 'Works immediately out of the box with zero API keys and zero network traffic. Inspects live telemetry, CPU spikes, memory leaks, startup apps, and cleanup targets locally.'
    },
    ollama: {
      title: 'Local Ollama — Private On-Device LLMs',
      text: 'Connects strictly to localhost / 127.0.0.1. Run Llama, Qwen, Gemma, or Mistral locally with full multi-step tool calling while every byte stays on your machine.'
    },
    gemini: {
      title: 'Google Gemini API (BYOK) — Encrypted with Windows DPAPI',
      text: 'Bring your own Gemini API key. Keys are encrypted at rest with Windows CryptProtectData (DPAPI) and transmitted via request header — never logged or synced.'
    },
    openai: {
      title: 'OpenAI-Compatible — LM Studio, OpenRouter, Groq, or OpenAI',
      text: 'Point to any local or cloud OpenAI-compatible /v1/chat/completions endpoint with custom model selection and English or Bangla/Banglish responses.'
    }
  };

  const providerBtns = document.querySelectorAll('.provider-btn');
  const providerTitle = document.getElementById('providerTitle');
  const providerText = document.getElementById('providerText');

  providerBtns.forEach(btn => {
    btn.addEventListener('click', () => {
      const key = btn.getAttribute('data-provider');
      const info = key ? providers[key] : null;
      if (!info) return;
      providerBtns.forEach(b => b.classList.remove('active'));
      btn.classList.add('active');
      if (providerTitle) providerTitle.textContent = info.title;
      if (providerText) providerText.textContent = info.text;
    });
  });

  /* ---------- Install Tabs ---------- */
  const installTabs = document.querySelectorAll('.install-tab');
  const installPanels = document.querySelectorAll('.install-panel');

  installTabs.forEach(tab => {
    tab.addEventListener('click', () => {
      const target = tab.getAttribute('data-install');
      installTabs.forEach(t => t.classList.remove('active'));
      installPanels.forEach(p => p.classList.remove('active'));
      tab.classList.add('active');
      document.getElementById(`panel-${target}`)?.classList.add('active');
    });
  });

  /* ---------- Copy to Clipboard ---------- */
  async function copyText(text, triggerEl, defaultLabel) {
    try {
      await navigator.clipboard.writeText(text);
      triggerEl.textContent = 'Copied!';
      setTimeout(() => { triggerEl.textContent = defaultLabel; }, 1600);
    } catch {
      triggerEl.textContent = 'Select & Copy';
      setTimeout(() => { triggerEl.textContent = defaultLabel; }, 1600);
    }
  }

  document.querySelectorAll('[data-copy]').forEach(btn => {
    const original = btn.textContent || 'Copy';
    btn.addEventListener('click', () => {
      const value = btn.getAttribute('data-copy');
      if (value) copyText(value, btn, original);
    });
  });

  /* ---------- Screenshot Lightbox ---------- */
  const lightbox = document.getElementById('lightbox');
  const lightboxImg = document.getElementById('lightboxImg');
  const lightboxCaption = document.getElementById('lightboxCaption');
  const lightboxClose = document.getElementById('lightboxClose');

  function openLightbox(src, caption) {
    if (!lightbox || !lightboxImg) return;
    lightboxImg.src = src;
    lightboxImg.alt = caption || 'PC Optimizer screenshot';
    if (lightboxCaption) lightboxCaption.textContent = caption || '';
    lightbox.classList.add('open');
    document.body.style.overflow = 'hidden';
  }

  function closeLightbox() {
    if (!lightbox) return;
    lightbox.classList.remove('open');
    document.body.style.overflow = '';
  }

  document.getElementById('heroWindowTrigger')?.addEventListener('click', () => {
    if (heroImg) {
      openLightbox(heroImg.src, `${heroTitle?.textContent || ''} — ${heroDesc?.textContent || ''}`);
    }
  });

  document.querySelectorAll('[data-lightbox]').forEach(el => {
    el.addEventListener('click', () => {
      const img = el.querySelector('img');
      const caption = el.getAttribute('data-lightbox') || img?.alt || '';
      if (img) openLightbox(img.src, caption);
    });
  });

  lightboxClose?.addEventListener('click', closeLightbox);
  lightbox?.addEventListener('click', e => {
    if (e.target === lightbox) closeLightbox();
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') closeLightbox();
  });

  /* ---------- Scroll Reveal ---------- */
  const reveals = document.querySelectorAll('.reveal');
  if ('IntersectionObserver' in window) {
    const observer = new IntersectionObserver(entries => {
      entries.forEach(entry => {
        if (entry.isIntersecting) {
          entry.target.classList.add('visible');
          observer.unobserve(entry.target);
        }
      });
    }, { threshold: 0.08 });
    reveals.forEach(el => observer.observe(el));
  } else {
    reveals.forEach(el => el.classList.add('visible'));
  }
})();
