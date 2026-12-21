// 网页版热更落盘同步：persistentDataPath 在浏览器里
// 是 IndexedDB 挂载（IDBFS），C# File 写完只在内存
// 文件系统里，必须 FS.syncfs(false) 才真正落盘，
// 不同步就关页面下载的热更 DLL/清单会丢。模板已开
// autoSyncPersistentDataPath 做兜底，这里显式同步
// 拿确认：C# 侧（Boot NativeBridge 经 AotNative）
// 调用后等 SendMessage 回调才报「重启生效」。
mergeInto(LibraryManager.library, {
  YiQiLaiGuanDanSyncPersistentData: function () {
    function done(ok) {
      try {
        SendMessage('GuandanMain', 'WebSyncPersistentDone',
          ok ? '1' : '0');
      } catch (e) {}
    }
    try {
      var fs = null;
      if (typeof FS !== 'undefined') fs = FS;
      if (!fs && window.unityInstance
          && window.unityInstance.Module)
        fs = window.unityInstance.Module.FS;
      if (!fs || !fs.syncfs) { done(false); return 0; }
      fs.syncfs(false, function (err) { done(!err); });
      return 1;
    } catch (e) {
      done(false);
      return 0;
    }
  }
});
