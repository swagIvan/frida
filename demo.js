const demo = document.querySelector("[data-demo]");
const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
const scenarios = {
  weather: {
    label: "Пример прогноза",
    phrase: "Какая погода завтра в Москве?",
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
  let selected = "weather";
  let timers = [];
  let hasPlayed = false;

  function show(phase, title, subtitle, content) {
    demo.dataset.phase = phase;
    status.textContent = title;
    caption.textContent = subtitle;
    readout.textContent = content;
  }

  function play(name = selected) {
    if (!scenarios[name]) return;
    hasPlayed = true;
    selected = name;
    timers.forEach(clearTimeout);
    timers = [];
    const scenario = scenarios[name];
    phrase.textContent = "«" + scenario.phrase + "»";
    responseLabel.textContent = scenario.label;
    controls.forEach(button => button.setAttribute("aria-pressed", String(button.dataset.demoCommand === name)));
    announcement.textContent = "";
    reply.textContent = "Фрида готовит ответ.";

    function finish() {
      reply.textContent = scenario.reply;
      show("ready", "Готова", "Всегда рядом", scenario.reply);
      announcement.textContent = "Пример команды. " + scenario.phrase + " Ответ. " + scenario.reply;
    }

    if (reducedMotion.matches) {
      finish();
      return;
    }

    show("listening", "Слушаю", "Я тебя слушаю", scenario.phrase);
    timers.push(setTimeout(() => show("thinking", "Распознаю", "Распознаю фразу", scenario.phrase), 1150));
    timers.push(setTimeout(() => {
      reply.textContent = scenario.reply;
      show("answering", "Отвечаю", "Отвечаю", scenario.reply);
    }, 1910));
    timers.push(setTimeout(finish, 4100));
  }

  for (const control of controls) {
    control.addEventListener("click", () => play(control.dataset.demoCommand));
  }
  demo.querySelector("[data-replay]").addEventListener("click", () => play());
  for (const link of document.querySelectorAll("[data-play-demo]")) {
    link.addEventListener("click", () => play());
  }
  reducedMotion.addEventListener("change", () => {
    if (reducedMotion.matches && hasPlayed) play();
  });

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
