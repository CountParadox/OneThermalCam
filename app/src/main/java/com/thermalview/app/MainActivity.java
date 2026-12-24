package com.thermalview.app;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.hardware.display.DisplayManager;
import android.hardware.usb.*;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.text.InputType;
import android.view.*;
import android.widget.*;
import java.io.OutputStream;
import java.text.SimpleDateFormat;
import java.util.*;

public final class MainActivity extends Activity implements UsbCamera.Listener {
    private static final String PERMISSION = "com.thermalview.app.USB_PERMISSION";
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Object lock = new Object(); // guards everything used by the drawing pipeline below
    private final Renderer renderer = new Renderer();
    private ThermalMath math;
    private int[] raw;
    private float[] smoothed, temps, detail;
    private int w, h, paletteIndex;
    private boolean frozen, detailOn;
    private float alignX, alignY, alignZoom = 1;
    private byte[] jpeg;
    private final Aligner aligner = new Aligner();
    private int[] light; private int lightW, lightH;   // brightness from the ordinary camera
    private float slide, autoX, autoY;                 // distance slider, and automatic correction on top
    private boolean auto, fitNow, slideAcross, handAligning;
    private int autoTick, agree;
    private static final float SLIDE_RANGE = 0.12f;

    private SideSlider slider;
    private LinearLayout sliderBox;
    private TextView autoButton;
    private VideoSaver video;
    private View videoDot;
    private TextView videoLabel;
    private volatile int battery = -1;
    private Dialog paletteDialog, galleryDialog;
    private Gallery gallery;
    private ImageView latest;
    private LinearLayout root;
    private TextView message;
    private final Runnable hideMessage = () -> message.setVisibility(View.GONE);
    private boolean flipped, viewingItem;
    private int tilt = -1;
    private int[] edges = new int[4];
    private OrientationEventListener tiltSensor;
    private final DisplayManager.DisplayListener turned = new DisplayManager.DisplayListener() {
        @Override public void onDisplayAdded(int id) {}
        @Override public void onDisplayRemoved(int id) {}
        @Override public void onDisplayChanged(int id) { screenTurned(); }
    };

    private SharedPreferences prefs;
    private ThermalView view;
    private TextView status;
    private Button freezeButton, lockButton, detailButton, paletteButton;
    private final List<TextView> swatches = new ArrayList<>();
    private UsbManager usb;
    private UsbCamera camera;
    private Thread demo;
    private boolean started, askedPermission;
    private long fpsStart; private int fpsCount; private String fps = "";
    private final java.util.concurrent.atomic.AtomicBoolean pending = new java.util.concurrent.atomic.AtomicBoolean();

    private final BroadcastReceiver receiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            if (UsbManager.ACTION_USB_DEVICE_DETACHED.equals(i.getAction())) {
                UsbDevice d = i.getParcelableExtra(UsbManager.EXTRA_DEVICE);
                if (d != null && UsbCamera.matches(d)) { stopVideo(); stopCamera(); battery = -1; askedPermission = false; status.setText("Camera unplugged"); }
            } else if (PERMISSION.equals(i.getAction()) && !i.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false)) {
                status.setText("USB access was not allowed. Use More \u2192 Reconnect to try again.");
            } else connect();
        }
    };

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        prefs = getSharedPreferences("settings", 0);
        usb = getSystemService(UsbManager.class);
        paletteIndex = Math.min(prefs.getInt("palette", 0), Palettes.NAMES.length - 1);
        detailOn = prefs.getBoolean("detail", false);
        alignX = prefs.getFloat("ax", 0); alignY = prefs.getFloat("ay", 0); alignZoom = prefs.getFloat("az", 1);
        slide = prefs.getFloat("slide", 0); auto = prefs.getBoolean("auto", false); slideAcross = prefs.getBoolean("across", true);
        rebuildMath();
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        gallery = new Gallery(this);
        buildUi();
        tiltSensor = new OrientationEventListener(this) {
            @Override public void onOrientationChanged(int degrees) { tilt = degrees; screenTurned(); }
        };
        IntentFilter f = new IntentFilter(PERMISSION);
        f.addAction(UsbManager.ACTION_USB_DEVICE_ATTACHED);
        f.addAction(UsbManager.ACTION_USB_DEVICE_DETACHED);
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(receiver, f, Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(receiver, f);
    }
    @Override protected void onStart() { super.onStart(); started = true; viewingItem = false; getSystemService(DisplayManager.class).registerDisplayListener(turned, ui); tiltSensor.enable(); screenTurned(); refreshGallery(); connect(); }
    @Override protected void onNewIntent(Intent i) { super.onNewIntent(i); connect(); }
    @Override protected void onStop() { started = false; getSystemService(DisplayManager.class).unregisterDisplayListener(turned); tiltSensor.disable(); stopVideo(); stopDemo(); stopCamera();
        if (!viewingItem) { view.osd = true; view.invalidate(); } // back on next time, but not after a look at a photo
        super.onStop(); }
    @Override protected void onDestroy() { unregisterReceiver(receiver); if (galleryDialog != null) galleryDialog.dismiss(); gallery.close(); super.onDestroy(); }
    @Override public void onRequestPermissionsResult(int code, String[] p, int[] r) {
        if (r.length > 0 && r[0] == PackageManager.PERMISSION_GRANTED) connect();
        else status.setText("Android needs the camera permission for this USB device");
    }

    // ---- connection
    private void connect() {
        if (!started || camera != null) return;
        UsbDevice found = null;
        for (UsbDevice d : usb.getDeviceList().values()) if (UsbCamera.matches(d)) found = d;
        if (found == null) { if (demo == null) status.setText("Plug in the FLIR One and switch it on"); return; }
        for (int i = 0; i < found.getInterfaceCount(); i++)
            if (found.getInterface(i).getInterfaceClass() == UsbConstants.USB_CLASS_VIDEO
                    && checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
                if (!askedPermission) { askedPermission = true; requestPermissions(new String[]{Manifest.permission.CAMERA}, 1); }
                return;
            }
        if (!usb.hasPermission(found)) {
            status.setText("Waiting for USB permission");
            Intent i = new Intent(PERMISSION).setPackage(getPackageName());
            int flags = Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0; // Android adds the answer to it
            usb.requestPermission(found, PendingIntent.getBroadcast(this, 0, i, flags));
            return;
        }
        stopDemo();
        camera = new UsbCamera(usb, found, this);
        camera.start();
    }
    private void stopCamera() { if (camera != null) { camera.shutdown(); camera = null; } }

    @Override public void onState(String message) { ui.post(() -> { if (camera != null) status.setText(message); }); }

    @Override public void onBattery(int percent) { battery = percent; }

    /** Turns the controls to face the user. The picture is turned back, so it still matches the scene. */
    private void screenTurned() {
        int screen = getWindowManager().getDefaultDisplay().getRotation();
        boolean f = Flip.decide(tilt, screen, flipped);
        if (f != flipped) {
            flipped = f;
            root.setRotation(f ? 180 : 0);
            applyEdges();
            if (paletteDialog != null) paletteDialog.dismiss();
            if (galleryDialog != null && galleryDialog.isShowing()) { galleryDialog.dismiss(); showGallery(); }
        }
        int turn = (360 - 90 * screen + (flipped ? 180 : 0)) % 360;
        if (turn != view.screenTurn) { view.screenTurn = turn; view.invalidate(); }
    }
    private void applyEdges() {
        if (flipped) root.setPadding(edges[2], edges[3], edges[0], edges[1]);
        else root.setPadding(edges[0], edges[1], edges[2], edges[3]);
    }
    /** Turns a dialog's contents the same way as the main screen. */
    private <D extends Dialog> D face(D d) {
        View content = ((ViewGroup) d.getWindow().getDecorView()).getChildAt(0);
        if (flipped && content != null) content.setRotation(180);
        return d;
    }

    // ---- frames (camera or demo thread)
    @Override public void onFrame(FrameParser.Frame f) {
        if (f.calibrating) { ui.post(() -> status.setText("Calibrating\u2026")); return; }
        synchronized (lock) {
            if (frozen) return;
            if (smoothed == null || smoothed.length != f.raw.length) {
                smoothed = new float[f.raw.length];
                for (int i = 0; i < smoothed.length; i++) smoothed[i] = f.raw[i];
            }
            // Average out sensor noise where the scene is still; follow real changes at once.
            for (int i = 0; i < smoothed.length; i++) {
                float d = f.raw[i] - smoothed[i];
                smoothed[i] += Math.abs(d) > 12 ? d : d * 0.5f;
            }
            w = f.width; h = f.height; raw = f.raw; jpeg = f.jpeg;
            if (detailOn) { decodeLight(); autoAlign(); buildDetail(); } else detail = null;
            render();
        }
        long now = SystemClock.elapsedRealtime();
        fpsCount++;
        if (now - fpsStart > 2000) {
            fps = String.format(Locale.getDefault(), "%.1f frames/s", fpsCount * 1000f / (now - fpsStart));
            fpsStart = now; fpsCount = 0;
        }
        publish(true);
    }
    private void render() { // call with lock held
        float[] t = new float[smoothed.length];
        for (int i = 0; i < t.length; i++) t[i] = math.celsius(Math.round(smoothed[i]));
        temps = t;
        renderer.render(t, w, h, Palettes.table(paletteIndex), detail);
    }
    private void publish(boolean live) {
        if (!pending.compareAndSet(false, true)) return; // screen is behind: skip, never queue up
        ui.post(() -> {
            pending.set(false);
            synchronized (lock) { if (temps != null) view.show(renderer, temps, w, h, Palettes.table(paletteIndex)); }
            if (video != null) video.frame(view);
            if (live) status.setText((video != null ? "\u25CF Recording " + video.elapsed() : demo != null ? "Demo  " + fps : "Live  " + fps)
                    + (battery >= 0 && demo == null ? "   Camera battery " + battery + "%" : ""));
        });
    }
    private void redraw() { synchronized (lock) { if (smoothed != null) render(); } publish(false); }
    private void rebuildMath() {
        ThermalMath m = new ThermalMath(prefs.getFloat("emissivity", 0.95f), prefs.getFloat("offset", 0));
        synchronized (lock) { math = m; }
    }

    private void decodeLight() { // call with lock held
        light = null;
        if (jpeg == null || jpeg.length == 0) return;
        BitmapFactory.Options o = new BitmapFactory.Options();
        o.inJustDecodeBounds = true;
        BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, o);
        o.inSampleSize = Math.max(1, Integer.highestOneBit(Math.max(1, o.outWidth / 640)));
        o.inJustDecodeBounds = false;
        Bitmap b = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length, o);
        if (b == null) return;
        lightW = b.getWidth(); lightH = b.getHeight();
        int[] px = new int[lightW * lightH];
        b.getPixels(px, 0, lightW, 0, 0, lightW, lightH);
        b.recycle();
        for (int i = 0; i < px.length; i++) px[i] = (px[i] >> 16 & 255) + 2 * (px[i] >> 8 & 255) + (px[i] & 255) >> 2;
        light = px;
    }

    // The slider runs along one side of the sensor; "across" is sideways on an upright phone.
    private float slideX() { return slideAcross ? 0 : slide * SLIDE_RANGE; }
    private float slideY() { return slideAcross ? slide * SLIDE_RANGE : 0; }

    /** Folds the automatic correction into the slider and the hand alignment, so nothing jumps. Lock held. */
    private void keepAuto() {
        float along = slideAcross ? autoY : autoX;
        float s = Math.max(-1, Math.min(1, slide + along / SLIDE_RANGE));
        float moved = (s - slide) * SLIDE_RANGE;
        slide = s;
        alignX += autoX - (slideAcross ? 0 : moved);
        alignY += autoY - (slideAcross ? moved : 0);
        autoX = autoY = 0;
        prefs.edit().putFloat("ax", alignX).putFloat("ay", alignY).apply();
    }

    /** Matches edges between the two cameras. When it is not sure it leaves things as they are. Lock held. */
    private void autoAlign() {
        if (light == null || handAligning) return;
        if (fitNow) {
            fitNow = false;
            boolean ok = aligner.load(smoothedTemps(), w, h, light, lightW, lightH) && aligner.fit();
            if (ok) {
                autoX = autoY = 0;
                alignZoom = aligner.zoom; alignX = aligner.x - slideX(); alignY = aligner.y - slideY();
                prefs.edit().putFloat("ax", alignX).putFloat("ay", alignY).putFloat("az", alignZoom).apply();
            }
            ui.post(() -> toast(ok ? "Detail lined up" : "Couldn't line it up. Aim at something with clear warm and cold edges."));
        } else if (auto && autoTick++ % 3 == 0) {
            float bx = alignX + slideX(), by = alignY + slideY();
            if (!aligner.load(smoothedTemps(), w, h, light, lightW, lightH) || !aligner.track(bx, by, alignZoom)) { agree = 0; return; }
            float dx = aligner.x - bx - autoX, dy = aligner.y - by - autoY;
            // A big jump must show up three times running before it is believed.
            if (Math.hypot(dx * 160, dy * 120) > 3 && ++agree < 3) return;
            agree = 0;
            autoX += dx * 0.4f; autoY += dy * 0.4f;
            float shown = slide + (slideAcross ? autoY : autoX) / SLIDE_RANGE;
            ui.post(() -> { if (auto) slider.setValue(shown); });
        }
    }
    private float[] smoothedTemps() {
        float[] t = new float[smoothed.length];
        for (int i = 0; i < t.length; i++) t[i] = smoothed[i] * 0.025f; // about 0.025 C per count; exact scale is not important
        return t;
    }

    /** Fine edges from the ordinary camera, to sharpen the thermal picture. Lock held. */
    private void buildDetail() {
        detail = null;
        if (!detailOn || light == null) return;
        int bw = lightW, bh = lightH;
        int[] px = light;
        float ax = alignX + autoX + slideX(), ay = alignY + autoY + slideY();
        float[] out = new float[Renderer.W * Renderer.H];
        for (int y = 0; y < Renderer.H; y++) {
            int sy = (int) (((y + 0.5f) / Renderer.H - 0.5f - ay) / alignZoom * bh + bh / 2f);
            if (sy < 2 || sy >= bh - 2) continue;
            for (int x = 0; x < Renderer.W; x++) {
                int sx = (int) (((x + 0.5f) / Renderer.W - 0.5f - ax) / alignZoom * bw + bw / 2f);
                if (sx < 2 || sx >= bw - 2) continue;
                int i = sy * bw + sx;
                float e = px[i] - (px[i - 2] + px[i + 2] + px[i - 2 * bw] + px[i + 2 * bw]) / 4f;
                out[y * Renderer.W + x] = Math.abs(e) < 3 ? 0 : Math.max(-90, Math.min(90, e * 2.5f));
            }
        }
        detail = out;
    }

    // ---- gallery
    /** Puts the newest photo or video on the Gallery button, and updates the grid if it is open. */
    private void refreshGallery() {
        gallery.load(items -> {
            if (items.isEmpty()) { latest.setTag(null); latest.setImageDrawable(null); }
            else gallery.show(latest, items.get(0));
            if (galleryDialog != null && galleryDialog.isShowing()) fillGallery(items);
        });
    }
    private void showGallery() {
        if (galleryDialog != null && galleryDialog.isShowing()) return;
        galleryDialog = new Dialog(this, android.R.style.Theme_Material_NoActionBar);
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setBackgroundColor(0xFF101014);
        col.setPadding(root.getPaddingLeft(), root.getPaddingTop(), root.getPaddingRight(), root.getPaddingBottom());
        LinearLayout top = new LinearLayout(this);
        top.setGravity(Gravity.CENTER_VERTICAL);
        TextView title = new TextView(this);
        title.setText("Gallery"); title.setTextSize(20); title.setTextColor(Color.WHITE); title.setPadding(dp(16), 0, 0, 0);
        top.addView(title, new LinearLayout.LayoutParams(0, -2, 1));
        Dialog d = galleryDialog;
        Button close = new Button(this, null, android.R.attr.borderlessButtonStyle);
        close.setText("Close"); close.setAllCaps(false); close.setTextColor(0xFFFF9A3C);
        close.setOnClickListener(v -> d.dismiss());
        top.addView(close);
        col.addView(top, new LinearLayout.LayoutParams(-1, dp(56)));
        FrameLayout body = new FrameLayout(this);
        GridView grid = new GridView(this);
        grid.setId(android.R.id.list);
        grid.setColumnWidth(dp(112)); grid.setNumColumns(GridView.AUTO_FIT); grid.setStretchMode(GridView.STRETCH_COLUMN_WIDTH);
        grid.setHorizontalSpacing(dp(3)); grid.setVerticalSpacing(dp(3));
        grid.setOnItemClickListener((parent, v, i, id) -> {
            viewingItem = gallery.open((Gallery.Item) parent.getItemAtPosition(i));
            if (!viewingItem) { d.dismiss(); toast("No app on this phone can open it"); }
        });
        body.addView(grid);
        TextView empty = new TextView(this);
        empty.setText("Photos and videos you take will show up here."); empty.setTextColor(0xFFB0B0B8);
        empty.setGravity(Gravity.CENTER); empty.setVisibility(View.GONE);
        body.addView(empty);

        empty.setId(android.R.id.empty);
        col.addView(body, new LinearLayout.LayoutParams(-1, 0, 1));
        d.setContentView(col);
        Window win = d.getWindow();
        win.setLayout(-1, -1);
        if (Build.VERSION.SDK_INT >= 30) win.setDecorFitsSystemWindows(false);
        d.show();
        face(d);
        refreshGallery();
    }
    private void fillGallery(List<Gallery.Item> items) {
        GridView grid = galleryDialog.findViewById(android.R.id.list);
        android.os.Parcelable place = grid.onSaveInstanceState();
        grid.setAdapter(gallery.adapter(items, dp(3)));
        grid.onRestoreInstanceState(place);
        galleryDialog.findViewById(android.R.id.empty).setVisibility(items.isEmpty() ? View.VISIBLE : View.GONE);
    }

    // ---- video
    private void toggleVideo() {
        if (video != null) { stopVideo(); return; }
        if (!view.hasPicture()) { toast("No picture yet"); return; }
        try { video = new VideoSaver(this, view.turn() % 180 != 0, view.osd); video.frame(view); }
        catch (java.io.IOException e) { toast("Could not record: " + e.getMessage()); }
        paintVideo();
    }
    private void stopVideo() {
        if (video == null) return;
        video.frame(view); // holds the last picture to the end
        boolean ok = video.finish();
        video = null;
        paintVideo();
        status.setText(frozen ? "Frozen" : "");
        toast(ok ? "Saved to Movies/ThermalView" : "The video could not be saved");
        refreshGallery();
    }
    private void paintVideo() {
        GradientDrawable g = new GradientDrawable();
        g.setColor(0xFFE53935); g.setCornerRadius(dp(video != null ? 7 : 30));
        videoDot.setBackground(g);
        FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) videoDot.getLayoutParams();
        lp.width = lp.height = dp(video != null ? 30 : 56);
        videoDot.setLayoutParams(lp);
        videoLabel.setText(video != null ? "Stop" : "Video");
    }

    // ---- demo
    private void startDemo() {
        if (camera != null) { toast("The camera is already connected"); return; }
        if (demo != null) { stopDemo(); status.setText("Demo stopped"); return; }
        demo = new Thread(() -> {
            Random r = new Random();
            for (int n = 0; !Thread.currentThread().isInterrupted(); n++) {
                FrameParser.Frame f = new FrameParser.Frame();
                f.width = 160; f.height = 120; f.raw = new int[160 * 120];
                double cx = 80 + 40 * Math.sin(n * 0.05), cy = 60 + 25 * Math.cos(n * 0.07);
                for (int y = 0; y < 120; y++) for (int x = 0; x < 160; x++) {
                    double a = Math.hypot(x - cx, y - cy), c = Math.hypot(x - 125, y - 30);
                    f.raw[y * 160 + x] = (int) (2980 + y * 0.4 + 420 * Math.exp(-a * a / 350) - 160 * Math.exp(-c * c / 200) + r.nextGaussian() * 2);
                }
                onFrame(f);
                try { Thread.sleep(111); } catch (InterruptedException e) { return; }
            }
        }, "demo");
        demo.start();
    }
    private void stopDemo() { if (demo != null) { demo.interrupt(); demo = null; } }

    // ---- screen
    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }

    private void buildUi() {
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(0xFF101014);
        root.setOnApplyWindowInsetsListener((v, in) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                Insets i = in.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                edges = new int[]{i.left, i.top, i.right, i.bottom};
            } else edges = new int[]{in.getSystemWindowInsetLeft(), in.getSystemWindowInsetTop(),
                    in.getSystemWindowInsetRight(), in.getSystemWindowInsetBottom()};
            applyEdges();
            return in;
        });
        status = new TextView(this);
        status.setPadding(dp(14), dp(8), dp(14), dp(8));
        status.setTextColor(0xFFD0D0D8);
        root.addView(status);

        view = new ThermalView(this);
        view.rotation = prefs.getInt("rotation", 90);
        view.fahrenheit = prefs.getBoolean("fahrenheit", false);
        view.showExtremes = prefs.getBoolean("extremes", true);
        view.alignListener = (dx, dy, zoom) -> {
            synchronized (lock) {
                alignX += dx; alignY += dy; alignZoom = Math.max(0.5f, Math.min(3, alignZoom * zoom));
                if (frozen) buildDetail();
            }
            if (frozen) redraw();
        };
        FrameLayout stage = new FrameLayout(this);
        stage.addView(view);
        sliderBox = new LinearLayout(this);
        sliderBox.setOrientation(LinearLayout.VERTICAL);
        sliderBox.setGravity(Gravity.CENTER_HORIZONTAL);
        slider = new SideSlider(this);
        slider.setValue(slide);
        slider.listener = (v, done) -> {
            synchronized (lock) { if (auto) keepAuto(); auto = false; slide = v; buildDetail(); }
            if (done) prefs.edit().putFloat("slide", v).putBoolean("auto", false).apply();
            labels();
            if (frozen) redraw();
        };
        sliderBox.addView(slider, new LinearLayout.LayoutParams(dp(52), 0, 1));
        autoButton = new TextView(this);
        autoButton.setText("Auto"); autoButton.setGravity(Gravity.CENTER); autoButton.setTextSize(13);
        autoButton.setOnClickListener(v -> {
            synchronized (lock) {
                auto = !auto; agree = 0;
                if (!auto) keepAuto();
            }
            prefs.edit().putBoolean("auto", auto).putFloat("slide", slide).apply();
            labels();
        });
        sliderBox.addView(autoButton, new LinearLayout.LayoutParams(dp(52), dp(40)));
        FrameLayout.LayoutParams sp = new FrameLayout.LayoutParams(dp(56), dp(300), Gravity.END | Gravity.CENTER_VERTICAL);
        sp.rightMargin = dp(4);
        stage.addView(sliderBox, sp);
        message = new TextView(this);
        message.setTextColor(Color.WHITE); message.setTextSize(15); message.setGravity(Gravity.CENTER);
        message.setPadding(dp(16), dp(10), dp(16), dp(10));
        GradientDrawable mb = new GradientDrawable();
        mb.setColor(0xE0202028); mb.setCornerRadius(dp(16));
        message.setBackground(mb);
        message.setVisibility(View.GONE);
        FrameLayout.LayoutParams mp = new FrameLayout.LayoutParams(-2, -2, Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        mp.setMargins(dp(24), dp(16), dp(24), 0);
        stage.addView(message, mp);
        root.addView(stage, new LinearLayout.LayoutParams(-1, 0, 1));

        LinearLayout bar = new LinearLayout(this);
        bar.setPadding(dp(4), dp(4), dp(4), 0);
        paletteButton = button(bar, "", v -> showPalettes());
        freezeButton = button(bar, "Freeze", v -> { synchronized (lock) { frozen = !frozen; } labels(); if (frozen && video == null) status.setText("Frozen"); });
        lockButton = button(bar, "Lock range", v -> {
            synchronized (lock) { renderer.locked = !renderer.locked; }
            labels();
            toast(renderer.locked ? "Colours locked to " + view.format(renderer.lo) + " \u2013 " + view.format(renderer.hi) + ". They won't shift as the scene changes."
                    : "Colours adjust to the scene again");
        });
        detailButton = button(bar, "Detail", v -> {
            synchronized (lock) { detailOn = !detailOn; if (detailOn) decodeLight(); buildDetail(); }
            prefs.edit().putBoolean("detail", detailOn).apply();
            labels(); redraw();
        });
        button(bar, "More", this::showMenu);
        root.addView(bar);

        LinearLayout big = new LinearLayout(this);
        big.setGravity(Gravity.CENTER);
        big.setPadding(0, dp(4), 0, dp(10));
        FrameLayout ring = (FrameLayout) ((LinearLayout) bigButton(big, "Gallery", 0xFF2A2A33, v -> showGallery()).getParent()).getChildAt(0);
        latest = new ImageView(this);
        latest.setScaleType(ImageView.ScaleType.CENTER_CROP);
        latest.setClipToOutline(true);
        latest.setOutlineProvider(new ViewOutlineProvider() {
            @Override public void getOutline(View v, Outline o) { o.setOval(0, 0, v.getWidth(), v.getHeight()); }
        });
        ring.addView(latest, new FrameLayout.LayoutParams(dp(60), dp(60), Gravity.CENTER));
        bigButton(big, "Photo", 0xFFFFFFFF, v -> savePhoto());
        videoLabel = bigButton(big, "Video", 0xFFE53935, v -> toggleVideo());
        videoDot = ((FrameLayout) ((LinearLayout) videoLabel.getParent()).getChildAt(0)).getChildAt(0);
        root.addView(big);
        labels();
        setContentView(root);
    }
    private Button button(LinearLayout bar, String label, View.OnClickListener l) {
        Button b = new Button(this, null, android.R.attr.borderlessButtonStyle);
        b.setText(label); b.setAllCaps(false); b.setTextSize(13); b.setTextColor(Color.WHITE);
        b.setPadding(0, 0, 0, 0); b.setMinWidth(0); b.setMinimumWidth(0); b.setMaxLines(2);
        b.setOnClickListener(l);
        bar.addView(b, new LinearLayout.LayoutParams(0, dp(52), 1));
        return b;
    }
    /** A large ringed round button with a caption; returns the caption. */
    private TextView bigButton(LinearLayout row, String label, int color, View.OnClickListener l) {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL); box.setGravity(Gravity.CENTER);
        FrameLayout ring = new FrameLayout(this);
        GradientDrawable r = new GradientDrawable();
        r.setShape(GradientDrawable.OVAL); r.setStroke(dp(4), Color.WHITE);
        ring.setBackground(r);
        View dot = new View(this);
        GradientDrawable g = new GradientDrawable();
        g.setColor(color); g.setCornerRadius(dp(30));
        dot.setBackground(g);
        ring.addView(dot, new FrameLayout.LayoutParams(dp(56), dp(56), Gravity.CENTER));
        box.addView(ring, new LinearLayout.LayoutParams(dp(72), dp(72)));
        TextView t = new TextView(this);
        t.setText(label); t.setTextColor(Color.WHITE); t.setTextSize(14); t.setGravity(Gravity.CENTER);
        box.addView(t);
        box.setOnClickListener(l);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-2, -2);
        lp.setMargins(dp(16), 0, dp(16), 0);
        row.addView(box, lp);
        return t;
    }

    /** Palettes in a panel at the bottom. It stays open so each choice shows on the live picture. */
    private void showPalettes() {
        if (paletteDialog != null && paletteDialog.isShowing()) return;
        paletteDialog = new Dialog(this, android.R.style.Theme_Material_Dialog_NoActionBar);
        swatches.clear();
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setPadding(dp(8), dp(12), dp(8), dp(12));
        LinearLayout row = null;
        int columns = 4;
        for (int i = 0; i < Palettes.NAMES.length || i % columns != 0; i++) {
            if (i % columns == 0) { row = new LinearLayout(this); col.addView(row); }
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, dp(52), 1);
            lp.setMargins(dp(4), dp(4), dp(4), dp(4));
            if (i >= Palettes.NAMES.length) { row.addView(new View(this), lp); continue; }
            final int index = i;
            TextView t = new TextView(this);
            t.setText(Palettes.NAMES[i]); t.setTextColor(Color.WHITE); t.setTextSize(13);
            t.setShadowLayer(dp(3), 0, 0, Color.BLACK); t.setGravity(Gravity.CENTER);
            t.setOnClickListener(v -> choosePalette(index));
            row.addView(t, lp);
            swatches.add(t);
        }
        paintSwatches();
        paletteDialog.setContentView(col);
        Window win = paletteDialog.getWindow();
        win.setLayout(-1, -2);
        win.setGravity(flipped ? Gravity.TOP : Gravity.BOTTOM);
        win.clearFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
        GradientDrawable g = new GradientDrawable();
        g.setColor(0xF01C1C22); g.setCornerRadius(dp(18));
        win.setBackgroundDrawable(g);
        paletteDialog.show();
        face(paletteDialog);
    }

    private void labels() {
        freezeButton.setTextColor(frozen ? 0xFFFF9A3C : Color.WHITE);
        paletteButton.setText(Palettes.NAMES[paletteIndex] + " \u25BE");
        sliderBox.setVisibility(detailOn ? View.VISIBLE : View.GONE);
        autoButton.setTextColor(auto ? Color.BLACK : Color.WHITE);
        GradientDrawable ab = new GradientDrawable();
        ab.setCornerRadius(dp(20)); ab.setColor(auto ? 0xFFFF9A3C : 0xA0000000);
        autoButton.setBackground(ab);
        lockButton.setText(renderer.locked ? "Range locked" : "Lock range");
        lockButton.setTextColor(renderer.locked ? 0xFFFF9A3C : Color.WHITE);
        detailButton.setTextColor(detailOn ? 0xFFFF9A3C : Color.WHITE);
    }
    private void choosePalette(int i) {
        synchronized (lock) { paletteIndex = i; }
        prefs.edit().putInt("palette", i).apply();
        paintSwatches(); labels(); redraw();
    }
    private void paintSwatches() {
        for (int i = 0; i < swatches.size(); i++) {
            int[] t = Palettes.table(i), c = new int[16];
            for (int k = 0; k < 16; k++) c[k] = t[k * 17];
            GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, c);
            g.setCornerRadius(dp(8));
            g.setStroke(dp(i == paletteIndex ? 3 : 1), i == paletteIndex ? Color.WHITE : 0xFF505058);
            swatches.get(i).setBackground(g);
        }
    }

    private void showMenu(View anchor) {
        String[] items = {view.osd ? "Turn off OSD" : "Turn on OSD", view.fahrenheit ? "Show \u00b0C" : "Show \u00b0F", view.showExtremes ? "Hide hot/cold markers" : "Show hot/cold markers",
            "Reset spots", "Set temperature range\u2026", "Emissivity and correction\u2026",
            view.aligning ? "Finish aligning" : "Align detail by hand (drag, pinch)", "Reconnect", demo != null ? "Stop demo" : "Demo without camera", "Camera information",
            "Rotate picture", "Fit detail automatically once", slideAcross ? "Slider moves detail up/down instead" : "Slider moves detail sideways instead"};
        face(new AlertDialog.Builder(this).setItems(items, (dialog, which) -> {
            switch (which - 1) { // the OSD switch comes first
                case 0: view.fahrenheit = !view.fahrenheit; prefs.edit().putBoolean("fahrenheit", view.fahrenheit).apply(); view.invalidate(); break;
                case 1: view.showExtremes = !view.showExtremes; prefs.edit().putBoolean("extremes", view.showExtremes).apply(); view.invalidate(); break;
                case 2: view.clearSpots(); break;
                case 3: rangeDialog(); break;
                case 4: correctionDialog(); break;
                case 5:
                    view.aligning = !view.aligning;
                    synchronized (lock) { handAligning = view.aligning; if (handAligning) { alignX += autoX; alignY += autoY; autoX = autoY = 0; } }
                    if (view.aligning) toast(detailOn ? "Drag or pinch to line up the outlines" : "Turn on Detail to see the outlines");
                    else prefs.edit().putFloat("ax", alignX).putFloat("ay", alignY).putFloat("az", alignZoom).apply();
                    break;
                case 6: stopDemo(); stopCamera(); connect(); break;
                case 7: startDemo(); break;
                case 9: view.rotation = (view.rotation + 90) % 360; prefs.edit().putInt("rotation", view.rotation).apply(); view.invalidate(); break;
                case 10:
                    if (!detailOn) toast("Turn on Detail first");
                    else if (frozen) toast("Unfreeze first");
                    else synchronized (lock) { fitNow = true; }
                    break;
                case 11:
                    synchronized (lock) { slideAcross = !slideAcross; buildDetail(); }
                    prefs.edit().putBoolean("across", slideAcross).apply();
                    redraw();
                    break;
                case -1:
                    view.osd = !view.osd;
                    view.invalidate();
                    if (video != null) video.frame(view);
                    if (!view.osd) toast("OSD off for the picture, photos and video until you next open the app");
                    break;
                default: information();
            }
        }).show());
    }
    private EditText field(LinearLayout box, String label, float value) {
        TextView t = new TextView(this); t.setText(label); box.addView(t);
        EditText e = new EditText(this);
        e.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL | InputType.TYPE_NUMBER_FLAG_SIGNED);
        e.setText(String.format(Locale.US, "%.2f", value));
        box.addView(e);
        return e;
    }
    private LinearLayout box() {
        LinearLayout l = new LinearLayout(this); l.setOrientation(LinearLayout.VERTICAL); l.setPadding(dp(24), dp(12), dp(24), 0); return l;
    }
    private static float number(EditText e) { return Float.parseFloat(e.getText().toString().trim().replace(',', '.')); }

    private void rangeDialog() {
        LinearLayout l = box();
        boolean f = view.fahrenheit;
        EditText a = field(l, "Lowest", f ? renderer.lo * 1.8f + 32 : renderer.lo), b = field(l, "Highest", f ? renderer.hi * 1.8f + 32 : renderer.hi);
        face(new AlertDialog.Builder(this).setTitle("Temperature range").setView(l).setNegativeButton("Cancel", null)
            .setPositiveButton("Lock to this", (d, x) -> {
                try {
                    float lo = number(a), hi = number(b);
                    if (f) { lo = (lo - 32) / 1.8f; hi = (hi - 32) / 1.8f; }
                    if (hi <= lo) { toast("Highest must be above lowest"); return; }
                    synchronized (lock) { renderer.lo = lo; renderer.hi = hi; renderer.locked = true; }
                    labels(); redraw();
                } catch (NumberFormatException e) { toast("Enter two numbers"); }
            }).show());
    }
    private void correctionDialog() {
        LinearLayout l = box();
        EditText e = field(l, "Emissivity (0.1 to 1; skin, wood and paint are about 0.95)", prefs.getFloat("emissivity", 0.95f));
        EditText o = field(l, "Correction in \u00b0C, added to every reading", prefs.getFloat("offset", 0));
        face(new AlertDialog.Builder(this).setTitle("Emissivity and correction").setView(l).setNegativeButton("Cancel", null)
            .setPositiveButton("Save", (d, x) -> {
                try {
                    float em = number(e), of = number(o);
                    if (!(em >= 0.1f && em <= 1)) { toast("Emissivity must be 0.1 to 1"); return; }
                    prefs.edit().putFloat("emissivity", em).putFloat("offset", of).apply();
                    rebuildMath(); redraw();
                } catch (NumberFormatException ex) { toast("Enter two numbers"); }
            }).show());
    }
    private void information() {
        StringBuilder s = new StringBuilder("Phone: " + Build.MODEL + ", Android " + Build.VERSION.RELEASE + "\n");
        synchronized (lock) {
            if (raw != null) {
                int lo = 65535, hi = 0;
                for (int v : raw) { lo = Math.min(lo, v); hi = Math.max(hi, v); }
                s.append("Sensor: ").append(w).append("x").append(h).append(", raw ").append(lo).append(" to ").append(hi).append("\n");
            }
        }
        s.append(camera == null ? "Camera not connected" : camera.report());
        String report = s.toString();
        face(new AlertDialog.Builder(this).setTitle("Camera information").setMessage(report).setPositiveButton("Close", null)
            .setNeutralButton("Copy", (d, x) -> getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("Thermal View", report))).show());
    }

    private void savePhoto() {
        if (!view.hasPicture()) { toast("No picture yet"); return; }
        Bitmap b = view.snapshot();
        new Thread(() -> {
            String message = "Saved to Pictures/ThermalView";
            Uri u = null;
            try {
                ContentValues v = new ContentValues();
                v.put(MediaStore.Images.Media.DISPLAY_NAME, "thermal_" + new SimpleDateFormat("yyyyMMdd_HHmmss_SSS", Locale.US).format(new Date()) + ".png");
                v.put(MediaStore.Images.Media.MIME_TYPE, "image/png");
                v.put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/ThermalView");
                v.put(MediaStore.Images.Media.IS_PENDING, 1);
                u = getContentResolver().insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, v);
                if (u == null) throw new java.io.IOException("storage unavailable");
                try (OutputStream o = getContentResolver().openOutputStream(u)) {
                    if (o == null || !b.compress(Bitmap.CompressFormat.PNG, 100, o)) throw new java.io.IOException("write failed");
                }
                v.clear(); v.put(MediaStore.Images.Media.IS_PENDING, 0);
                getContentResolver().update(u, v, null, null);
            } catch (Exception e) {
                if (u != null) getContentResolver().delete(u, null, null);
                message = "Could not save: " + e.getMessage();
            }
            String m = message;
            ui.post(() -> { toast(m); if (!isDestroyed()) refreshGallery(); });
        }).start();
    }
    private void toast(String s) {
        message.setText(s);
        message.setVisibility(View.VISIBLE);
        ui.removeCallbacks(hideMessage);
        ui.postDelayed(hideMessage, 3500);
    }
}
