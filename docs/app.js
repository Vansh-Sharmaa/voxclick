(function () {
  "use strict";

  var root = document.documentElement;
  var nav = document.getElementById("nav");
  var burger = document.getElementById("burger");
  var themeBtn = document.getElementById("themeToggle");

  /* ── Theme: follow the OS unless the user has chosen ── */
  var stored = null;
  try { stored = localStorage.getItem("voxclick-theme"); } catch (e) {}
  if (stored === "light" || stored === "dark") {
    root.setAttribute("data-theme", stored);
  }

  function isDark() {
    var explicit = root.getAttribute("data-theme");
    if (explicit) return explicit === "dark";
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
  }

  if (themeBtn) {
    themeBtn.addEventListener("click", function () {
      var next = isDark() ? "light" : "dark";
      root.setAttribute("data-theme", next);
      try { localStorage.setItem("voxclick-theme", next); } catch (e) {}
    });
  }

  /* ── Mobile nav ── */
  if (burger && nav) {
    burger.addEventListener("click", function () {
      var open = nav.classList.toggle("is-open");
      burger.setAttribute("aria-expanded", open ? "true" : "false");
    });
    nav.addEventListener("click", function (e) {
      if (e.target.closest("a") && nav.classList.contains("is-open")) {
        nav.classList.remove("is-open");
        burger.setAttribute("aria-expanded", "false");
      }
    });
    document.addEventListener("keydown", function (e) {
      if (e.key === "Escape" && nav.classList.contains("is-open")) {
        nav.classList.remove("is-open");
        burger.setAttribute("aria-expanded", "false");
      }
    });
  }

  /* ── Sticky nav border ── */
  if (nav) {
    var onScroll = function () {
      nav.classList.toggle("is-stuck", window.scrollY > 8);
    };
    onScroll();
    window.addEventListener("scroll", onScroll, { passive: true });
  }

  /* ── Copy buttons ── */
  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text);
    }
    return new Promise(function (resolve, reject) {
      var ta = document.createElement("textarea");
      ta.value = text;
      ta.setAttribute("readonly", "");
      ta.style.position = "fixed";
      ta.style.top = "-1000px";
      document.body.appendChild(ta);
      ta.select();
      try {
        document.execCommand("copy");
        resolve();
      } catch (err) {
        reject(err);
      } finally {
        document.body.removeChild(ta);
      }
    });
  }

  document.querySelectorAll(".copy-btn").forEach(function (btn) {
    var label = btn.querySelector("span");
    var original = label ? label.textContent : "";
    var timer = null;

    btn.addEventListener("click", function () {
      var sel = btn.getAttribute("data-copy");
      var src = sel ? document.querySelector(sel) : null;
      if (!src) return;
      var text = src.innerText.replace(/\s+$/g, "");
      copyText(text).then(function () {
        btn.classList.add("is-done");
        if (label) label.textContent = "Copied";
        clearTimeout(timer);
        timer = setTimeout(function () {
          btn.classList.remove("is-done");
          if (label) label.textContent = original;
        }, 1800);
      }).catch(function () {
        if (label) label.textContent = "Press Ctrl+C";
        clearTimeout(timer);
        timer = setTimeout(function () {
          btn.classList.remove("is-done");
          if (label) label.textContent = original;
        }, 1800);
      });
    });
  });
})();
