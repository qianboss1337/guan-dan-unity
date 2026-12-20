// 一起来掼蛋 iOS 分享文件：UIActivityViewController 拉起
// 系统分享面板（存到「文件」、发微信/AirDrop 等都在里面）。
// 运行日志导出 txt 用；文件本体已由 C# 写进应用文档目录
// （UIFileSharingEnabled 已开，「文件」App 里也可见），
// 这里只负责弹分享面板，取消分享文件照样留着。
#import <UIKit/UIKit.h>

// Unity 导出的根视图控制器（UnityAppController 所在 VC）
extern "C" UIViewController *UnityGetGLViewController(void);

static int YiQiLaiGuanDanShareFileOnMainThread(NSString *path)
{
    @autoreleasepool {
        if (path.length == 0) return 0;
        if (![[NSFileManager defaultManager]
                fileExistsAtPath:path])
            return 0;
        UIViewController *root = UnityGetGLViewController();
        if (root == nil) return 0;
        // 已有弹窗（分享/系统权限等）在顶时挂到最顶层，
        // 免得 present 被系统吞掉没反应
        while (root.presentedViewController != nil)
            root = root.presentedViewController;
        NSURL *url = [NSURL fileURLWithPath:path];
        UIActivityViewController *sheet =
            [[UIActivityViewController alloc]
                initWithActivityItems:@[url]
                applicationActivities:nil];
        // iPad 必须给 popover 锚点，否则崩溃；锚到屏幕
        // 中央无箭头，iPhone 上这段不生效
        UIPopoverPresentationController *pop =
            sheet.popoverPresentationController;
        if (pop != nil) {
            pop.sourceView = root.view;
            CGRect b = root.view.bounds;
            pop.sourceRect = CGRectMake(
                CGRectGetMidX(b), CGRectGetMidY(b), 1, 1);
            pop.permittedArrowDirections = 0;
        }
        [root presentViewController:sheet
            animated:YES completion:nil];
        return 1;
    }
}

// Main.Extras.cs 以 DllImport("__Internal") 调用，返回
// 1=分享面板已弹出，0=文件不在/无根 VC（C# 退回只提示
// 已保存到「文件」）。UIKit 要求主线程，Unity 主线程
// 调用直接弹；万一不在主线程切回主队列（此时返回值
// 只能报 1=已排队，文件已落盘不丢）。
extern "C" int YiQiLaiGuanDanShareFile(const char *path)
{
    if (path == NULL) return 0;
    NSString *nsPath = [NSString stringWithUTF8String:path];
    if ([NSThread isMainThread])
        return YiQiLaiGuanDanShareFileOnMainThread(nsPath);
    dispatch_async(dispatch_get_main_queue(), ^{
        YiQiLaiGuanDanShareFileOnMainThread(nsPath);
    });
    return 1;
}
