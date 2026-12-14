// 一起来掼蛋 iOS 轻震动：UIImpactFeedbackGenerator 短促轻震
// （对齐 Godot 版 sound.gd 的 Input.vibrate_handheld(ms)：25ms 轻震、
//   60ms 稍重；正式 iOS 版同样用 .light。Unity 的 Handheld.Vibrate()
//   是系统固定长震约 0.4s，每次点击都强震，与 Godot 明显不同，故走
//   本插件按时长分档：<50ms 用 light，>=50ms 用 medium。）
#import <UIKit/UIKit.h>

// 两个生成器常驻复用，避免每次点击新建；prepare 让 Taptic Engine
// 保持预热，连点时震感即时、不掉拍。
static UIImpactFeedbackGenerator *YiQiLaiGuanDanLightGenerator(void)
{
    static UIImpactFeedbackGenerator *generator = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        generator = [[UIImpactFeedbackGenerator alloc]
            initWithStyle:UIImpactFeedbackStyleLight];
    });
    return generator;
}

static UIImpactFeedbackGenerator *YiQiLaiGuanDanMediumGenerator(void)
{
    static UIImpactFeedbackGenerator *generator = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        generator = [[UIImpactFeedbackGenerator alloc]
            initWithStyle:UIImpactFeedbackStyleMedium];
    });
    return generator;
}

static void YiQiLaiGuanDanHapticOnMainThread(int durationMs)
{
    @autoreleasepool {
        UIImpactFeedbackGenerator *generator = durationMs >= 50
            ? YiQiLaiGuanDanMediumGenerator()
            : YiQiLaiGuanDanLightGenerator();
        [generator prepare];
        [generator impactOccurred];
    }
}

// Sound.cs 以 DllImport("__Internal") 调用。Unity 主线程调用时直接
// 震；万一不在主线程，切回主队列（UIKit 要求主线程）。
extern "C" void YiQiLaiGuanDanHaptic(int durationMs)
{
    if ([NSThread isMainThread]) {
        YiQiLaiGuanDanHapticOnMainThread(durationMs);
    } else {
        dispatch_async(dispatch_get_main_queue(), ^{
            YiQiLaiGuanDanHapticOnMainThread(durationMs);
        });
    }
}
