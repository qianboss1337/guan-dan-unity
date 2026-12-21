import hashlib, json, os, re, shutil, subprocess, sys, time, urllib.request

# V1.9.1 server self-pull: hotfix v23 three-platform + APK register + /play sync.
# Run on server as root after GitHub Release V1.9.1 exists.
BASE = "/home/Python/services/Qian"
DATA = os.path.join(BASE, "data")
HOTFIX = os.path.join(DATA, "packages", "hotfix")
PKG = os.path.join(DATA, "packages", "V1.9.1")
RAW = "https://raw.githubusercontent.com/qianboss1337/guan-dan-unity/main/hotfix-v23/"
REL = "https://github.com/qianboss1337/guan-dan-unity/releases/download/V1.9.1/"
PAGES = "https://qianboss1337.github.io/guan-dan-unity/"
APK_NAME = "YiQiLaiGuanDan-V1.9.1.apk"
APK_SHA = "79b272a443241f8be05c34508d13feab55cf38003e4e998c03324397b6980d6a"
APK_SIZE = 63937264
DLL_SHA = {
    "HotUpdate.dll.bytes": "6d1f8fba0294e2d76e82ad268067d5a4f6c837281ff76dee23b49da4a185a588",
    "HotUpdate-android.dll.bytes": "72fadc971a5fe04caaa211c357b3145c4addcfa53a57259b5d37a5f9162fa7a6",
    "HotUpdate-webgl.dll.bytes": "654cd0b6aea096419d6c44122c6dd01598fdc3559c60e0af86541f81f0ff4450",
}
MANIFESTS = ["manifest.json", "manifest-android.json", "manifest-webgl.json"]
PLAY_CANDIDATES = ["/var/www/guandan-play", os.path.join(BASE, "play")]

def sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for c in iter(lambda: f.read(1024 * 1024), b""):
            h.update(c)
    return h.hexdigest()

def dl(url, dst):
    tmp = dst + ".tmp-pull"
    req = urllib.request.Request(url, headers={"User-Agent": "qian-pull"})
    with urllib.request.urlopen(req, timeout=300) as r, open(tmp, "wb") as f:
        shutil.copyfileobj(r, f, 1024 * 1024)
    os.replace(tmp, dst)

def main():
    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(DATA, "backup-v191-pull-" + stamp)
    os.makedirs(backup, exist_ok=True)
    for p in [os.path.join(DATA, "versions.json"), os.path.join(DATA, "version.json")]:
        if os.path.isfile(p):
            shutil.copy2(p, backup)
    for m in MANIFESTS:
        p = os.path.join(HOTFIX, m)
        if os.path.isfile(p):
            shutil.copy2(p, backup)

    # 1) hotfix payloads first, verify, manifests last
    os.makedirs(HOTFIX, exist_ok=True)
    for name, expect in DLL_SHA.items():
        dst = os.path.join(HOTFIX, name)
        dl(RAW + name, dst)
        assert sha(dst) == expect, name + " sha mismatch"
    staged = []
    for m in MANIFESTS:
        dst = os.path.join(HOTFIX, m + ".tmp-pull")
        dl(RAW + m, dst)
        d = json.load(open(dst))
        assert d["version"] == 23 and d["appVersion"] == "V1.9.1", m
        staged.append((dst, os.path.join(HOTFIX, m)))
    for src, dst in staged:
        os.replace(src, dst)
    print("hotfix v23 switched")

    # 2) APK from Release, register
    os.makedirs(PKG, exist_ok=True)
    apk = os.path.join(PKG, APK_NAME)
    if not (os.path.isfile(apk) and os.path.getsize(apk) == APK_SIZE and sha(apk) == APK_SHA):
        dl(REL + APK_NAME, apk)
    assert os.path.getsize(apk) == APK_SIZE and sha(apk) == APK_SHA, "apk mismatch"
    vf = os.path.join(DATA, "versions.json")
    versions = json.load(open(vf))
    entry = dict(versions.get("V1.9.1", {}))
    entry["apk"] = APK_NAME
    entry["apk_sha256"] = APK_SHA
    entry.setdefault("notes", "• 修复已知问题和多项性能改进")
    versions["V1.9.1"] = entry
    tmp = vf + ".tmp-pull"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(versions, f, ensure_ascii=False, indent=2)
    os.replace(tmp, vf)
    print("apk registered")

    # 3) /play sync: Build files from Pages, bump BUILD_VER in server shell
    play = next((p for p in PLAY_CANDIDATES if os.path.isdir(p)), None)
    if play:
        build = os.path.join(play, "Build")
        os.makedirs(build, exist_ok=True)
        for name in ["WebGL.data.unityweb", "WebGL.framework.js.unityweb",
                     "WebGL.wasm.unityweb", "WebGL.loader.js"]:
            dl(PAGES + "Build/" + name, os.path.join(build, name))
            print("play", name, os.path.getsize(os.path.join(build, name)))
        sa = os.path.join(play, "StreamingAssets")
        for root, _dirs, files in os.walk(sa):
            for fn in files:
                rel = os.path.relpath(os.path.join(root, fn), play)
                try:
                    dl(PAGES + rel.replace(os.sep, "/"), os.path.join(root, fn))
                except Exception as e:
                    print("play skip", rel, e)
        idx = os.path.join(play, "index.html")
        if os.path.isfile(idx):
            s = open(idx, encoding="utf-8", errors="ignore").read()
            s2 = re.sub(r"BUILD_VER\s*=\s*'[^']*'", "BUILD_VER = '20261221v191'", s, count=1)
            if s2 != s:
                open(idx, "w", encoding="utf-8").write(s2)
        print("play synced", play)
    else:
        print("play dir not found, skipped")

    subprocess.run(["systemctl", "restart", "qian-server"], check=True, timeout=60)
    for _ in range(30):
        try:
            with urllib.request.urlopen("http://127.0.0.1:8989/api/version?platform=android", timeout=5) as r:
                body = r.read().decode()
            if "V1.9.1" in body and APK_SHA in body:
                print("selfcheck ok", body[:300])
                break
        except Exception:
            pass
        time.sleep(1)
    else:
        print("selfcheck FAILED, backup at", backup)
        sys.exit(1)
    print("V191_PULL_OK backup=" + backup)

if __name__ == "__main__":
    main()
