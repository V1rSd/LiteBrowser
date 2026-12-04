(() => {
  'use strict';
  try {
    if (window.__lbfp) return;
    Object.defineProperty(window, '__lbfp', { value: 1, enumerable: false });
  } catch (e) { return; }

  const seed = (__SEED__) >>> 0;

  // --- маскировка подменённых функций под «родные» ---
  const origToString = Function.prototype.toString;
  const nativeStr = new WeakMap();
  const patchedToString = function toString() {
    return nativeStr.has(this) ? nativeStr.get(this) : origToString.call(this);
  };
  nativeStr.set(patchedToString, origToString.call(origToString));
  try { Function.prototype.toString = patchedToString; } catch (e) {}
  const mask = (fake, orig) => { try { nativeStr.set(fake, origToString.call(orig)); } catch (e) {} return fake; };

  // детерминированный «шум»: одни и те же данные дают один и тот же результат на странице,
  // но у каждой сессии браузера отпечаток свой
  const H = (n) => {
    n = (n ^ seed) >>> 0;
    n = Math.imul(n ^ (n >>> 16), 0x45d9f3b) >>> 0;
    n = Math.imul(n ^ (n >>> 16), 0x45d9f3b) >>> 0;
    return (n ^ (n >>> 16)) >>> 0;
  };

  const noisify = (d) => {
    for (let i = 0; i < d.length; i += 4) {
      const h = H(i >> 2);
      if ((h & 7) === 0) d[i + ((h >>> 3) % 3)] ^= 1;   // меняем младший бит у части пикселей — глазом не видно
    }
  };

  // --- Canvas ---
  try {
    const ctxProto = CanvasRenderingContext2D.prototype;
    const origGet = ctxProto.getImageData;
    const getImageData = function getImageData(...a) {
      const r = origGet.apply(this, a);
      try { noisify(r.data); } catch (e) {}
      return r;
    };
    ctxProto.getImageData = mask(getImageData, origGet);

    const wrapExport = (name) => {
      const orig = HTMLCanvasElement.prototype[name];
      if (typeof orig !== 'function') return;
      const f = function (...a) {
        try {
          const w = this.width, h = this.height;
          if (w > 0 && h > 0 && w * h <= 16000000) {
            const c = document.createElement('canvas');
            c.width = w; c.height = h;
            const x = c.getContext('2d');
            x.drawImage(this, 0, 0);
            const img = origGet.call(x, 0, 0, w, h);
            noisify(img.data);
            x.putImageData(img, 0, 0);
            return orig.apply(c, a);
          }
        } catch (e) {}
        return orig.apply(this, a);
      };
      HTMLCanvasElement.prototype[name] = mask(f, orig);
    };
    wrapExport('toDataURL');
    wrapExport('toBlob');
  } catch (e) {}

  // --- WebGL ---
  try {
    const VENDOR = 'Google Inc. (Intel)';
    const RENDERER = 'ANGLE (Intel, Intel(R) UHD Graphics Direct3D11 vs_5_0 ps_5_0, D3D11)';
    for (const name of ['WebGLRenderingContext', 'WebGL2RenderingContext']) {
      const C = window[name];
      if (!C) continue;
      const p = C.prototype;
      const origParam = p.getParameter;
      p.getParameter = mask(function getParameter(k) {
        if (k === 37445) return VENDOR;      // UNMASKED_VENDOR_WEBGL
        if (k === 37446) return RENDERER;    // UNMASKED_RENDERER_WEBGL
        return origParam.apply(this, arguments);
      }, origParam);
      const origRead = p.readPixels;
      p.readPixels = mask(function readPixels() {
        const r = origRead.apply(this, arguments);
        try {
          const buf = arguments[6];
          if (buf && buf.length && (buf instanceof Uint8Array || buf instanceof Uint8ClampedArray)) noisify(buf);
        } catch (e) {}
        return r;
      }, origRead);
    }
  } catch (e) {}

  // --- Audio ---
  try {
    if (window.AudioBuffer) {
      const origCh = AudioBuffer.prototype.getChannelData;
      const done = new WeakMap();
      AudioBuffer.prototype.getChannelData = mask(function getChannelData(ch) {
        const d = origCh.apply(this, arguments);
        let s = done.get(this);
        if (!s) { s = new Set(); done.set(this, s); }
        if (!s.has(ch)) {
          s.add(ch);
          for (let i = 0; i < d.length; i += 97) d[i] += (H(i) / 4294967296 - 0.5) * 1e-7;
        }
        return d;
      }, origCh);
    }
    if (window.AnalyserNode) {
      const origF = AnalyserNode.prototype.getFloatFrequencyData;
      AnalyserNode.prototype.getFloatFrequencyData = mask(function getFloatFrequencyData(arr) {
        origF.apply(this, arguments);
        try { for (let i = 0; i < arr.length; i++) arr[i] += (H(i) / 4294967296 - 0.5) * 0.2; } catch (e) {}
      }, origF);
    }
  } catch (e) {}

  // --- Параметры устройства ---
  try {
    const def = (obj, prop, val) => {
      const d = Object.getOwnPropertyDescriptor(obj, prop);
      const getter = mask(function () { return val; }, d && d.get ? d.get : function () {});
      Object.defineProperty(obj, prop, { get: getter, set: undefined, enumerable: true, configurable: true });
    };
    def(Navigator.prototype, 'hardwareConcurrency', 4);
    def(Navigator.prototype, 'deviceMemory', 8);
  } catch (e) {}
})();
