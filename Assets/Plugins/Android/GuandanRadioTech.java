package com.qianboss1337.yiqilaiguandan.unity;

import android.content.Context;
import android.os.Build;
import android.telephony.PhoneStateListener;
import android.telephony.SubscriptionManager;
import android.telephony.TelephonyDisplayInfo;
import android.telephony.TelephonyManager;

// 5G NSA 时 getDataNetworkType 常报 LTE(13)，真实制式在
// TelephonyDisplayInfo 的 overrideNetworkType 里：
// 3=NR_NSA、4=NR_NSA_MMWAVE、5=NR_ADVANCED 都是 5G，
// 1=LTE_CA、2=LTE_ADVANCED_PRO 是 4G。
// 按默认数据卡注册监听缓存最新 override 值，C# 轮询读取；
// 数据卡切换时注销旧监听、按新卡重新注册。注册失败
// （无权限/厂商 ROM 异常/tm 为空）不置已注册标记，
// 下次轮询自动重试。需 READ_PHONE_STATE 权限
// （C# 侧已申请），API 30+ 才有此接口。
public class GuandanRadioTech {
    private static volatile int overrideType = -1;
    private static TelephonyManager registeredTm = null;
    private static PhoneStateListener listener = null;
    private static int registeredSubId = Integer.MIN_VALUE;

    // 默认数据卡的 TelephonyManager；读不到退回默认 tm
    private static TelephonyManager dataTm(Context ctx) {
        TelephonyManager tm = (TelephonyManager)
            ctx.getSystemService(Context.TELEPHONY_SERVICE);
        if (tm == null) return null;
        try {
            int subId = SubscriptionManager
                .getDefaultDataSubscriptionId();
            if (subId != SubscriptionManager.INVALID_SUBSCRIPTION_ID)
                return tm.createForSubscriptionId(subId);
        } catch (Throwable t) {
            // 个别 ROM 不支持按卡取 tm，退回默认
        }
        return tm;
    }

    private static int dataSubId() {
        try {
            return SubscriptionManager.getDefaultDataSubscriptionId();
        } catch (Throwable t) {
            return SubscriptionManager.INVALID_SUBSCRIPTION_ID;
        }
    }

    public static synchronized int getOverrideType(Context ctx) {
        try {
            if (Build.VERSION.SDK_INT < 30 || ctx == null) return -1;
            int subId = dataSubId();
            if (listener != null && subId != registeredSubId) {
                // 数据卡已切换：注销旧卡监听，按新卡重注册
                unregisterLocked();
            }
            if (listener == null) {
                TelephonyManager tm = dataTm(ctx);
                if (tm == null) return overrideType; // 下次轮询重试
                PhoneStateListener l = new PhoneStateListener() {
                    @Override
                    public void onDisplayInfoChanged(
                            TelephonyDisplayInfo info) {
                        if (info != null)
                            overrideType = info.getOverrideNetworkType();
                    }
                };
                // listen 抛异常时不留半注册状态，下次轮询重试
                tm.listen(l,
                    PhoneStateListener.LISTEN_DISPLAY_INFO_CHANGED);
                registeredTm = tm;
                listener = l;
                registeredSubId = subId;
            }
        } catch (Throwable t) {
            // 无权限/厂商 ROM 异常：清掉半注册状态保持 -1，
            // C# 退回 getDataNetworkType，下次轮询再重试注册
            unregisterLocked();
            overrideType = -1;
        }
        return overrideType;
    }

    // 按默认数据卡读 data network type；读不到返回 -1，
    // C# 退回默认 tm 的 getDataNetworkType
    public static int getDataNetworkType(Context ctx) {
        try {
            if (ctx == null) return -1;
            TelephonyManager tm = dataTm(ctx);
            if (tm == null) return -1;
            return tm.getDataNetworkType();
        } catch (Throwable t) {
            return -1;
        }
    }

    private static void unregisterLocked() {
        try {
            if (registeredTm != null && listener != null)
                registeredTm.listen(listener,
                    PhoneStateListener.LISTEN_NONE);
        } catch (Throwable t) {
            // 注销失败不阻塞重注册
        }
        registeredTm = null;
        listener = null;
        registeredSubId = Integer.MIN_VALUE;
        overrideType = -1;
    }

    // 注销监听（切后台/退出时可调用；不调用也无泄漏，
    // 监听随进程存活，数据卡切换时自动换注册）
    public static synchronized void unregister() {
        unregisterLocked();
    }
}
