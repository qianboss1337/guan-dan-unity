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
  }
});

mergeInto(LibraryManager.library, {
  YiQiLaiGuanDanResumeAudio: function () {
    try {
      var ctx = (typeof WEBAudio !== 'undefined' && WEBAudio.audioContext)
        || (window.unityInstance && window.unityInstance.Module
            && window.unityInstance.Module.WEBAudio
            && window.unityInstance.Module.WEBAudio.audioContext);
      if (ctx && ctx.state === 'suspended') ctx.resume();
      if (!window.__guandanAudioResumeHook) {
        window.__guandanAudioResumeHook = true;
        var resume = function () {
          try {
            var c = (typeof WEBAudio !== 'undefined'
                && WEBAudio.audioContext);
            if (c && c.state === 'suspended') c.resume();
          } catch (e) {}
        };
        document.addEventListener('visibilitychange', resume);
        document.addEventListener('click', resume);
        document.addEventListener('touchend', resume);
      }
    } catch (e) {}
  }
});
