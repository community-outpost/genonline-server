// Browser side of the staff chat page: scrolling, the height above a phone keyboard, the Enter key, stored settings and alerts
const narrow = window.matchMedia("(max-width: 47.99rem)");

export function isNarrow() {
  return narrow.matches;
}

export function load(key) {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

export function save(key, value) {
  try {
    localStorage.setItem(key, value);
  } catch {
    // private windows and full storage: the setting holds until the page closes
  }
}

export function isVisible() {
  return document.visibilityState === "visible";
}

export function attach(root, lines, dotNetRef) {
  let stick = true;
  let held = null;

  const toEnd = () => {
    lines.scrollTop = lines.scrollHeight;
  };
  const onScroll = () => {
    stick = lines.scrollHeight - lines.scrollTop - lines.clientHeight < 48;
    root.toggleAttribute("data-away", !stick);
  };
  const settle = () => {
    if (held !== null) {
      lines.scrollTop = lines.scrollHeight - held;
      held = null;
      onScroll();
    } else if (stick) {
      toEnd();
    }
  };

  // the page takes what is left of the visible screen, which shrinks while a phone keyboard is open
  const fit = () => {
    const view = window.visualViewport;
    const top = root.getBoundingClientRect().top + window.scrollY;
    root.style.setProperty("--go-chat-height", Math.max(160, Math.floor((view ? view.height : window.innerHeight) - top)) + "px");
    if (view && view.height < window.innerHeight - 80) {
      window.scrollTo(0, 0);
    }
    if (stick) {
      toEnd();
    }
  };

  const onKey = (event) => {
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing && event.target.matches("[data-composer]")) {
      event.preventDefault();
      dotNetRef.invokeMethodAsync("SendFromKeyboard");
    }
  };
  const onVisible = () => {
    if (isVisible()) {
      dotNetRef.invokeMethodAsync("PageShown");
    }
  };

  const changes = new MutationObserver(settle);
  changes.observe(lines, { childList: true, subtree: true, characterData: true });
  const sizes = new ResizeObserver(() => stick && toEnd());
  sizes.observe(lines);
  lines.addEventListener("scroll", onScroll, { passive: true });
  root.addEventListener("keydown", onKey);
  root.addEventListener("click", () => {
    try {
      wake();
    } catch {
      // no sound in this browser
    }
  }, { once: true });
  document.addEventListener("visibilitychange", onVisible);
  window.addEventListener("resize", fit);
  window.visualViewport?.addEventListener("resize", fit);
  fit();

  return {
    end() {
      stick = true;
      held = null;
      root.removeAttribute("data-away");
      toEnd();
    },
    // keeps the line being read in place while older ones are added above it
    hold() {
      held = lines.scrollHeight - lines.scrollTop;
    },
    isAtEnd() {
      return stick;
    },
    show(id) {
      const line = lines.querySelector(`[data-line="${id}"]`);
      if (!line) {
        return false;
      }
      stick = false;
      line.scrollIntoView({ block: "center" });
      line.classList.remove("go-chat-line-found");
      void line.offsetWidth;
      line.classList.add("go-chat-line-found");
      return true;
    },
    dispose() {
      changes.disconnect();
      sizes.disconnect();
      document.removeEventListener("visibilitychange", onVisible);
      window.removeEventListener("resize", fit);
      window.visualViewport?.removeEventListener("resize", fit);
    }
  };
}

export async function askToNotify() {
  // Chrome on Android shows notifications from a service worker only
  if (!("Notification" in window) || /Android/i.test(navigator.userAgent)) {
    return "unsupported";
  }
  return Notification.permission === "default" ? await Notification.requestPermission() : Notification.permission;
}

export function notify(title, body, tag) {
  if (!("Notification" in window) || Notification.permission !== "granted") {
    return;
  }
  try {
    const note = new Notification(title, { body, tag });
    note.onclick = () => {
      window.focus();
      note.close();
    };
  } catch {
    // a browser that shows notifications from a service worker only
  }
}

let audio;

// a phone lets a page make sound only once it was touched
function wake() {
  audio ??= new AudioContext();
  if (audio.state === "suspended") {
    audio.resume();
  }
}

export function beep() {
  try {
    wake();
    const tone = audio.createOscillator();
    const level = audio.createGain();
    tone.frequency.value = 660;
    level.gain.setValueAtTime(0.08, audio.currentTime);
    level.gain.exponentialRampToValueAtTime(0.001, audio.currentTime + 0.35);
    tone.connect(level).connect(audio.destination);
    tone.start();
    tone.stop(audio.currentTime + 0.35);
  } catch {
    // no sound before the first click on the page
  }
}
