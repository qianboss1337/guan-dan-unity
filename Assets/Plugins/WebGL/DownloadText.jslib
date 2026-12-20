// 网页版导出运行日志 txt：Blob + a[download] 触发浏览器
// 下载（与复制日志 CopyText.jslib 同套路）。大日志走
// UTF8ToString 一次性传，几 MB 文本浏览器扛得住。
mergeInto(LibraryManager.library, {
  YiQiLaiGuanDanDownloadText: function (namePtr, textPtr) {
    var name = UTF8ToString(namePtr);
    var text = UTF8ToString(textPtr);
    try {
      // 带 BOM，Windows 记事本打开中文不乱码
      var blob = new Blob(['\ufeff' + text],
        { type: 'text/plain;charset=utf-8' });
      var url = URL.createObjectURL(blob);
      var a = document.createElement('a');
      a.href = url;
      a.download = name;
      a.style.display = 'none';
      document.body.appendChild(a);
      a.click();
      document.body.removeChild(a);
      setTimeout(function () { URL.revokeObjectURL(url); },
        4000);
    } catch (e) {}
  }
});
