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
  YiQiLaiGuanDanAudioRunning: function () {
    // 1=running，0=suspended/interrupted，-1=拿不到上下文。
    // C# 靠它决定能不能碰 AudioSource：未 running 时 Stop/Play
    // 会毒化 Unity 的 soundsPendingContextResume 待恢复队列，
    // 恢复时旧 stop 条目杀掉刚恢复的 BGM 且 C# 以为还在播。
    try {
      if (typeof WEBAudio !== 'undefined' && WEBAudio.audioContext)
        return WEBAudio.audioContext.state === 'running' ? 1 : 0;
    } catch (e) {}
    try {
      var m = window.unityInstance && window.unityInstance.Module;
      if (m && m.WEBAudio && m.WEBAudio.audioContext)
        return m.WEBAudio.audioContext.state === 'running' ? 1 : 0;
    } catch (e) {}
    return -1;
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
    function cleanPending() {
      // 防御旧版/竞态留下的毒化条目：同一通道若后面已有
      // 「播放」条目（clip 非空且无 stopDelay），前面的旧条目
      // （含被 Stop 标记的暂停条目）一律丢弃，否则恢复时
      // 旧 stop 会把刚恢复的声音杀掉。单条 stop 意图保留。
      try {
        if (typeof WEBAudio === 'undefined' ||
            !WEBAudio.soundsPendingContextResume) return;
        var q = WEBAudio.soundsPendingContextResume;
        var playChannels = [];
        for (var i = q.length - 1; i >= 0; i--) {
          var it = q[i];
          if (!it || !it.channel) continue;
          if (playChannels.indexOf(it.channel) >= 0) {
            q.splice(i, 1);
          } else if (it.clip && !(it.stopDelay >= 0)) {
            playChannels.push(it.channel);
          }
        }
      } catch (e) {}
    }
    function resume() {
      try {
        var c = getCtx();
        if (c && c.state !== 'running') {
          cleanPending();
          var p = c.resume();
          if (p && p.catch) p.catch(function () {});
          // iOS 解锁惯例：手势内播一帧静音缓冲，帮助上下文
          // 从 interrupted 真正转 running（仅未 running 时做）。
          try {
            var src = c.createBufferSource();
            src.buffer = c.createBuffer(1, 1, 22050);
            src.connect(c.destination);
            src.start(0);
          } catch (e) {}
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
