# 一起来掼蛋

Unity 版「一起来掼蛋」，当前版本 **V1.0**。

> 🎉 一起来掼蛋 V1.0 首发

更新日志只保留 V1.0 首发一条，版本号线从 V1.0 独立起算。

## 现状

- 引擎：Unity **6.3 LTS（6000.3.30f1）**，uGUI 界面
- 平台：iOS 16+，Bundle ID `com.qianboss1337.yiqilaiguandan.unity`
- 显示名「一起来掼蛋」，横屏左右自由翻转，启动灵动岛在左
- 启动顺序：Unity 启动动画 → 原启动动画（不可点按跳过）→ 首页
- IPA 约 38 MB，未签名，需自行签名侧载

## 玩法与功能

- 单机快速开始 / 完整对局：两副牌、逢人配、炸弹、同花顺、进贡还贡、升级打 A
- 局域网联机：同 WiFi 手动输 IP 建房加入，空座手动「+ AI」添加/移除，
  满座开始、真人可准备，固定完整对局，掉线托管与重连
- 发牌动画、滑动选牌、一键理牌、提示、花色一键同花顺、托管
- 424 条人物语音、BGM 与音效，静音开关下也能出声
- 原生轻触感震动（按钮轻触、炸弹更强），设置里可关
- 状态栏：时间、WiFi、真实电量百分比与充电状态、帧率
- 更新检测：查 Unity 版自己的 `version-unity.json`，发现新版弹窗跳发布页下载，
  设置里可手动检查；不做游戏内热更新

## 画面

- 首页 3 套主题背景（赌场牌桌 / 国风庭院 / 海边落日），每次冷启动随机一套
- 首页背景下雪特效，雪花在背景之上、标题与按钮之下
- 9 张漂浮牌全屏飘动、可拖动，陀螺仪倾斜跟着飘，
  金粒子拖尾在牌的后方，不盖牌面
- 8 套椭圆牌桌背景，设置里缩略图切换并记住
- 2 套按钮风格：国风金玉 / 现代电竞，设置里切换，首页与局内同步
- AI 头像男 4 女 4 共 8 个，每局随机抽取、名字语音跟性别
- 大小王使用原图，图标为金色「掼蛋」字、母鸡金蛋与红桃 A
- 开源许可页为 Unity 版声明（引擎与字体），更新日志图标正常显示

## 工程结构

- `Assets/Scripts/Engine.cs`：规则引擎
- `Assets/Scripts/Ai.cs`：AI 出牌
- `Assets/Scripts/Main.cs`：首页、牌桌、设置、规则等主界面
- `Assets/Scripts/Main.Extras.cs`：启动动画、漂浮牌、陀螺仪、下雪、
  状态栏、更新检测、更新日志与开源许可
- `Assets/Scripts/Main.Input.cs`：滑动选牌等输入
- `Assets/Scripts/Main.LanUi.cs`：局域网大厅与联机界面
- `Assets/Scripts/Lan.cs`：局域网 TCP + JSON 协议（房主权威）
- `Assets/Scripts/Sound.cs`：BGM、音效、语音队列、震动
- `Assets/Editor/BuildiOS.cs`：iOS 打包入口 `BuildiOS.Build()`
- `Assets/Editor/iOSPostProcess.cs`：Info.plist 后处理
  （本地网络权限文案、游戏模式、方向等）
- `Assets/Plugins/iOS/`：原生插件（音频会话、轻触感震动）
- `Assets/Resources/`：首页背景、牌桌、头像、大小王、BGM、语音数据、字体、图标

仓库里二进制素材以 `.b64` 文本存放，打包时由 workflow 解码还原。

## 打包

GitHub Actions 手动运行 `build-ios` workflow（macOS 运行器）：

1. 解码 `Assets/Resources/*.b64` 素材
2. 安装 Unity 6000.3.30f1 与 iOS 模块
3. 用仓库 Secrets `UNITY_EMAIL` / `UNITY_PASSWORD` 在线激活 Unity Personal
4. 导出 Xcode 工程，未签名打包为 `YiQiLaiGuanDan.ipa` 并上传工件

Secrets 只填在仓库设置里，不要写进代码或提交到仓库。

## 说明

- 本仓库为私有仓库，网页版与安卓版尚未迁移，后续再做
- 局域网双机联机、陀螺仪手感等仍以真机实测为准
