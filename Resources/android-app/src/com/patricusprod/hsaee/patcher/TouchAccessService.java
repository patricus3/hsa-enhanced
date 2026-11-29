package com.patricusprod.hsaee.patcher;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.accessibilityservice.GestureDescription;
import android.graphics.PixelFormat;
import android.graphics.Path;
import android.graphics.Rect;
import android.os.Handler;
import android.os.Looper;
import android.speech.tts.TextToSpeech;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;

public final class TouchAccessService extends AccessibilityService {
    private static final String GAME_PACKAGE = "com.blizzard.wtcg.hearthstone";
    private static final long DOUBLE_TAP_MS = 380;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private WindowManager windowManager;
    private TextView strip;
    private TextToSpeech speech;
    private boolean speechReady;
    private String pendingSpeech;
    private int focusIndex = -1;
    private boolean multiTouch;
    private float downX, downY;
    private long downAt, lastTapAt;
    private Runnable pendingTap;
    private String activePackage = "";

    @Override protected void onServiceConnected() {
        super.onServiceConnected();
        AccessibilityServiceInfo info = getServiceInfo();
        info.flags |= AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS | AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS;
        setServiceInfo(info);
        windowManager = (WindowManager) getSystemService(WINDOW_SERVICE);
        speech = new TextToSpeech(this, result -> {
            speechReady = result == TextToSpeech.SUCCESS;
            if (speechReady && speech != null) {
                speech.setLanguage(Locale.getDefault());
                if (pendingSpeech != null) { String message = pendingSpeech; pendingSpeech = null; say(message); }
            }
        });
        updateOverlay();
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        if (event == null) return;
        CharSequence packageName = event.getPackageName();
        String current = packageName == null ? "" : packageName.toString();
        if (!current.equals(activePackage)) {
            activePackage = current;
            focusIndex = -1;
            updateOverlay();
        }
    }

    private void updateOverlay() {
        if (windowManager == null) return;
        boolean show = GAME_PACKAGE.equals(activePackage);
        if (show && strip == null) {
            strip = new TextView(this);
            strip.setText("HSA\nSwipe to move\nTap to read\nDouble tap\nto activate");
            strip.setTextSize(12);
            strip.setTextColor(0xffffffff);
            strip.setGravity(Gravity.CENTER);
            strip.setPadding(dp(5), dp(8), dp(5), dp(8));
            strip.setBackgroundColor(0xdc152331);
            strip.setContentDescription("Hearthstone Access gesture strip");
            strip.setOnTouchListener(this::onTouch);
            WindowManager.LayoutParams params = new WindowManager.LayoutParams(
                    dp(78), dp(190),
                    WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                    WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE | WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL,
                    PixelFormat.TRANSLUCENT);
            params.gravity = Gravity.START | Gravity.CENTER_VERTICAL;
            try { windowManager.addView(strip, params); }
            catch (RuntimeException e) { strip = null; say("Could not show the gesture strip."); }
            if (strip != null) say("Touch navigation ready. Swipe on the left edge to explore visible controls.");
        } else if (!show && strip != null) {
            try { windowManager.removeView(strip); } catch (RuntimeException ignored) { }
            strip = null;
        }
    }

    private boolean onTouch(View view, MotionEvent event) {
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            downX = event.getX(); downY = event.getY(); downAt = System.currentTimeMillis(); multiTouch = false;
        } else if (action == MotionEvent.ACTION_POINTER_DOWN) {
            multiTouch = true;
        } else if (action == MotionEvent.ACTION_UP) {
            float dx = event.getX() - downX, dy = event.getY() - downY;
            long held = System.currentTimeMillis() - downAt;
            if (multiTouch) {
                cancelTap(); lastTapAt = 0; performGlobalAction(GLOBAL_ACTION_BACK); multiTouch = false;
            } else if (Math.max(Math.abs(dx), Math.abs(dy)) > dp(42)) {
                cancelTap(); lastTapAt = 0;
                boolean next = Math.abs(dy) >= Math.abs(dx) ? dy > 0 : dx > 0;
                moveFocus(next ? 1 : -1);
            } else if (held > 800) {
                cancelTap(); lastTapAt = 0;
                say("Swipe up or left to move backward. Swipe down or right to move forward. Tap to read. Double tap to activate. Two finger tap for Back.");
            } else {
                long now = System.currentTimeMillis();
                if (lastTapAt != 0 && now - lastTapAt <= DOUBLE_TAP_MS) {
                    cancelTap(); lastTapAt = 0; activateCurrent();
                } else {
                    lastTapAt = now;
                    pendingTap = () -> { pendingTap = null; lastTapAt = 0; readCurrent(); };
                    handler.postDelayed(pendingTap, DOUBLE_TAP_MS);
                }
            }
        }
        return true;
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }

    private List<AccessibilityNodeInfo> controls() {
        ArrayList<AccessibilityNodeInfo> result = new ArrayList<>();
        AccessibilityNodeInfo root = getRootInActiveWindow();
        if (root == null) return result;
        collect(root, result, 0);
        Collections.sort(result, Comparator.comparingInt((AccessibilityNodeInfo n) -> {
            Rect bounds = new Rect(); n.getBoundsInScreen(bounds); return bounds.top;
        }).thenComparingInt(n -> { Rect bounds = new Rect(); n.getBoundsInScreen(bounds); return bounds.left; }));
        return result;
    }

    private void collect(AccessibilityNodeInfo node, List<AccessibilityNodeInfo> output, int depth) {
        if (node == null || depth > 32) return;
        if (node.isVisibleToUser() && (node.isClickable() || node.isFocusable() || node.isCheckable())) output.add(AccessibilityNodeInfo.obtain(node));
        for (int i = 0; i < node.getChildCount(); i++) {
            AccessibilityNodeInfo child = node.getChild(i);
            if (child != null) { collect(child, output, depth + 1); child.recycle(); }
        }
    }

    private void moveFocus(int direction) {
        List<AccessibilityNodeInfo> items = controls();
        if (items.isEmpty()) { say("This game screen exposes no accessible controls to Android."); return; }
        focusIndex = (focusIndex + direction + items.size()) % items.size();
        AccessibilityNodeInfo selected = items.get(focusIndex);
        selected.performAction(AccessibilityNodeInfo.ACTION_ACCESSIBILITY_FOCUS);
        say(label(selected));
        recycle(items);
    }

    private AccessibilityNodeInfo current() {
        List<AccessibilityNodeInfo> items = controls();
        if (items.isEmpty()) return null;
        if (focusIndex < 0 || focusIndex >= items.size()) focusIndex = 0;
        AccessibilityNodeInfo selected = AccessibilityNodeInfo.obtain(items.get(focusIndex));
        recycle(items);
        return selected;
    }

    private void readCurrent() {
        AccessibilityNodeInfo selected = current();
        if (selected == null) { say("This game screen exposes no accessible controls to Android."); return; }
        say(label(selected)); selected.recycle();
    }

    private void activateCurrent() {
        AccessibilityNodeInfo selected = current();
        if (selected == null) { say("Swipe to a visible control first."); return; }
        String text = label(selected);
        boolean done = selected.performAction(AccessibilityNodeInfo.ACTION_CLICK);
        if (!done) {
            Rect bounds = new Rect();
            selected.getBoundsInScreen(bounds);
            if (!bounds.isEmpty()) {
                Path tap = new Path();
                tap.moveTo(bounds.exactCenterX(), bounds.exactCenterY());
                GestureDescription gesture = new GestureDescription.Builder()
                        .addStroke(new GestureDescription.StrokeDescription(tap, 0, 90)).build();
                done = dispatchGesture(gesture, null, handler);
            }
        }
        say(done ? text : text + ". Android could not activate this control.");
        selected.recycle();
    }

    private String label(AccessibilityNodeInfo node) {
        CharSequence text = node.getText();
        if (text == null || text.length() == 0) text = node.getContentDescription();
        if (text == null || text.length() == 0) text = node.getHintText();
        if (text == null || text.length() == 0) text = node.getViewIdResourceName();
        if (text == null || text.length() == 0) return "Unlabeled control";
        return text.toString().trim();
    }

    private void recycle(List<AccessibilityNodeInfo> nodes) { for (AccessibilityNodeInfo node : nodes) node.recycle(); }
    private void cancelTap() { if (pendingTap != null) handler.removeCallbacks(pendingTap); pendingTap = null; }
    private void say(String text) {
        if (!speechReady || speech == null) { pendingSpeech = text; return; }
        speech.speak(text, TextToSpeech.QUEUE_FLUSH, null, "hsa-mobile");
    }

    @Override public void onInterrupt() { }

    @Override public void onDestroy() {
        cancelTap();
        if (strip != null && windowManager != null) try { windowManager.removeView(strip); } catch (RuntimeException ignored) { }
        if (speech != null) { speech.stop(); speech.shutdown(); }
        super.onDestroy();
    }
}
