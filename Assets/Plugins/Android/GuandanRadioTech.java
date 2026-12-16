package com.qianboss1337.yiqilaiguandan.unity;

import android.content.Context;
import android.os.Build;
import android.telephony.PhoneStateListener;
import android.telephony.TelephonyDisplayInfo;
import android.telephony.TelephonyManager;

// 5G NSA 时 getDataNetworkType 常报 LTE(13)，真实制式在
// TelephonyDisplayInfo 的 overrideNetworkType 里：
// 3=NR_NSA、4=NR_NSA_MMWAVE、5=NR_ADVANCED 都是 5G。
// 注册一次监听缓存最新 override 值，C# 轮询读取。
// 需 READ_PHONE_STATE 权限（C# 侧已申请），API 30+ 才有此接口。
public class GuandanRadioTech {
    private static volatile int overrideType = -1;
    private static boolean registered = false;

    public static int getOverrideType(Context ctx) {
        try {
            if (Build.VERSION.SDK_INT < 30) return -1;
            if (!registered) {
                registered = true;
                TelephonyManager tm = (TelephonyManager)
                    ctx.getSystemService(Context.TELEPHONY_SERVICE);
                if (tm == null) return -1;
                tm.listen(new PhoneStateListener() {
                    @Override
                    public void onDisplayInfoChanged(
                            TelephonyDisplayInfo info) {
                        if (info != null)
                            overrideType = info.getOverrideNetworkType();
                    }
                }, PhoneStateListener.LISTEN_DISPLAY_INFO_CHANGED);
            }
        } catch (Throwable t) {
            // 无权限/厂商 ROM 异常时保持 -1，C# 退回 getDataNetworkType
        }
        return overrideType;
    }
}
