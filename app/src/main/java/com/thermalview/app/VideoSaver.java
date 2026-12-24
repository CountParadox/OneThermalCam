package com.thermalview.app;

import android.content.*;
import android.graphics.Canvas;
import android.media.MediaRecorder;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.view.Surface;
import java.io.IOException;
import java.text.SimpleDateFormat;
import java.util.*;

/** Records what is on screen (picture, readings and scale, no sound) to Movies/ThermalView. Main thread only. */
final class VideoSaver {
    private final Context context;
    private final Uri uri;
    private final ParcelFileDescriptor file;
    private final MediaRecorder recorder;
    private final Surface surface;
    private final int width, height;
    private final long started = SystemClock.elapsedRealtime();
    private boolean failed;

    VideoSaver(Context c, boolean upright, boolean osd) throws IOException {
        context = c;
        width = upright ? 960 : 1280; height = upright ? (osd ? 1376 : 1280) : (osd ? 1072 : 960);
        ContentValues v = new ContentValues();
        v.put(MediaStore.Video.Media.DISPLAY_NAME, "thermal_" + new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date()) + ".mp4");
        v.put(MediaStore.Video.Media.MIME_TYPE, "video/mp4");
        v.put(MediaStore.Video.Media.RELATIVE_PATH, Environment.DIRECTORY_MOVIES + "/ThermalView");
        v.put(MediaStore.Video.Media.IS_PENDING, 1);
        uri = c.getContentResolver().insert(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, v);
        if (uri == null) throw new IOException("storage unavailable");
        recorder = Build.VERSION.SDK_INT >= 31 ? new MediaRecorder(c) : new MediaRecorder();
        ParcelFileDescriptor f = null;
        try {
            f = c.getContentResolver().openFileDescriptor(uri, "rw");
            if (f == null) throw new IOException("storage unavailable");
            recorder.setVideoSource(MediaRecorder.VideoSource.SURFACE);
            recorder.setOutputFormat(MediaRecorder.OutputFormat.MPEG_4);
            recorder.setVideoEncoder(MediaRecorder.VideoEncoder.H264);
            recorder.setVideoSize(width, height);
            recorder.setVideoFrameRate(30);
            recorder.setVideoEncodingBitRate(8_000_000);
            recorder.setOutputFile(f.getFileDescriptor());
            recorder.prepare();
            surface = recorder.getSurface();
            recorder.start();
        } catch (IOException | RuntimeException e) {
            recorder.release();
            if (f != null) f.close();
            c.getContentResolver().delete(uri, null, null);
            throw e instanceof IOException ? (IOException) e : new IOException("recorder: " + e.getMessage(), e);
        }
        file = f;
    }
    void frame(ThermalView v) {
        if (failed) return;
        try {
            Canvas c = surface.lockHardwareCanvas();
            try { c.drawColor(0xFF101014); v.drawScene(c, width, height); } finally { surface.unlockCanvasAndPost(c); }
        } catch (RuntimeException e) { failed = true; }
    }
    String elapsed() {
        long s = (SystemClock.elapsedRealtime() - started) / 1000;
        return String.format(Locale.US, "%d:%02d", s / 60, s % 60);
    }
    /** Returns true if a playable file was saved; otherwise the empty file is removed. */
    boolean finish() {
        boolean ok = true;
        try { recorder.stop(); } catch (RuntimeException e) { ok = false; }
        recorder.release();
        surface.release();
        try { file.close(); } catch (IOException e) { ok = false; }
        if (ok) {
            ContentValues v = new ContentValues();
            v.put(MediaStore.Video.Media.IS_PENDING, 0);
            context.getContentResolver().update(uri, v, null, null);
        } else context.getContentResolver().delete(uri, null, null);
        return ok;
    }
}
