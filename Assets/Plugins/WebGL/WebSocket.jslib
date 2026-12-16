// 网页版在线联机 WebSocket 桥：浏览器原生 WebSocket，
// 事件回调到 GuandanMain 上的 GuandanLan 方法。
mergeInto(LibraryManager.library, {
    YiQiLaiGuanDanWsConnect: function (urlPtr) {
        var url = UTF8ToString(urlPtr);
        try {
            if (window.__gdwWs) { try { window.__gdwWs.close(); } catch (e) {} }
            var ws = new WebSocket(url);
            window.__gdwWs = ws;
            ws.onopen = function () {
                SendMessage('GuandanMain', 'WebRelayOpen', '');
            };
            ws.onmessage = function (ev) {
                SendMessage('GuandanMain', 'WebRelayMessage',
                    String(ev.data));
            };
            ws.onclose = function () {
                SendMessage('GuandanMain', 'WebRelayClose', '');
            };
            ws.onerror = function () {
                SendMessage('GuandanMain', 'WebRelayClose', '');
            };
        } catch (e) {
            SendMessage('GuandanMain', 'WebRelayClose', '');
        }
    },
    YiQiLaiGuanDanWsSend: function (textPtr) {
        var text = UTF8ToString(textPtr);
        var ws = window.__gdwWs;
        if (ws && ws.readyState === 1) ws.send(text);
    },
    YiQiLaiGuanDanWsClose: function () {
        var ws = window.__gdwWs;
        window.__gdwWs = null;
        if (ws) { try { ws.close(); } catch (e) {} }
    }
});
