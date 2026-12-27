mergeInto(LibraryManager.library, {
  // Unity WebGL 画布不走浏览器 IME，中文输入法组字进不来。
  // 点输入框时弹原生 HTML 输入框，组字/选词全走浏览器，
  // 确定后 SendMessage 回游戏。取消回 id + "\n\u0001"。
  YiQiLaiGuanDanShowHtmlInput: function (idPtr, titlePtr, valuePtr,
      maxLength, isPassword) {
    var id = UTF8ToString(idPtr);
    var title = UTF8ToString(titlePtr);
    var value = UTF8ToString(valuePtr);
    var old = document.getElementById('guandan-html-input');
    if (old) old.remove();
    var wrap = document.createElement('div');
    wrap.id = 'guandan-html-input';
    wrap.style.cssText = 'position:fixed;inset:0;z-index:99999;' +
      'background:rgba(0,0,0,0.55);display:flex;align-items:center;' +
      'justify-content:center;';
    var box = document.createElement('div');
    box.style.cssText = 'background:#12261f;border:1px solid #d4ad38;' +
      'border-radius:14px;padding:18px;width:min(86vw,360px);' +
      'box-shadow:0 12px 40px rgba(0,0,0,0.5);';
    var label = document.createElement('div');
    label.textContent = title || '输入';
    label.style.cssText = 'color:#f5e6b8;font-size:16px;' +
      'margin-bottom:12px;font-weight:700;';
    var input = document.createElement('input');
    input.type = isPassword ? 'password' : 'text';
    input.value = value || '';
    if (maxLength > 0) input.maxLength = maxLength;
    input.style.cssText = 'width:100%;box-sizing:border-box;' +
      'font-size:18px;padding:10px 12px;border-radius:10px;' +
      'border:1px solid #d4ad38;background:#0a1712;color:#fff8e6;' +
      'outline:none;';
    var row = document.createElement('div');
    row.style.cssText = 'display:flex;gap:10px;margin-top:14px;';
    function makeBtn(text, primary) {
      var b = document.createElement('button');
      b.textContent = text;
      b.style.cssText = 'flex:1;font-size:16px;padding:10px 0;' +
        'border-radius:10px;cursor:pointer;font-weight:700;' +
        (primary
          ? 'background:#d4ad38;color:#241c05;border:0;'
          : 'background:transparent;color:#f5e6b8;' +
            'border:1px solid #d4ad38;');
      return b;
    }
    var cancelBtn = makeBtn('取消', false);
    var okBtn = makeBtn('确定', true);
    row.appendChild(cancelBtn);
    row.appendChild(okBtn);
    box.appendChild(label);
    box.appendChild(input);
    box.appendChild(row);
    wrap.appendChild(box);
    document.body.appendChild(wrap);
    var done = false;
    function finish(ok) {
      if (done) return;
      done = true;
      var result = ok ? input.value : '\u0001';
      wrap.remove();
      try {
        SendMessage('GuandanMain', 'WebHtmlInputResult',
          id + '\n' + result);
      } catch (e) {}
    }
    okBtn.onclick = function () { finish(true); };
    cancelBtn.onclick = function () { finish(false); };
    wrap.addEventListener('pointerdown', function (e) {
      if (e.target === wrap) finish(false);
    });
    input.addEventListener('keydown', function (e) {
      e.stopPropagation();
      if (e.key === 'Enter' && !e.isComposing) finish(true);
      else if (e.key === 'Escape') finish(false);
    });
    input.addEventListener('keyup', function (e) {
      e.stopPropagation();
    });
    input.addEventListener('keypress', function (e) {
      e.stopPropagation();
    });
    setTimeout(function () {
      input.focus();
      input.select();
    }, 30);
  }
});
