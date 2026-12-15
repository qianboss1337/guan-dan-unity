// 网页版打开外链：Application.OpenURL 在 WebGL 里走 window.open，
// Unity 点击事件不在浏览器手势调用栈内，Safari 等会按弹窗拦截，
// 点了没反应。这里先试新标签，被拦截（返回 null）就同页跳转，
// 同页导航不受弹窗拦截，保证下载 App 等按钮一定能打开。
mergeInto(LibraryManager.library, {
    YiQiLaiGuanDanOpenUrl: function (urlPtr) {
        var url = UTF8ToString(urlPtr);
        var win = window.open(url, '_blank');
        if (!win) {
            window.location.href = url;
        }
    }
});
