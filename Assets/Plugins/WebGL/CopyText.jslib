mergeInto(LibraryManager.library, {
  YiQiLaiGuanDanCopyText: function (ptr) {
    var text = UTF8ToString(ptr);
    function fallback() {
      var ta = document.createElement('textarea');
      ta.value = text;
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.focus(); ta.select();
      try { document.execCommand('copy'); } catch (e) {}
      document.body.removeChild(ta);
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).catch(fallback);
    } else { fallback(); }
  },
  YiQiLaiGuanDanReadClipboard: function () {
    // 读剪贴板（粘贴邀请）：只在用户点按钮时调用。浏览器
    // 权限/焦点不满足会拒绝（Safari 常拒），走 Error 回调
    // 让游戏提示手动输房间号，不静默失败。
    function fail() {
      try { SendMessage('GuandanMain', 'WebClipboardError', ''); }
      catch (e) {}
    }
    if (!navigator.clipboard || !navigator.clipboard.readText) {
      fail(); return;
    }
    navigator.clipboard.readText().then(function (t) {
      try { SendMessage('GuandanMain', 'WebClipboardText', t || ''); }
      catch (e) { fail(); }
    }).catch(fail);
  },
  YiQiLaiGuanDanIsHidden: function () {
    return document.hidden ? 1 : 0;
  },
  YiQiLaiGuanDanResumeAudio: function () {
    // iOS Safari 切后台把 AudioContext 置 interrupted（非
    // suspended），回前台必须 resume；且常要在用户手势内才
    // 成功。所以：立即 resume 一次 + 挂全套回前台/手势监听，
    // 每次触发都重试（含延迟重试，等系统把页面完全放回前台）。
    function getCtx() {
      try {
        if (typeof WEBAudio !== 'undefined' && WEBAudio.audioContext)
          return WEBAudio.audioContext;
      } catch (e) {}
      try {
        var m = window.unityInstance && window.unityInstance.Module;
        if (m && m.WEBAudio && m.WEBAudio.audioContext)
          return m.WEBAudio.audioContext;
      } catch (e) {}
      return null;
    }
    function resume() {
      try {
        var c = getCtx();
        if (c && c.state !== 'running') {
          var p = c.resume();
          if (p && p.catch) p.catch(function () {});
        }
      } catch (e) {}
    }
    try {
      resume();
      if (!window.__guandanAudioResumeHook) {
        window.__guandanAudioResumeHook = true;
        var resumeLater = function () {
          resume();
          setTimeout(resume, 300);
          setTimeout(resume, 1000);
          setTimeout(resume, 2500);
        };
        document.addEventListener('visibilitychange', function () {
          if (!document.hidden) resumeLater();
        });
        // pageshow：iOS Safari 从后台/bfcache 回来常只发这个，
        // 不发 visibilitychange；focus 同理补上。
        window.addEventListener('pageshow', resumeLater);
        window.addEventListener('focus', resumeLater);
        // 手势内 resume 成功率最高：任意触摸/点击都重试。
        document.addEventListener('touchstart', resume, true);
        document.addEventListener('touchend', resume, true);
        document.addEventListener('pointerdown', resume, true);
        document.addEventListener('click', resume, true);
      }
    } catch (e) {}
  }
});
