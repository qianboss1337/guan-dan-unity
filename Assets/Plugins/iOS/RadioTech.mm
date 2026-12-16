#import <Foundation/Foundation.h>
// 动态调用 CoreTelephony，避免链接 framework。
// 双卡时 serviceCurrentRadioAccessTechnology 字典有两张卡的值，
// 不能只取 firstObject（可能取到副卡 4G、主卡其实是 5G）。
// 遍历全部值按 5G > 4G > 3G > 2G 优先判定；
// CTRadioAccessTechnologyNR 与 NRNSA 都含 "NR"，判 5G。
extern "C" const char* YiQiLaiGuanDanRadioTech() {
    static char buf[8] = {0};
    buf[0] = 0;
    Class cls = NSClassFromString(@"CTTelephonyNetworkInfo");
    if (!cls) return buf;
    id info = [[cls alloc] init];
    NSMutableArray* techs = [NSMutableArray array];
    if ([info respondsToSelector:@selector(serviceCurrentRadioAccessTechnology)]) {
        NSDictionary* dict = [info performSelector:
            @selector(serviceCurrentRadioAccessTechnology)];
        if (dict) {
            for (id v in dict.allValues)
                if ([v isKindOfClass:[NSString class]] && [v length] > 0)
                    [techs addObject:v];
        }
    }
    if (techs.count == 0 &&
        [info respondsToSelector:@selector(currentRadioAccessTechnology)]) {
        NSString* tech = [info performSelector:
            @selector(currentRadioAccessTechnology)];
        if (tech && tech.length > 0) [techs addObject:tech];
    }
    if (techs.count == 0) return buf;
    const char* r = "";
    for (NSString* tech in techs)
        if ([tech containsString:@"NR"]) { r = "5G"; break; }
    if (!r[0])
        for (NSString* tech in techs)
            if ([tech containsString:@"LTE"]) { r = "4G"; break; }
    if (!r[0])
        for (NSString* tech in techs)
            if ([tech containsString:@"WCDMA"] ||
                [tech containsString:@"HSDPA"] ||
                [tech containsString:@"HSUPA"] ||
                [tech containsString:@"CDMAEVDO"] ||
                [tech containsString:@"eHRPD"]) { r = "3G"; break; }
    if (!r[0]) r = "2G";
    strncpy(buf, r, sizeof(buf) - 1);
    return buf;
}
