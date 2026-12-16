#import <Foundation/Foundation.h>
// 动态调用 CoreTelephony，避免链接 framework
extern "C" const char* GuandanRadioTech() {
    static char buf[8] = {0};
    buf[0] = 0;
    @try {
        Class cls = NSClassFromString(@"CTTelephonyNetworkInfo");
        if (!cls) return buf;
        id info = [[cls alloc] init];
        NSDictionary* dict = nil;
        if ([info respondsToSelector:@selector(serviceCurrentRadioAccessTechnology)])
            dict = [info performSelector:@selector(serviceCurrentRadioAccessTechnology)];
        NSString* tech = nil;
        if (dict && dict.count > 0) tech = dict.allValues.firstObject;
        if (!tech && [info respondsToSelector:@selector(currentRadioAccessTechnology)])
            tech = [info performSelector:@selector(currentRadioAccessTechnology)];
        if (!tech) return buf;
        const char* r = "";
        if ([tech containsString:@"NR"]) r = "5G";
        else if ([tech containsString:@"LTE"]) r = "4G";
        else if ([tech containsString:@"WCDMA"] || [tech containsString:@"HSDPA"] || [tech containsString:@"HSUPA"] || [tech containsString:@"CDMAEVDO"] || [tech containsString:@"eHRPD"]) r = "3G";
        else if (tech.length > 0) r = "2G";
        strncpy(buf, r, sizeof(buf) - 1);
    } @catch (NSException* e) { buf[0] = 0; }
    return buf;
}
