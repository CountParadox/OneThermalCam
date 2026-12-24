package com.thermalview.app;

import android.app.Activity;
import android.content.*;
import android.database.Cursor;
import android.graphics.*;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.util.*;
import android.view.*;
import android.widget.*;
import java.util.*;
import java.util.concurrent.*;

/** Lists the photos and videos this app has saved. Needs no storage permission, as they are its own files. */
final class Gallery {
    static final class Item { Uri uri; boolean video; long added; }
    interface Loaded { void onItems(List<Item> items); }

    private final Activity activity;
    private final ExecutorService worker = Executors.newFixedThreadPool(2);
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final LruCache<Uri, Bitmap> thumbs = new LruCache<>(120);

    Gallery(Activity a) { activity = a; }
    void close() { worker.shutdownNow(); }

    void load(Loaded done) {
        worker.execute(() -> {
            List<Item> all = new ArrayList<>();
            query(all, MediaStore.Images.Media.EXTERNAL_CONTENT_URI, "Pictures/ThermalView/", false);
            query(all, MediaStore.Video.Media.EXTERNAL_CONTENT_URI, "Movies/ThermalView/", true);
            all.sort((a, b) -> Long.compare(b.added, a.added));
            ui.post(() -> { if (!activity.isDestroyed()) done.onItems(all); });
        });
    }
    private void query(List<Item> out, Uri table, String folder, boolean video) {
        String[] want = {MediaStore.MediaColumns._ID, MediaStore.MediaColumns.DATE_ADDED};
        try (Cursor c = activity.getContentResolver().query(table, want, MediaStore.MediaColumns.RELATIVE_PATH + "=?", new String[]{folder}, null)) {
            while (c != null && c.moveToNext()) {
                Item i = new Item();
                i.uri = ContentUris.withAppendedId(table, c.getLong(0)); i.added = c.getLong(1); i.video = video;
                out.add(i);
            }
        } catch (RuntimeException e) { Log.w("ThermalView", "gallery query failed", e); }
    }

    /** Fills the view when ready, unless it has been reused for another picture by then. */
    void show(ImageView v, Item item) {
        v.setTag(item.uri);
        Bitmap ready = thumbs.get(item.uri);
        v.setImageBitmap(ready);
        if (ready != null) return;
        worker.execute(() -> {
            try {
                Bitmap b = activity.getContentResolver().loadThumbnail(item.uri, new Size(384, 384), null);
                ui.post(() -> { thumbs.put(item.uri, b); if (item.uri.equals(v.getTag())) v.setImageBitmap(b); });
            } catch (java.io.IOException | RuntimeException e) { Log.w("ThermalView", "no thumbnail", e); }
        });
    }

    BaseAdapter adapter(List<Item> items, int gap) {
        return new BaseAdapter() {
            @Override public int getCount() { return items.size(); }
            @Override public Object getItem(int i) { return items.get(i); }
            @Override public long getItemId(int i) { return i; }
            @Override public View getView(int i, View old, ViewGroup parent) {
                FrameLayout cell = (FrameLayout) old;
                if (cell == null) {
                    cell = new FrameLayout(activity) {
                        @Override protected void onMeasure(int w, int h) { super.onMeasure(w, w); } // square
                    };
                    ImageView v = new ImageView(activity);
                    v.setScaleType(ImageView.ScaleType.CENTER_CROP);
                    v.setBackgroundColor(0xFF24242C);
                    cell.addView(v, new FrameLayout.LayoutParams(-1, -1));
                    TextView t = new TextView(activity);
                    t.setText("\u25B6"); t.setTextSize(28); t.setTextColor(Color.WHITE); t.setShadowLayer(gap * 2, 0, 0, Color.BLACK);
                    cell.addView(t, new FrameLayout.LayoutParams(-2, -2, Gravity.CENTER));
                }
                Item it = items.get(i);
                show((ImageView) cell.getChildAt(0), it);
                cell.getChildAt(1).setVisibility(it.video ? View.VISIBLE : View.GONE);
                cell.setContentDescription(it.video ? "Video" : "Photo");
                return cell;
            }
        };
    }

    /** Opens it in the phone's own viewer, which can zoom, play, share and delete. */
    boolean open(Item i) {
        try {
            activity.startActivity(new Intent(Intent.ACTION_VIEW).setDataAndType(i.uri, i.video ? "video/mp4" : "image/png")
                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION));
            return true;
        } catch (ActivityNotFoundException e) { return false; }
    }
}
