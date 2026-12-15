using System.IO;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

// 安卓构建后处理：往 Unity 生成的 Gradle 工程清单里注入局域网
// 联机与震动权限。不手写完整
// AndroidManifest 覆盖 Unity 默认模板，避免模板升级时活动/
// 主题等配置丢失。
// 注意：不加 #if UNITY_ANDROID 守卫——理由同 iOSPostProcess：
// CI 若在切换到安卓目标前编译 Editor 程序集，守卫会让回调
// 整体消失、权限静默缺失。IPostGenerateGradleAndroidProject
// 在 UnityEditor.CoreModule，iOS/WebGL 的 CI 也能编译本文件。
public class AndroidPostProcess : IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 999;

    // INTERNET 本由 BuildAndroid 的 forceInternetPermission 写入，
    // 这里一并核对补齐；NEARBY_WIFI_DEVICES 供附近设备/局域网
    // 发现（本游戏不扫 WiFi、不取位置，故标 neverForLocation）
    private static readonly string[] Permissions =
    {
        "android.permission.INTERNET",
        "android.permission.ACCESS_NETWORK_STATE",
        "android.permission.ACCESS_WIFI_STATE",
        "android.permission.CHANGE_WIFI_MULTICAST_STATE",
        "android.permission.VIBRATE",
        "android.permission.NEARBY_WIFI_DEVICES",
    };

    private const string AndroidNs =
        "http://schemas.android.com/apk/res/android";

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        string manifestPath = Path.Combine(
            path, "src/main/AndroidManifest.xml");
        if (!File.Exists(manifestPath))
        {
            // 清单找不到说明生成结构变了：直接失败，
            // 禁止产出缺局域网权限、搜不到房间的包
            throw new FileNotFoundException(
                "AndroidPostProcess 找不到生成清单：" + manifestPath);
        }

        var doc = new XmlDocument();
        doc.Load(manifestPath);
        XmlElement root = doc.DocumentElement;

        int added = 0;
        foreach (string permission in Permissions)
        {
            if (HasPermission(root, permission))
                continue;
            XmlElement element = doc.CreateElement("uses-permission");
            element.SetAttribute("name", AndroidNs, permission);
            if (permission == "android.permission.NEARBY_WIFI_DEVICES")
                element.SetAttribute(
                    "usesPermissionFlags", AndroidNs, "neverForLocation");
            root.AppendChild(element);
            added++;
        }

        doc.Save(manifestPath);
        Debug.Log("AndroidPostProcess 清单权限已核对，新增 " + added
            + " 项：" + manifestPath);
    }

    private static bool HasPermission(XmlElement root, string permission)
    {
        foreach (XmlNode node in root.ChildNodes)
        {
            var element = node as XmlElement;
            if (element == null || element.Name != "uses-permission")
                continue;
            if (element.GetAttribute("name", AndroidNs) == permission)
                return true;
        }
        return false;
    }
}
