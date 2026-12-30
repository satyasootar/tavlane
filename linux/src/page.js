// What runs in every document of a prototype before its own scripts (webview.rs): errors, comment mode, pins,
// and the values of Adjust. The Windows app has the same script (PageScript in PrototypeWeb.cs), with another
// way to talk to the app: change them together.
(() => {
  "use strict";
  const handler = window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.tavlane;
  const bridge = handler && { postMessage: message => handler.postMessage(JSON.stringify(message)) };
  // A request is refused by the app one at a time; these are not requests, so they are taken away.
  for (const name of ["WebSocket", "WebTransport", "RTCPeerConnection", "webkitRTCPeerConnection"]) {
    try { Object.defineProperty(window, name, { value: undefined, writable: false, configurable: false }); } catch (error) {}
  }
  if (!bridge || window.top !== window) return;
  const post = message => { try { bridge.postMessage(message); } catch (error) {} };

  // Errors of this run, for the "1 error" marker and for the agent that cannot see the page:
  // a script's error, a promise nobody caught, and a file that did not load.
  let errors = 0;
  const report = text => { if (errors++ < 20) post({ kind: "error", message: String(text).slice(0, 500) }); };
  window.addEventListener("error", event => {
    if (event.message) report(event.message + (event.filename ? " (" + event.filename.split("/").pop() + ":" + event.lineno + ")" : ""));
    else if (event.target && event.target !== window) report("Could not load " + (event.target.src || event.target.href || event.target.localName));
  }, true);
  window.addEventListener("unhandledrejection", event =>
    report("Unhandled promise rejection: " + (event.reason && event.reason.message || event.reason)));

  // What the page's own policy stopped: an address outside its files.
  window.addEventListener("securitypolicyviolation", event => post({ kind: "refused", message: String(event.blockedURI).slice(0, 500) }));

  // The app's own layer over the page: the pins of the comments, and a line a screen reader
  // hears. Its parts are in a closed shadow root and styled one by one, so the page's styles
  // don't reach them and a page that forbids inline styles still shows them.
  let layer = null, live = null, pins = [], look = {}, gone = null, timer = 0;
  const overlay = () => {
    if (layer) return;
    layer = document.createElement("tavlane-pins");
    Object.assign(layer.style, { all: "initial", position: "fixed", inset: "0", overflow: "hidden", pointerEvents: "none", zIndex: "2147483647" });
    live = document.createElement("div");
    live.setAttribute("aria-live", "polite");
    Object.assign(live.style, { position: "absolute", width: "1px", height: "1px", overflow: "hidden", clipPath: "inset(50%)" });
    layer.attachShadow({ mode: "closed" }).append(live);
    layer.parts = live.parentNode;
    document.documentElement.append(layer);
  };
  // A pin's corner is on the point of the element that was clicked, wherever that is now.
  const place = () => {
    const missing = [];
    for (const pin of pins) {
      let element = null;
      try { element = document.querySelector(pin.selector); } catch (error) {}
      if (!element) missing.push(pin.number);
      const box = element && element.getBoundingClientRect();
      const seen = box && (box.width || box.height);
      pin.mark.style.display = seen ? "block" : "none";
      if (seen) pin.mark.style.transform = "translate(" + (box.left + Math.min(pin.dx, box.width)) + "px," + (box.top + Math.min(pin.dy, box.height)) + "px)";
    }
    const says = missing.join();
    if (pins.length && says !== gone) { gone = says; post({ kind: "gone", numbers: missing }); }
  };
  let placing = 0;
  const placeSoon = () => { if (pins.length && !placing) placing = requestAnimationFrame(() => { placing = 0; place(); }); };
  window.addEventListener("scroll", placeSoon, true);
  window.addEventListener("resize", placeSoon);
  const size = (pin, large) => { pin.size.style.transform = "scale(" + (large ? 1.2 : 1) / look.scale + ")"; };
  const showPins = message => {
    if (pins.length || message.pins.length) overlay();
    const before = new Set(pins.map(pin => pin.key));
    for (const pin of pins) pin.mark.remove();
    look = { tint: String(message.tint), ink: String(message.ink), scale: Number(message.scale) || 1, motion: message.motion === true };
    pins = message.pins.map(item => {
      let at = {};
      try { at = JSON.parse(item.place) || {}; } catch (error) {}
      const [mark, scaled, face] = [0, 0, 0].map(() => document.createElement("div"));
      const pin = { number: item.number, key: item.number + item.selector, selector: item.selector, dx: Number(at.dx) || 0, dy: Number(at.dy) || 24, mark, size: scaled };
      Object.assign(mark.style, { position: "absolute", left: "0", top: "0", width: "0", height: "0" });
      Object.assign(scaled.style, { position: "absolute", left: "0", bottom: "0", transformOrigin: "0 100%", transition: look.motion ? "transform .12s" : "none" });
      Object.assign(face.style, {
        boxSizing: "border-box", width: "24px", height: "24px", borderRadius: "12px 12px 12px 3px", background: look.tint, color: look.ink,
        font: "700 12px/24px sans-serif", textAlign: "center", boxShadow: "0 2px 8px rgba(0,0,0,.25)",
        cursor: "default", userSelect: "none", pointerEvents: commenting ? "none" : "auto",
      });
      face.textContent = String(item.number);
      face.addEventListener("pointerenter", () => { size(pin, true); post({ kind: "hover", number: item.number }); });
      face.addEventListener("pointerleave", () => { size(pin, false); post({ kind: "hover", number: 0 }); });
      pin.face = face;
      scaled.append(face);
      mark.append(scaled);
      size(pin, false);
      layer.parts.append(mark);
      // A new pin drops into place.
      if (item.drop === true && look.motion && !before.has(pin.key)) {
        face.animate([{ opacity: 0, transform: "translateY(-8px) scale(.6)" }, { opacity: 1, transform: "none" }], { duration: 200, easing: "cubic-bezier(.16,1,.3,1)" });
      }
      return pin;
    });
    gone = null;
    place();
    // Elements move without a scroll too (another screen, a font, a tweak).
    clearInterval(timer);
    if (pins.length) timer = setInterval(place, 250);
  };

  // Comment mode: a click marks the element under it and tells the app, and presses nothing.
  let commenting = false, marked = null, outline = "";
  const unmark = () => { if (marked) { marked.style.outline = outline; marked = null; } };
  const mark = element => {
    unmark();
    if (!(element instanceof Element) || !element.style || element === layer) return;
    marked = element;
    outline = element.style.outline;
    element.style.outline = 2 / (look.scale || 1) + "px solid " + (look.tint || "#2563eb");
  };
  const selectorOf = element => {
    const parts = [];
    for (let at = element; at && at.nodeType === 1 && at !== document.documentElement; at = at.parentElement) {
      if (at.id) { parts.unshift("#" + CSS.escape(at.id)); break; }
      let index = 1;
      for (let before = at.previousElementSibling; before; before = before.previousElementSibling) if (before.localName === at.localName) index++;
      parts.unshift(at.localName + ":nth-of-type(" + index + ")");
    }
    return parts.join(" > ").slice(0, 500) || "html";
  };
  const textOf = element => String(element.innerText || element.getAttribute("aria-label") || element.getAttribute("alt") || element.value || "")
    .trim().replace(/\s+/g, " ").slice(0, 200);
  const pick = (element, x, y) => {
    if (element === layer) return;
    mark(element);
    const box = element.getBoundingClientRect();
    post({
      kind: "picked", selector: selectorOf(element), text: textOf(element),
      place: {
        x: Math.round(box.left + window.scrollX), y: Math.round(box.top + window.scrollY), width: Math.round(box.width), height: Math.round(box.height),
        dx: Math.max(0, Math.round(x === undefined ? 0 : x - box.left)), dy: Math.max(1, Math.round(y === undefined ? Math.min(24, box.height) : y - box.top)),
      },
    });
  };
  // What Tab goes through in comment mode: everything seen that says something, not only controls.
  const step = back => {
    const all = [...document.body.querySelectorAll("*")].filter(element => {
      const box = element.getBoundingClientRect();
      return box.width && box.height && (/^(a|button|input|select|textarea|img|svg|video|canvas)$/.test(element.localName)
        || [...element.childNodes].some(node => node.nodeType === 3 && node.data.trim()));
    });
    if (all.length === 0) return;
    const at = all.indexOf(marked);
    const next = all[at < 0 ? (back ? all.length - 1 : 0) : (at + (back ? all.length - 1 : 1)) % all.length];
    next.scrollIntoView({ block: "nearest" });
    mark(next);
    overlay();
    live.textContent = textOf(next) || next.localName;
  };
  const stop = event => { if (commenting) { event.preventDefault(); event.stopImmediatePropagation(); } };
  for (const type of ["pointerdown", "pointerup", "mousedown", "mouseup", "dblclick", "auxclick", "contextmenu", "submit", "touchstart", "touchend"]) {
    window.addEventListener(type, stop, true);
  }
  window.addEventListener("mouseover", event => { if (commenting) mark(event.target); }, true);
  window.addEventListener("click", event => {
    if (!commenting) return;
    stop(event);
    if (event.target instanceof Element) pick(event.target, event.clientX, event.clientY);
  }, true);
  window.addEventListener("keydown", event => {
    // Esc that the page did not use itself gives the keyboard back to the app's toolbar.
    if (event.key === "Escape" && !event.defaultPrevented) post({ kind: "escape" });
    // With the keyboard: Tab to an element, then Return or Space places the pin.
    else if (commenting && event.key === "Tab") {
      stop(event);
      step(event.shiftKey);
    } else if (commenting && (event.key === "Enter" || event.key === " ") && marked) {
      stop(event);
      pick(marked);
    }
  }, true);
  // C, where nothing is typed and the page has no use for it: comment on something.
  window.addEventListener("keydown", event => {
    const at = event.target;
    if (event.key.toLowerCase() !== "c" || event.ctrlKey || event.altKey || event.metaKey || event.repeat) return;
    if (at instanceof Element && (at.isContentEditable || at.closest("input, textarea, select"))) return;
    setTimeout(() => { if (!event.defaultPrevented) post({ kind: "comment" }); });
  });

  // From the app: comment mode on or off, and "show me the element this comment is about".
  window.addEventListener("tavlane-app", event => {
    const message = event.detail;
    if (!message || typeof message !== "object") return;
    if (message.kind === "mode") {
      commenting = message.comment === true;
      document.documentElement.style.cursor = commenting ? "crosshair" : "";
      for (const pin of pins) pin.face.style.pointerEvents = commenting ? "none" : "auto";
      if (!commenting) unmark();
    } else if (message.kind === "pins" && Array.isArray(message.pins)) {
      showPins(message);
    } else if (message.kind === "hover") {
      for (const pin of pins) size(pin, pin.number === message.number);
    } else if (message.kind === "show" && typeof message.selector === "string") {
      let element = null;
      try { element = document.querySelector(message.selector); } catch (error) {}
      if (!element) return;
      element.scrollIntoView({ block: "center" });
      mark(element);
      if (!commenting) setTimeout(unmark, 1600);
    } else if (message.kind === "tweaks" && message.values && typeof message.values === "object") {
      // The knobs' values: CSS variables on the page's root, and nothing else.
      for (const [name, value] of Object.entries(message.values)) {
        if (name.startsWith("--") && typeof value === "string") document.documentElement.style.setProperty(name, value);
      }
      placeSoon();
    }
  });
})();
