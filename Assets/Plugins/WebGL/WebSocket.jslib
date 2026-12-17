// 网页版在线联机 WebSocket 桥：浏览器原生 WebSocket，
// 事件回调到 GuandanMain 上的 GuandanLan 方法。
// 连接代次：每次 Connect 递增 gen 并返回给 C#；回调带 gen，
// 旧 socket 的 onopen/onmessage/onclose/onerror 在 JS 侧先
// 按 socket 身份+代次丢弃，C# 侧再校验一遍，不串扰新连接。
mergeInto(LibraryManager.library, {
    YiQiLaiGuanDanWsConnect: function (urlPtr) {
        var url = UTF8ToString(urlPtr);
        var gen = (window.__gdwWsGen || 0) + 1;
        window.__gdwWsGen = gen;
        try {
            if (window.__gdwWs) {
                var old = window.__gdwWs;
                window.__gdwWs = null;
                old.onopen = null;
                old.onmessage = null;
                old.onclose = null;
                old.onerror = null;
                try { old.close(); } catch (e) {}
            }
            var ws = new WebSocket(url);
            window.__gdwWs = ws;
            var isCurrent = function () {
                return window.__gdwWs === ws
                    && window.__gdwWsGen === gen;
            };
            ws.onopen = function () {
                if (isCurrent())
                    SendMessage('GuandanMain', 'WebRelayOpen',
                        String(gen));
            };
            ws.onmessage = function (ev) {
                if (isCurrent())
                    SendMessage('GuandanMain', 'WebRelayMessage',
                        gen + '|' + String(ev.data));
            };
            ws.onclose = function () {
                if (isCurrent())
                    SendMessage('GuandanMain', 'WebRelayClose',
                        String(gen));
            };
            ws.onerror = function () {
                if (isCurrent())
                    SendMessage('GuandanMain', 'WebRelayClose',
                        String(gen));
            };
        } catch (e) {
            SendMessage('GuandanMain', 'WebRelayClose', String(gen));
        }
        // 切回前台通知 C# 立刻重连（后台 WS 被浏览器挂起/断开，
        // Unity 循环停摆，回前台不等心跳判死）
        if (!window.__gdwVisibleHook) {
            window.__gdwVisibleHook = true;
            var visible = function () {
                if (!document.hidden)
                    SendMessage('GuandanMain', 'WebPageVisible', '');
            };
            document.addEventListener('visibilitychange', visible);
            window.addEventListener('pageshow', visible);
            window.addEventListener('focus', visible);
        }
        return gen;
    },
    YiQiLaiGuanDanWsSend: function (textPtr) {
        var text = UTF8ToString(textPtr);
        var ws = window.__gdwWs;
        if (ws && ws.readyState === 1) ws.send(text);
    },
    YiQiLaiGuanDanWsClose: function () {
        var ws = window.__gdwWs;
        window.__gdwWs = null;
        // 递增代次作废旧 socket 全部回调
        window.__gdwWsGen = (window.__gdwWsGen || 0) + 1;
        if (ws) {
            ws.onopen = null;
            ws.onmessage = null;
            ws.onclose = null;
            ws.onerror = null;
            try { ws.close(); } catch (e) {}
        }
    }
});
