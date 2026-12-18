// 一起来掼蛋 iOS 音频会话：Playback 类别，静音开关下仍出声
// （对齐 Godot 版 project.godot 的 audio/general/ios/session_category=3；
//   Unity 默认 Ambient 会被静音开关静音。）
#import <AVFoundation/AVFoundation.h>
#import <UIKit/UIKit.h>

static void YiQiLaiGuanDanConfigureAudioSession(BOOL activate)
{
    @autoreleasepool {
        AVAudioSession *session = [AVAudioSession sharedInstance];
        NSError *error = nil;
        [session setCategory:AVAudioSessionCategoryPlayback error:&error];
        if (activate)
            [session setActive:YES error:&error];
    }
}

// 激活时机：构造器在 main 之前只设类别、不激活——此时激活
// 可能失败，还会在用户没进游戏前就打断其他 App 的音频。
// 等启动完成再激活；Unity 运行时可能在启动流程里改写类别，
// 故启动完成时复设一次。回前台/中断结束（来电、闹钟后）
// 再激活一次，防回游戏没声音。
__attribute__((constructor))
static void YiQiLaiGuanDanAudioSessionConstructor(void)
{
    YiQiLaiGuanDanConfigureAudioSession(NO);
    NSNotificationCenter *center = [NSNotificationCenter defaultCenter];
    [center addObserverForName:UIApplicationDidFinishLaunchingNotification
                        object:nil
                         queue:[NSOperationQueue mainQueue]
                    usingBlock:^(NSNotification *note) {
                        YiQiLaiGuanDanConfigureAudioSession(YES);
                    }];
    [center addObserverForName:UIApplicationDidBecomeActiveNotification
                        object:nil
                         queue:[NSOperationQueue mainQueue]
                    usingBlock:^(NSNotification *note) {
                        YiQiLaiGuanDanConfigureAudioSession(YES);
                    }];
    [center addObserverForName:AVAudioSessionInterruptionNotification
                        object:nil
                         queue:[NSOperationQueue mainQueue]
                    usingBlock:^(NSNotification *note) {
                        NSNumber *type = note.userInfo[
                            AVAudioSessionInterruptionTypeKey];
                        if (type.unsignedIntegerValue ==
                            AVAudioSessionInterruptionTypeEnded)
                            YiQiLaiGuanDanConfigureAudioSession(YES);
                    }];
}
