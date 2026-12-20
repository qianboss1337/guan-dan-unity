package com.qianboss1337.yiqilaiguandan.unity;
import android.content.ContentProvider;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import java.io.File;
import java.io.FileNotFoundException;
public class GuandanFileProvider extends ContentProvider {
    public static Uri getUriForFile(Context ctx, String authority, File file) {
        return new Uri.Builder().scheme("content").authority(authority)
            .appendPath("files").appendPath(file.getName()).build();
    }
    public boolean onCreate() { return true; }
    public ParcelFileDescriptor openFile(Uri uri, String mode)
            throws FileNotFoundException {
        // 只读、只开 files 目录下单个文件名：拒绝写模式、
        // 路径分隔/穿越与符号链接逃逸
        if (mode != null && !"r".equals(mode))
            throw new FileNotFoundException();
        String name = uri.getLastPathSegment();
        if (name == null || name.contains("/") || name.contains("\\")
                || name.contains(".."))
            throw new FileNotFoundException();
        File dir = getContext().getFilesDir();
        File f = new File(dir, name);
        try {
            if (!dir.getCanonicalPath().equals(
                    f.getCanonicalFile().getParent()))
                throw new FileNotFoundException();
        } catch (java.io.IOException e) {
            throw new FileNotFoundException();
        }
        return ParcelFileDescriptor.open(f,
            ParcelFileDescriptor.MODE_READ_ONLY);
    }
    public String getType(Uri uri) {
        // 按扩展名给 MIME：apk 装包、txt 运行日志分享；
        // 其余给通用二进制，不冒充安装包
        String name = uri.getLastPathSegment();
        if (name != null) {
            String lower = name.toLowerCase(java.util.Locale.US);
            if (lower.endsWith(".apk"))
                return "application/vnd.android.package-archive";
            if (lower.endsWith(".txt"))
                return "text/plain";
        }
        return "application/octet-stream";
    }
    public Cursor query(Uri u, String[] p, String s, String[] a, String o) {
        return null;
    }
    public Uri insert(Uri u, ContentValues v) { return null; }
    public int delete(Uri u, String s, String[] a) { return 0; }
    public int update(Uri u, ContentValues v, String s, String[] a) {
        return 0;
    }
}
