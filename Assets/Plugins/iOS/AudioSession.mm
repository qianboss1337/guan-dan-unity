// 一起来掼蛋 iOS 音频会话：Playback 类别，静音开关下仍出声
// （对齐 Godot 版 project.godot 的 audio/general/ios/session_category=3；
//   Unity 默认 Ambient 会被静音开关静音。）
#import <AVFoundation/AVFoundation.h>
#import <UIKit/UIKit.h>

static void YiQiLaiGuanDanConfigureAudioSession(void)
{
    @autoreleasepool {
        AVAudioSession *session = [AVAudioSession sharedInstance];
        NSError *error = nil;
        [session setCategory:AVAudioSessionCategoryPlayback error:&error];
        [session setActive:YES error:&error];
    }
}

// 构造器在 main 之前执行，先设好 Playback 并激活；
// Unity 运行时可能在启动流程里改写音频类别，故再监听启动完成通知复设一次，确保最终生效。
__attribute__((constructor))
static void YiQiLaiGuanDanAudioSessionConstructor(void)
{
    YiQiLaiGuanDanConfigureAudioSession();
    [[NSNotificationCenter defaultCenter]
        addObserverForName:UIApplicationDidFinishLaunchingNotification
                    object:nil
                     queue:[NSOperationQueue mainQueue]
                usingBlock:^(NSNotification *note) {
                    YiQiLaiGuanDanConfigureAudioSession();
                }];
}
