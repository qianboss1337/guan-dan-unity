import hashlib, json, os, shutil, sys, time, urllib.request

# Hotfix v24 server self-pull: three-platform DLLs + manifests only.
BASE = "/home/Python/services/Qian"
DATA = os.path.join(BASE, "data")
HOTFIX = os.path.join(DATA, "packages", "hotfix")
RAW = "https://raw.githubusercontent.com/qianboss1337/guan-dan-unity/main/hotfix-v24/"
MIRROR = "https://gh-proxy.com/" + RAW
DLL_SHA = {
    "HotUpdate.dll.bytes": "092ef5dd0865ae57f50699b6aceae87441743b8d1ca7c2efe8ee526bee2c89ca",
    "HotUpdate-android.dll.bytes": "ebdb67fa4e6bb1b155d129b885353f3b506aa536f69a12be9d501b0de43086dc",
    "HotUpdate-webgl.dll.bytes": "6dc86af56714689e3fdb1e04e844307b3788ce6769851ff21e1f595d0c335036",
}
MANIFESTS = ["manifest.json", "manifest-android.json", "manifest-webgl.json"]

def sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for c in iter(lambda: f.read(1024 * 1024), b""):
            h.update(c)
    return h.hexdigest()

def dl(name, dst):
    tmp = dst + ".tmp-pull"
    last = None
    for base in (MIRROR, RAW):
        for attempt in range(3):
            try:
                req = urllib.request.Request(base + name, headers={"User-Agent": "qian-pull"})
                with urllib.request.urlopen(req, timeout=300) as r, open(tmp, "wb") as f:
                    shutil.copyfileobj(r, f, 1024 * 1024)
                os.replace(tmp, dst)
                return
            except Exception as e:
                last = e
                print("retry", name, base[:40], e, flush=True)
                time.sleep(3)
    raise last

def main():
    stamp = time.strftime("%Y%m%d-%H%M%S")
    backup = os.path.join(DATA, "backup-hotfix-v24-" + stamp)
    os.makedirs(backup, exist_ok=True)
    for m in MANIFESTS + list(DLL_SHA):
        p = os.path.join(HOTFIX, m)
        if os.path.isfile(p):
            shutil.copy2(p, backup)
    os.makedirs(HOTFIX, exist_ok=True)
    # payloads first, verify hash, manifests last
    for name, expect in DLL_SHA.items():
        dst = os.path.join(HOTFIX, name)
        dl(name, dst)
        assert sha(dst) == expect, name + " sha mismatch"
        print("dll ok", name, flush=True)
    staged = []
    for m in MANIFESTS:
        dst = os.path.join(HOTFIX, m + ".tmp-pull")
        dl(m, dst)
        d = json.load(open(dst))
        assert d["version"] == 24 and d["appVersion"] == "V1.9.1", m
        assert d["files"][0]["sha256"] == DLL_SHA[d["files"][0]["file"]], m
        staged.append((dst, os.path.join(HOTFIX, m)))
    for src, dst in staged:
        os.replace(src, dst)
    print("V24_PULL_OK hotfix v24 switched", flush=True)

if __name__ == "__main__":
    main()
