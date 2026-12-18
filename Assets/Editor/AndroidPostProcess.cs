#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

// 安卓构建后处理：往 Unity 生成的 Gradle 工程清单里注入局域网
// 联机与震动权限。不手写完整
// AndroidManifest 覆盖 Unity 默认模板，避免模板升级时活动/
// 主题等配置丢失。
// 平台守卫：UnityEditor.Android 只在装了安卓模块时存在，
// iOS/WebGL 的 CI 没装安卓模块，不加守卫会编译失败
// （同 iOSPostProcess 在安卓 CI 的 CS0234）。各 CI 都以
// -buildTarget 指定目标启动，UNITY_ANDROID 在安卓构建时
// 已定义，回调不会消失；打包后核对 APK 清单权限齐全。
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
        // 应用内下载更新后拉起系统安装器
        "android.permission.REQUEST_INSTALL_PACKAGES",
        "android.permission.READ_PHONE_STATE",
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

        // FileProvider：应用内下载的 APK 交给系统安装器时，
        // 安卓 7+ 不让给文件路径，必须经 provider 转 content URI
        XmlElement application = null;
        foreach (XmlNode node in root.ChildNodes)
        {
            var el = node as XmlElement;
            if (el != null && el.Name == "application")
                application = el;
        }
        if (application == null)
            throw new FileNotFoundException(
                "AndroidPostProcess 清单里没有 application 节点");
        // 明文只放行服务器 IP：用 networkSecurityConfig 精确
        // 放行 42.194.194.77，其余域名一律 https（不再全局
        // usesCleartextTraffic=true）。局域网联机走原生 socket，
        // 不受此配置影响。
        application.RemoveAttribute("usesCleartextTraffic", AndroidNs);
        application.SetAttribute("networkSecurityConfig", AndroidNs,
            "@xml/network_security_config");
        // FileProvider authority 写死应用包名，与 Main.Extras
        // 运行时字面量逐字一致；不读清单 package 属性拼
        // （Gradle 清单 package 可能缺失/为占位，拼错则
        // 安装器拉起直接失败）。已有 provider 也校正 authority。
        const string fileProviderAuthority =
            "com.qianboss1337.yiqilaiguandan.unity.fileprovider";
        XmlElement existingProvider = null;
        foreach (XmlNode node in application.ChildNodes)
        {
            var el = node as XmlElement;
            if (el != null && el.Name == "provider" &&
                el.GetAttribute("name", AndroidNs) ==
                    "com.qianboss1337.yiqilaiguandan.unity" +
                    ".GuandanFileProvider")
                existingProvider = el;
        }
        if (existingProvider != null)
        {
            existingProvider.SetAttribute("authorities", AndroidNs,
                fileProviderAuthority);
            existingProvider.SetAttribute("exported", AndroidNs,
                "false");
            existingProvider.SetAttribute("grantUriPermissions",
                AndroidNs, "true");
        }
        else
        {
            XmlElement provider = doc.CreateElement("provider");
            provider.SetAttribute("name", AndroidNs,
                "com.qianboss1337.yiqilaiguandan.unity.GuandanFileProvider");
            provider.SetAttribute("authorities", AndroidNs,
                fileProviderAuthority);
            provider.SetAttribute("exported", AndroidNs, "false");
            provider.SetAttribute("grantUriPermissions", AndroidNs,
                "true");
            XmlElement meta = doc.CreateElement("meta-data");
            meta.SetAttribute("name", AndroidNs,
                "android.support.FILE_PROVIDER_PATHS");
            meta.SetAttribute("resource", AndroidNs,
                "@xml/file_paths");
            provider.AppendChild(meta);
            application.AppendChild(provider);
        }
        string xmlDir = Path.Combine(path, "src/main/res/xml");
        Directory.CreateDirectory(xmlDir);
        File.WriteAllText(
            Path.Combine(xmlDir, "network_security_config.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<network-security-config>\n" +
            "    <base-config cleartextTrafficPermitted=\"false\" />\n" +
            "    <domain-config cleartextTrafficPermitted=\"true\">\n" +
            "        <domain includeSubdomains=\"false\">" +
            "42.194.194.77</domain>\n" +
            "    </domain-config>\n" +
            "</network-security-config>\n");
        File.WriteAllText(Path.Combine(xmlDir, "file_paths.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<paths>\n" +
            "    <files-path name=\"files\" path=\".\" />\n" +
            "    <cache-path name=\"cache\" path=\".\" />\n" +
            "    <external-files-path name=\"extfiles\" path=\".\" />\n" +
            "</paths>\n");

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
#endif
