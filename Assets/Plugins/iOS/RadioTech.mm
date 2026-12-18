#import <Foundation/Foundation.h>
#include <string.h>
// 动态调用 CoreTelephony，避免链接 framework。
// 双卡时优先按数据卡判定：dataServiceIdentifier 给出当前
// 数据服务 id，serviceCurrentRadioAccessTechnology 字典按
// 同 id 取值；取不到才遍历全部值按 5G > 4G > 3G > 2G 优先
// （不能只取 firstObject，可能取到副卡 4G、主卡其实是 5G）。
// CTRadioAccessTechnologyNR 与 NRNSA 都含 "NR"，判 5G。
// 未知制式返回空串，C# 显示「流量」，不兜底误报 2G；
// 2G 只认 GPRS/EDGE/CDMA1x 明文。
static const char* TechLabel(NSString* tech) {
    if (!tech || tech.length == 0) return "";
    if ([tech containsString:@"NR"]) return "5G";
    if ([tech containsString:@"LTE"]) return "4G";
    if ([tech containsString:@"WCDMA"] ||
        [tech containsString:@"HSDPA"] ||
        [tech containsString:@"HSUPA"] ||
        [tech containsString:@"CDMAEVDO"] ||
        [tech containsString:@"eHRPD"]) return "3G";
    if ([tech containsString:@"GPRS"] ||
        [tech containsString:@"EDGE"] ||
        [tech containsString:@"CDMA1x"]) return "2G";
    return "";
}

extern "C" const char* YiQiLaiGuanDanRadioTech() {
    static char buf[8] = {0};
    buf[0] = 0;
    // 状态栏每 2 秒轮询：缓存 CTTelephonyNetworkInfo 实例，
    // 不每次 alloc；全程 autoreleasepool 防临时对象堆积
    static id info = nil;
    @autoreleasepool {
    if (!info) {
        Class cls = NSClassFromString(@"CTTelephonyNetworkInfo");
        if (!cls) return buf;
        info = [[cls alloc] init];
        if (!info) return buf;
    }
    NSMutableArray* techs = [NSMutableArray array];
    if ([info respondsToSelector:@selector(serviceCurrentRadioAccessTechnology)]) {
        id dictObj = [info performSelector:
            @selector(serviceCurrentRadioAccessTechnology)];
        NSDictionary* dict =
            [dictObj isKindOfClass:[NSDictionary class]]
                ? dictObj : nil;
        if (dict) {
            // 数据卡优先：只取数据服务那张卡的制式
            if ([info respondsToSelector:@selector(dataServiceIdentifier)]) {
                id dataId = [info performSelector:
                    @selector(dataServiceIdentifier)];
                id tech = [dataId isKindOfClass:[NSString class]]
                    ? dict[dataId] : nil;
                if ([tech isKindOfClass:[NSString class]] &&
                    [tech length] > 0)
                    [techs addObject:tech];
            }
            if (techs.count == 0) {
                for (id v in dict.allValues)
                    if ([v isKindOfClass:[NSString class]] && [v length] > 0)
                        [techs addObject:v];
            }
        }
    }
    if (techs.count == 0 &&
        [info respondsToSelector:@selector(currentRadioAccessTechnology)]) {
        id techObj = [info performSelector:
            @selector(currentRadioAccessTechnology)];
        if ([techObj isKindOfClass:[NSString class]] &&
            [techObj length] > 0)
            [techs addObject:techObj];
    }
    if (techs.count == 0) return buf;
    // 单卡/数据卡已锁定：直接判定，未知返回空串（流量）
    // 多卡兜底：按 5G > 4G > 3G > 2G 优先
    const char* r = "";
    const char* order[] = {"5G", "4G", "3G", "2G"};
    for (int i = 0; i < 4 && !r[0]; i++) {
        for (NSString* tech in techs) {
            if (strcmp(TechLabel(tech), order[i]) == 0) {
                r = order[i];
                break;
            }
        }
    }
    strncpy(buf, r, sizeof(buf) - 1);
    buf[sizeof(buf) - 1] = 0;
    return buf;
    } // @autoreleasepool
}
