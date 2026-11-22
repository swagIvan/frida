const demo = document.querySelector("[data-demo]");
const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
const audioTiming = {"weather": [2.645, 3.265, 6.832], "launch": [1.907, 2.527, 4.407], "dictation": [2.22, 2.84, 3.72], "music": [1.52, 2.14, 3.083]};
const scenarios = {
  weather: {
    label: "Пример прогноза",
    phrase: "Фрида, какая погода завтра в Москве?",
    reply: "Москва. Завтра облачно, плюс пять градусов.",
  },
  launch: {
    label: "Своя команда",
    phrase: "Открой рабочую папку.",
    reply: "Открываю рабочую папку.",
  },
  dictation: {
    label: "Диктовка",
    phrase: "Записать идею для проекта.",
    reply: "Записать идею для проекта.",
  },
  music: {
    label: "Музыка",
    phrase: "Продолжи музыку.",
    reply: "Хорошо.",
  },
};

if (demo) {
  const controls = [...demo.querySelectorAll("[data-demo-command]")];
  const status = demo.querySelector("[data-status]");
  const caption = demo.querySelector("[data-caption]");
  const readout = demo.querySelector("[data-readout]");
  const phrase = demo.querySelector("[data-phrase]");
  const reply = demo.querySelector("[data-side-reply]");
  const responseLabel = demo.querySelector("[data-response-label]");
  const announcement = demo.querySelector("[data-announcement]");
  const audio = demo.querySelector("[data-demo-audio]");
  const audioStatus = demo.querySelector("[data-audio-status]");
  const soundButton = demo.querySelector("[data-sound]");
  let selected = "weather";
  let soundEnabled = true;
  let animation = 0;
  let runId = 0;
  let hasPlayed = false;

  function show(phase, title, subtitle, content) {
    demo.dataset.phase = phase;
    status.textContent = title;
    caption.textContent = subtitle;
    readout.textContent = content;
  }

  function play(name = selected, byGesture = false) {
    if (!scenarios[name]) return;
    const id = ++runId;
    cancelAnimationFrame(animation);
    audio.onended = null;
    audio.onerror = null;
    audio.pause();
    hasPlayed = true;
    selected = name;
    const scenario = scenarios[name];
    const [listeningUntil, replyAt, duration] = audioTiming[name] ?? [1.15, 1.91, 4.1];
    phrase.textContent = "«" + scenario.phrase + "»";
    responseLabel.textContent = scenario.label;
    controls.forEach(button => button.setAttribute("aria-pressed", String(button.dataset.demoCommand === name)));
    announcement.textContent = "";
    reply.textContent = "Фрида готовит ответ.";

    function finish() {
      if (id !== runId) return;
      cancelAnimationFrame(animation);
      reply.textContent = scenario.reply;
      show("ready", "Готова", "Всегда рядом", scenario.reply);
      announcement.textContent = "Пример команды. " + scenario.phrase + " Ответ. " + scenario.reply;
    }

    function animate(readTime) {
      let lastPhase = "listening";
      function frame() {
        if (id !== runId) return;
        const seconds = readTime();
        if (seconds >= duration) {
          finish();
          return;
        }
        const phase = seconds < listeningUntil ? "listening" : seconds < replyAt ? "thinking" : "answering";
        if (phase !== lastPhase) {
          lastPhase = phase;
          if (phase === "thinking") show(phase, "Распознаю", "Распознаю фразу", scenario.phrase);
          if (phase === "answering") {
            reply.textContent = scenario.reply;
            const label = name === "dictation" ? "Ввожу текст" : "Отвечаю";
            show(phase, label, label, scenario.reply);
          }
        }
        animation = requestAnimationFrame(frame);
      }
      animation = requestAnimationFrame(frame);
    }

    show("listening", "Слушаю", "Я тебя слушаю", scenario.phrase);
    const silently = () => {
      if (reducedMotion.matches) finish();
      else {
        const start = performance.now();
        animate(() => (performance.now() - start) / 1000);
      }
    };
    audioStatus.textContent = soundEnabled ? "Звук по нажатию" : "Без звука";
    if (!soundEnabled || !byGesture) {
      silently();
      return;
    }

    let failed = false;
    const fallback = () => {
      if (id !== runId || failed) return;
      failed = true;
      cancelAnimationFrame(animation);
      audioStatus.textContent = "Звук недоступен";
      silently();
    };
    audio.onended = () => {
      if (id === runId) audioStatus.textContent = soundEnabled ? "Звук по нажатию" : "Без звука";
      finish();
    };
    audio.onerror = fallback;
    audio.muted = false;
    audio.src = "./frida-demo-" + name + ".wav";
    audio.play().then(() => {
      if (id !== runId || failed) return;
      audioStatus.textContent = soundEnabled ? "Со звуком" : "Без звука";
      animate(() => audio.currentTime);
    }).catch(fallback);
  }

  for (const control of controls) {
    control.addEventListener("click", () => play(control.dataset.demoCommand, true));
  }
  demo.querySelector("[data-replay]").addEventListener("click", () => play(selected, true));
  soundButton.addEventListener("click", () => {
    soundEnabled = !soundEnabled;
    soundButton.setAttribute("aria-pressed", String(soundEnabled));
    audio.muted = !soundEnabled;
    audioStatus.textContent = soundEnabled ? (audio.paused ? "Звук по нажатию" : "Со звуком") : "Без звука";
  });
  for (const link of document.querySelectorAll("[data-play-demo]")) {
    link.addEventListener("click", () => play(selected, true));
  }

  if ("IntersectionObserver" in window && !reducedMotion.matches) {
    const demoObserver = new IntersectionObserver(entries => {
      if (!entries.some(entry => entry.isIntersecting)) return;
      demoObserver.disconnect();
      if (!hasPlayed) play();
    }, { threshold: 0.46 });
    demoObserver.observe(demo.querySelector(".stage"));
  }
}

if ("IntersectionObserver" in window && !reducedMotion.matches) {
  const revealObserver = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      entry.target.classList.remove("is-pending");
      revealObserver.unobserve(entry.target);
    }
  }, { threshold: 0.12 });
  for (const element of document.querySelectorAll(".reveal")) {
    if (element.getBoundingClientRect().top >= window.innerHeight) {
      element.classList.add("is-pending");
      revealObserver.observe(element);
    }
  }
}
