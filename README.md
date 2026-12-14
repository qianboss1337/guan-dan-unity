# 一起来掼蛋 Unity 方向原型

最小工程，只验证方向，不含游戏逻辑。

- 横屏双向自由翻：`AutoRotation` + 只开左右横屏、关竖屏（脚本与 PlayerSettings 双写）
- 牌桌图全屏（皇家深蓝 TableBgOval1）+ 方向/分辨率/安全区读数
- Unity 6000.3.30f1，Bundle ID `com.qianboss1337.yiqilaiguandan.unity`（与正式版/Godot 版并存）
- CI：`.github/workflows/build-ios-buildalon.yml`，Buildalon 在 macos-26 在线激活 Personal、导出 Xcode 工程并无签名打 IPA（GameCI 版 workflow 保留对照）

## CI 激活前提（仓库 Secrets，只需 2 个）

在仓库 Settings → Secrets and variables → Actions → New repository secret 添加：

- `UNITY_EMAIL`：Unity 账号邮箱
- `UNITY_PASSWORD`：Unity 账号密码（建议纯字母数字）

不需要 `.ulf` 许可文件、不需要装 Hub。填好后到 Actions 页手动运行
`build-ios-prototype-buildalon`。

## 真机验收

1. 竖屏启动，自动左转，灵动岛在左，只翻一次
2. 翻到右横屏一次到位，再翻回左一次到位
3. 不双翻、不卡边、牌桌图不拉伸
