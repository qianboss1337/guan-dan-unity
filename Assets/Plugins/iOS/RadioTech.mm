// 一起来掼蛋 iOS 蜂窝网络制式：CoreTelephony 读当前无线接入技术，
// 返回 5G/4G/3G/2G 或空串（读不到时 C# 退回显示「流量」）。
#import <CoreTelephony/CTTelephonyNetworkInfo.h>
#import <Foundation/Foundation.h>
#include <string.h>
#include <stdlib.h>

extern "C" const char *YiQiLaiGuanDanRadioTech(void)
{
    @autoreleasepool {
        CTTelephonyNetworkInfo *info =
            [[CTTelephonyNetworkInfo alloc] init];
        NSString *tech = nil;
        if (@available(iOS 12.0, *)) {
            NSDictionary<NSString *, NSString *> *dict =
                info.serviceCurrentRadioAccessTechnology;
            tech = dict.allValues.firstObject;
        }
        if (!tech) tech = info.currentRadioAccessTechnology;
        const char *result = "";
        if (tech) {
            if ([tech isEqualToString:CTRadioAccessTechnologyNR] ||
                [tech isEqualToString:CTRadioAccessTechnologyNRNSA])
                result = "5G";
            else if ([tech isEqualToString:CTRadioAccessTechnologyLTE])
                result = "4G";
            else if ([tech hasPrefix:@"CTRadioAccessTechnologyWCDMA"] ||
                     [tech hasPrefix:@"CTRadioAccessTechnologyHSDPA"] ||
                     [tech hasPrefix:@"CTRadioAccessTechnologyHSUPA"] ||
                     [tech hasPrefix:@"CTRadioAccessTechnologyCDMAEVDO"] ||
                     [tech hasPrefix:@"CTRadioAccessTechnologyeHRPD"])
                result = "3G";
            else
                result = "2G";
        }
        char *copy = (char *)malloc(strlen(result) + 1);
        strcpy(copy, result);
        return copy;
    }
}
