package com.rustpixel.deck.ui;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputType;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import com.rustpixel.deck.security.PinnedDeckClient;
import com.rustpixel.deck.security.SecurePairingStore;

import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Phone-as-a-second-screen viewer.
 *
 * <p>The phone pulls low-latency JPEG frames of one PC monitor over the pinned
 * deck HTTPS connection and sends taps, drags, scrolls and typed text back.
 * The PC must have Second screen turned on in Settings; it is off by default.</p>
 */
public final class SecondScreenActivity extends Activity {
    private static final int FRAME_QUALITY = 62;
    private static final long FRAME_INTERVAL_MS = 40L;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private volatile boolean running = true;
    private volatile int monitor = 0;
    private volatile int monitorCount = 1;
    private Thread streamThread;
    private boolean offDialogShown;

    private PinnedDeckClient client;
    private ScreenView screenView;
    private TextView statusView;
    private TextView displayButton;
    private String lastStatus = "";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        getWindow().setStatusBarColor(Color.BLACK);
        getWindow().setNavigationBarColor(Color.BLACK);
        getWindow().getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                        | View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_STABLE);

        SecurePairingStore store = new SecurePairingStore(this);
        if (!store.isPaired()) {
            Toast.makeText(this, "Pair with your PC first", Toast.LENGTH_LONG).show();
            finish();
            return;
        }
        client = new PinnedDeckClient(this, store);

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);

        screenView = new ScreenView(this);
        root.addView(screenView, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT));

        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setPadding(dp(8), dp(8), dp(8), dp(8));
        bar.setBackgroundColor(Color.argb(168, 8, 9, 12));
        bar.addView(barButton("Close", v -> finish()));
        displayButton = barButton("Display 1/1", v -> {
            monitor = (monitor + 1) % Math.max(1, monitorCount);
            updateDisplayLabel();
        });
        bar.addView(displayButton);
        View spacer = new View(this);
        bar.addView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));
        bar.addView(barButton("Fit", v -> {
            screenView.fill = !screenView.fill;
            screenView.invalidate();
        }));
        bar.addView(barButton("Type", v -> askText()));
        root.addView(bar, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP));

        statusView = new TextView(this);
        statusView.setText("Connecting to your PC...");
        statusView.setTextSize(12.5f);
        statusView.setTextColor(Color.WHITE);
        statusView.setGravity(Gravity.CENTER);
        statusView.setPadding(dp(16), dp(8), dp(16), dp(8));
        GradientDrawable statusBg = new GradientDrawable();
        statusBg.setColor(Color.argb(190, 8, 9, 12));
        statusBg.setCornerRadius(dp(18));
        statusView.setBackground(statusBg);
        FrameLayout.LayoutParams slp = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        slp.bottomMargin = dp(28);
        root.addView(statusView, slp);

        setContentView(root);

        io.execute(() -> {
            try {
                int count = client.fetchScreenMonitorCount();
                ui.post(() -> {
                    monitorCount = count;
                    if (monitor >= monitorCount) monitor = 0;
                    updateDisplayLabel();
                });
            } catch (Exception ignored) { }
        });

        streamThread = new Thread(this::streamLoop, "second-screen-stream");
        streamThread.start();
    }

    private void updateDisplayLabel() {
        if (displayButton != null) {
            displayButton.setText("Display " + (monitor + 1) + "/" + Math.max(1, monitorCount));
        }
    }

    private void streamLoop() {
        while (running) {
            long started = SystemClock.elapsedRealtime();
            try {
                byte[] jpeg = client.fetchScreenFrame(monitor, FRAME_QUALITY);
                Bitmap bitmap = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length);
                if (bitmap != null) {
                    ui.post(() -> {
                        if (running) {
                            screenView.setFrame(bitmap);
                            hideStatus();
                        } else {
                            bitmap.recycle();
                        }
                    });
                }
            } catch (Exception ex) {
                String message = ex.getMessage() == null ? "Connection lost" : ex.getMessage();
                if (message.contains("HTTP 403")) {
                    ui.post(() -> showBlockedDialog(message));
                    return;
                }
                if (message.contains("HTTP 401")) {
                    ui.post(() -> {
                        Toast.makeText(this, "This phone was removed on the PC. Pair again.",
                                Toast.LENGTH_LONG).show();
                        finish();
                    });
                    return;
                }
                showStatus(message.startsWith("HTTP ") ? "Waiting for the PC..." : message);
                try {
                    Thread.sleep(1200L);
                } catch (InterruptedException ie) {
                    return;
                }
            }
            long spent = SystemClock.elapsedRealtime() - started;
            long wait = FRAME_INTERVAL_MS - spent;
            if (wait > 0) {
                try {
                    Thread.sleep(wait);
                } catch (InterruptedException ie) {
                    return;
                }
            }
        }
    }

    private void hideStatus() {
        if (statusView != null && statusView.getVisibility() == View.VISIBLE) {
            statusView.setVisibility(View.GONE);
            lastStatus = "";
        }
    }

    private void showStatus(String text) {
        ui.post(() -> {
            if (statusView == null || text == null) return;
            if (!text.equals(lastStatus)) {
                lastStatus = text;
                statusView.setText(text);
            }
            statusView.setVisibility(View.VISIBLE);
        });
    }

    private void showBlockedDialog(String message) {
        if (isFinishing() || offDialogShown) return;
        offDialogShown = true;
        String title = "Second screen is off";
        String detail;
        if (message.contains("second_screen_off")) {
            detail = "On your PC, open RustPixel, then Settings \u2192 Phone & Tools and turn on "
                    + "\"Second screen (phone as an extra display)\". Then open it again here.";
        } else {
            title = "PC Deck is not available";
            detail = errorDetail(message)
                    + "\n\nOn the PC, check that PC Deck is on and that the Wi-Fi network is set to Private.";
        }
        new AlertDialog.Builder(this)
                .setTitle(title)
                .setMessage(detail)
                .setPositiveButton("OK", (dialog, which) -> finish())
                .setCancelable(false)
                .show();
    }

    private String errorDetail(String message) {
        int brace = message.indexOf('{');
        if (brace >= 0) {
            try {
                return new org.json.JSONObject(message.substring(brace)).optString("error", message);
            } catch (Exception ignored) { }
        }
        return message;
    }

    private void askText() {
        EditText input = new EditText(this);
        input.setHint("Type on your PC...");
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        new AlertDialog.Builder(this)
                .setTitle("Send text to PC")
                .setView(input)
                .setPositiveButton("Send", (dialog, which) -> {
                    String text = input.getText().toString();
                    if (text.isEmpty()) return;
                    io.execute(() -> {
                        try {
                            client.sendScreenText(text);
                        } catch (Exception ex) {
                            runOnUiThread(() -> Toast.makeText(this,
                                    "Could not send text: " + ex.getMessage(), Toast.LENGTH_SHORT).show());
                        }
                    });
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private TextView barButton(String label, View.OnClickListener listener) {
        TextView view = new TextView(this);
        view.setText(label);
        view.setTextSize(12f);
        view.setTextColor(Color.WHITE);
        view.setGravity(Gravity.CENTER);
        view.setPadding(dp(10), dp(8), dp(10), dp(8));
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(Color.argb(58, 255, 255, 255));
        bg.setCornerRadius(dp(10));
        view.setBackground(bg);
        view.setOnClickListener(listener);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = dp(6);
        view.setLayoutParams(lp);
        return view;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    @Override
    protected void onDestroy() {
        running = false;
        if (streamThread != null) streamThread.interrupt();
        io.shutdownNow();
        if (screenView != null) screenView.release();
        super.onDestroy();
    }

    /** Draws the latest PC frame letterboxed or cropped, and turns touches into PC input. */
    private final class ScreenView extends View {
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.FILTER_BITMAP_FLAG);
        private final RectF destination = new RectF();
        private Bitmap frame;
        private volatile boolean fill = false;

        private float downX, downY;
        private long downAtMs;
        private boolean dragging;
        private boolean twoFingers;
        private boolean multiTouchSeen;
        private float lastScrollY;
        private float scrollAccum;
        private long lastMoveAtMs;

        ScreenView(Context context) {
            super(context);
            setBackgroundColor(Color.BLACK);
        }

        void setFrame(Bitmap bitmap) {
            Bitmap previous = frame;
            frame = bitmap;
            if (previous != null && previous != bitmap) previous.recycle();
            invalidate();
        }

        void release() {
            if (frame != null) {
                frame.recycle();
                frame = null;
            }
        }

        @Override
        protected void onDraw(Canvas canvas) {
            super.onDraw(canvas);
            Bitmap bitmap = frame;
            if (bitmap == null || bitmap.isRecycled()) return;
            float viewW = Math.max(1, getWidth());
            float viewH = Math.max(1, getHeight());
            float scale = fill
                    ? Math.max(viewW / bitmap.getWidth(), viewH / bitmap.getHeight())
                    : Math.min(viewW / bitmap.getWidth(), viewH / bitmap.getHeight());
            float drawW = bitmap.getWidth() * scale;
            float drawH = bitmap.getHeight() * scale;
            float left = (viewW - drawW) * 0.5f;
            float top = (viewH - drawH) * 0.5f;
            destination.set(left, top, left + drawW, top + drawH);
            canvas.drawBitmap(bitmap, null, destination, paint);
        }

        private float normalizedX(float x) {
            if (destination.width() <= 1f) return 0f;
            return Math.max(0f, Math.min(1f, (x - destination.left) / destination.width()));
        }

        private float normalizedY(float y) {
            if (destination.height() <= 1f) return 0f;
            return Math.max(0f, Math.min(1f, (y - destination.top) / destination.height()));
        }

        private void sendPoint(String action, float nx, float ny) {
            client.sendScreenUdp(action + "|" + String.format(Locale.US, "%.4f", nx)
                    + "|" + String.format(Locale.US, "%.4f", ny) + "|" + monitor);
        }

        private float averageY(MotionEvent event) {
            float total = 0f;
            for (int i = 0; i < event.getPointerCount(); i++) total += event.getY(i);
            return total / Math.max(1, event.getPointerCount());
        }

        @Override
        public boolean onTouchEvent(MotionEvent event) {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    downX = event.getX();
                    downY = event.getY();
                    downAtMs = SystemClock.elapsedRealtime();
                    dragging = false;
                    twoFingers = false;
                    multiTouchSeen = false;
                    sendPoint("move", normalizedX(downX), normalizedY(downY));
                    return true;
                case MotionEvent.ACTION_POINTER_DOWN:
                    multiTouchSeen = true;
                    if (event.getPointerCount() >= 2) {
                        twoFingers = true;
                        lastScrollY = averageY(event);
                        scrollAccum = 0f;
                    }
                    return true;
                case MotionEvent.ACTION_MOVE:
                    if (twoFingers && event.getPointerCount() >= 2) {
                        float y = averageY(event);
                        scrollAccum += lastScrollY - y;
                        lastScrollY = y;
                        float step = 42f * getResources().getDisplayMetrics().density;
                        int ticks = (int) (scrollAccum / step);
                        if (ticks != 0) {
                            scrollAccum -= ticks * step;
                            client.sendScreenUdp("scroll|" + (-ticks));
                        }
                        return true;
                    }
                    if (event.getPointerCount() == 1) {
                        float x = event.getX();
                        float y = event.getY();
                        float slop = 16f * getResources().getDisplayMetrics().density;
                        if (!dragging && Math.hypot(x - downX, y - downY) > slop) {
                            dragging = true;
                            sendPoint("down", normalizedX(downX), normalizedY(downY));
                        }
                        if (dragging) {
                            long now = SystemClock.elapsedRealtime();
                            if (now - lastMoveAtMs >= 16L) {
                                lastMoveAtMs = now;
                                sendPoint("move", normalizedX(x), normalizedY(y));
                            }
                        }
                    }
                    return true;
                case MotionEvent.ACTION_POINTER_UP:
                    if (event.getPointerCount() <= 2) twoFingers = false;
                    return true;
                case MotionEvent.ACTION_UP:
                    if (dragging) {
                        sendPoint("up", normalizedX(event.getX()), normalizedY(event.getY()));
                    } else if (!multiTouchSeen && SystemClock.elapsedRealtime() - downAtMs < 600L) {
                        sendPoint("tap", normalizedX(event.getX()), normalizedY(event.getY()));
                    }
                    dragging = false;
                    twoFingers = false;
                    return true;
                case MotionEvent.ACTION_CANCEL:
                    if (dragging) {
                        sendPoint("up", normalizedX(event.getX()), normalizedY(event.getY()));
                    }
                    dragging = false;
                    twoFingers = false;
                    multiTouchSeen = false;
                    return true;
                default:
                    return true;
            }
        }
    }
}
