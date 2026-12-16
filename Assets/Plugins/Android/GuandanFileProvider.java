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
        String name = uri.getLastPathSegment();
        if (name == null || name.contains("/") || name.contains(".."))
            throw new FileNotFoundException();
        File f = new File(getContext().getFilesDir(), name);
        return ParcelFileDescriptor.open(f,
            ParcelFileDescriptor.MODE_READ_ONLY);
    }
    public String getType(Uri uri) {
        return "application/vnd.android.package-archive";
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
