# 一起来掼蛋 Unity 版（工程骨架）

基于 `../prototype/` 方向原型建的正式工程骨架，素材照搬自 Godot 版
`~/workspace/godot-guandan-prototype/project/assets/`，未动正式版/Godot 版。

- Unity 6000.3.30f1，Packages 含 `com.unity.ugui 2.0.0` + `com.unity.modules.ui`
- Bundle ID `com.qianboss1337.yiqilaiguandan.unity`，iOS 16+，横屏双向自由翻
- 打包入口：`Assets/Editor/BuildiOS.cs` 的 `BuildiOS.Build()`，产物 `build/iOS`
- 素材在 `Assets/Resources/`（27 个）：首页背景 3（HomeBg1/2/4）、牌桌 8
  （TableBgOval1-8）、头像 9（avatar_male1-4 / avatar_female1-4 / avatar_self）、
  大小王 2（joker_big / joker_small）、
  BGM.mp3、VoiceData.json、font.ttf、emoji.ttf、icon_1024.png
- 场景 `Assets/Scenes/Main.unity` 暂挂原型的 OrientationPrototype 占位，
  游戏逻辑待后续接入后替换
