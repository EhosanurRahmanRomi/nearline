package com.nearline.transfer;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.Editable;
import android.text.InputType;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import java.net.InetAddress;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class MainActivity extends Activity {
    private static final int CANVAS = 0xfff3f6fa, PAPER = Color.WHITE, INK = 0xff142238, NAVY = 0xff111e31;
    private static final int MUTED = 0xff526278, LINE = 0xffdee5ed, MINT = 0xffa8f2d2, TEAL = 0xff17644f;
    private static final int FILES = 10, FOLDER = 11;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService lifecycle = Executors.newSingleThreadExecutor();
    private final ExecutorService sender = Executors.newFixedThreadPool(3);
    private final List<TransferRow> rows = new ArrayList<>();
    private final List<Message> messages = new ArrayList<>();
    private final Runnable refresh = new Runnable() {
        @Override public void run() { updateDevices(); main.postDelayed(this, 750); }
    };
    private SharedPreferences preferences;
    private TransferStorage storage;
    private Identity identity;
    private LanService session;
    private List<LanService.Peer> visible = new ArrayList<>();
    private String device;
    private String selectedId;
    private LanService.Peer selected;
    private LanService.Peer pickerTarget;
    private boolean starting, picking, dead, textPage;
    private int generation, unread;
    private TextView ready, status, address, heading, subheading, transfersTab, textTab, notice, deviceCount, choose, connect, target;
    private TextView folder, sendText, textTarget;
    private LinearLayout devices, filesPanel, textPanel, activity, inbox;
    private EditText composer;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        preferences = getSharedPreferences("nearline", MODE_PRIVATE);
        String path = preferences.getString("folder", null);
        storage = new TransferStorage(getApplicationContext(), path == null ? null : Uri.parse(path));
        String setting = Settings.Global.getString(getContentResolver(), "device_name");
        device = Protocol.label(setting == null ? Build.MODEL : setting);
        build();
        setReadyState();
        main.post(refresh);
    }

    private void build() {
        LinearLayout root = vertical();
        root.setBackgroundColor(CANVAS);
        if (Build.VERSION.SDK_INT >= 30) getWindow().setDecorFitsSystemWindows(false);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            int top, bottom, left, right;
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets bars = insets.getInsets(WindowInsets.Type.systemBars());
                android.graphics.Insets keyboard = insets.getInsets(WindowInsets.Type.ime());
                top = bars.top; bottom = Math.max(bars.bottom, keyboard.bottom); left = bars.left; right = bars.right;
            } else {
                top = insets.getSystemWindowInsetTop(); bottom = insets.getSystemWindowInsetBottom();
                left = insets.getSystemWindowInsetLeft(); right = insets.getSystemWindowInsetRight();
            }
            v.setPadding(left, top, right, bottom);
            return insets;
        });
        setContentView(root);

        LinearLayout header = vertical();
        header.setBackgroundColor(NAVY);
        padding(header, 18, 13, 18, 11);
        root.addView(header);
        LinearLayout brand = horizontal();
        brand.setGravity(Gravity.CENTER_VERTICAL);
        header.addView(brand);
        ImageView logo = new ImageView(this);
        logo.setImageResource(R.drawable.nearline_icon);
        brand.addView(logo, new LinearLayout.LayoutParams(dp(42), dp(42)));
        LinearLayout branding = vertical();
        padding(branding, 9, 0, 8, 0);
        brand.addView(branding, new LinearLayout.LayoutParams(0, -2, 1));
        branding.addView(label("Nearline", 23, PAPER, true));
        address = label(device, 12, 0xffb5c7dc, false);
        branding.addView(address);
        ready = button("Ready", true, this::toggleReady);
        brand.addView(ready);
        LinearLayout nav = horizontal();
        padding(nav, 0, 11, 0, 0);
        header.addView(nav);
        transfersTab = tab("Transfers", () -> showText(false));
        textTab = tab("Share text", () -> showText(true));
        nav.addView(transfersTab, weight());
        LinearLayout.LayoutParams textNav = weight();
        textNav.setMarginStart(dp(8));
        nav.addView(textTab, textNav);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setClipToPadding(false);
        root.addView(scroll, new LinearLayout.LayoutParams(-1, 0, 1));
        LinearLayout body = vertical();
        padding(body, 16, 16, 16, 21);
        scroll.addView(body);
        LinearLayout title = horizontal();
        title.setGravity(Gravity.CENTER_VERTICAL);
        body.addView(title);
        heading = label("File transfers", 28, INK, true);
        title.addView(heading, weight());
        status = label("Offline", 12, MUTED, true);
        padding(status, 9, 5, 9, 5);
        title.addView(status);
        subheading = label("Send and receive directly over your Wi‑Fi.", 14, MUTED, false);
        add(body, subheading, 3);
        notice = label("", 13, 0xff783d1c, false);
        notice.setBackground(fill(0xfffff0dc, 9, 0xffecd3af));
        padding(notice, 10, 8, 10, 8);
        notice.setVisibility(View.GONE);
        add(body, notice, 10);

        LinearLayout deviceCard = card();
        add(body, deviceCard, 15);
        LinearLayout deviceHeading = horizontal();
        deviceHeading.setGravity(Gravity.CENTER_VERTICAL);
        deviceCard.addView(deviceHeading);
        deviceHeading.addView(label("Devices", 19, INK, true), weight());
        deviceCount = label("0 ready", 12, MUTED, true);
        deviceHeading.addView(deviceCount);
        devices = vertical();
        add(deviceCard, devices, 8);
        connect = button("Connect by IP", false, this::openConnect);
        addWrap(deviceCard, connect, 6);

        filesPanel = vertical();
        body.addView(filesPanel);
        LinearLayout fileCard = card();
        add(filesPanel, fileCard, 12);
        fileCard.addView(label("Send files", 19, INK, true));
        target = label("Turn on Ready on both devices to start.", 14, MUTED, false);
        add(fileCard, target, 5);
        choose = button("Choose files", true, this::openFiles);
        add(fileCard, choose, 10);

        LinearLayout folderCard = card();
        add(filesPanel, folderCard, 12);
        folderCard.addView(label("Receive folder", 19, INK, true));
        folder = label(storage.folderLabel(), 14, MUTED, false);
        add(folderCard, folder, 5);
        LinearLayout folderActions = horizontal();
        add(folderCard, folderActions, 8);
        folderActions.addView(button("Change folder", false, this::openFolderPicker), weight());
        LinearLayout.LayoutParams automatic = weight();
        automatic.setMarginStart(dp(7));
        folderActions.addView(button("Use Downloads", false, this::defaultFolder), automatic);

        LinearLayout activityCard = card();
        add(filesPanel, activityCard, 12);
        activityCard.addView(label("Transfer activity", 19, INK, true));
        activity = vertical();
        add(activityCard, activity, 5);
        renderActivity();

        textPanel = vertical();
        textPanel.setVisibility(View.GONE);
        body.addView(textPanel);
        LinearLayout composeCard = card();
        add(textPanel, composeCard, 12);
        composeCard.addView(label("Send a message", 19, INK, true));
        textTarget = label("", 14, MUTED, false);
        add(composeCard, textTarget, 5);
        composer = new EditText(this);
        composer.setTextColor(INK);
        composer.setHintTextColor(MUTED);
        composer.setHint("Type or paste text or a link");
        composer.setTextSize(15);
        composer.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        composer.setGravity(Gravity.TOP | Gravity.START);
        composer.setMinLines(3);
        composer.setMaxLines(7);
        composer.setBackground(fill(0xfff4f7fa, 9, LINE));
        padding(composer, 10, 9, 10, 9);
        add(composeCard, composer, 10);
        sendText = button("Send text", true, this::sendMessage);
        add(composeCard, sendText, 9);
        composer.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
            public void onTextChanged(CharSequence s, int start, int before, int count) { updateTarget(); }
            public void afterTextChanged(Editable s) { }
        });

        LinearLayout inboxCard = card();
        add(textPanel, inboxCard, 12);
        inboxCard.addView(label("Received text", 19, INK, true));
        inbox = vertical();
        add(inboxCard, inbox, 5);
        renderInbox();
        showText(false);
        root.requestApplyInsets();
    }

    private void toggleReady() {
        if (session != null) { offline(); return; }
        if (starting) return;
        showNotice("");
        int request = ++generation;
        starting = true;
        setReadyState();
        lifecycle.execute(() -> {
            try {
                if (identity == null) identity = new Identity();
                LanService opened = new LanService(getApplicationContext(), identity, device, storage, new LanService.Events() {
                    public LanService.Receiving file(String name, long size, String from) {
                        TransferRow[] row = new TransferRow[1];
                        main.post(() -> {
                            row[0] = new TransferRow(name, "From " + from, size);
                            addRow(row[0]);
                        });
                        return new LanService.Receiving() {
                            public void progress(long copied) { main.post(() -> row[0].advance(copied)); }
                            public void finish(String savedAs, String error) {
                                main.post(() -> row[0].finish(savedAs == null ? error : "Received" +
                                    (savedAs.equals(name) ? "" : " · Saved as " + savedAs), savedAs != null));
                            }
                        };
                    }
                    public void text(String from, String text) { main.post(() -> acceptMessage(from, text)); }
                });
                main.post(() -> {
                    if (dead || generation != request) {
                        if (lifecycle.isShutdown()) new Thread(opened::close, "Nearline cleanup").start();
                        else lifecycle.execute(opened::close);
                        return;
                    }
                    starting = false;
                    session = opened;
                    getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
                    setReadyState();
                });
            } catch (Exception failure) {
                android.util.Log.w("Nearline", "Could not go Ready", failure);
                main.post(() -> {
                    if (generation != request || dead) return;
                    starting = false;
                    showNotice("Couldn’t go Ready. " + LanService.explain(failure, "Check the Wi‑Fi connection."));
                    setReadyState();
                });
            }
        });
    }

    private void offline() {
        ++generation;
        starting = false;
        LanService current = session;
        session = null;
        selectedId = null;
        if (current != null) lifecycle.execute(current::close);
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setReadyState();
    }

    @Override protected void onStop() {
        super.onStop();
        if (!picking && (starting || session != null)) offline();
    }

    @Override protected void onDestroy() {
        offline();
        dead = true;
        main.removeCallbacks(refresh);
        sender.shutdownNow();
        lifecycle.shutdown();
        super.onDestroy();
    }

    private void setReadyState() {
        ready.setText(starting ? "Starting…" : session == null ? "Ready" : "Go offline");
        enabled(ready, !starting);
        status.setText(session == null ? "Offline" : "Ready");
        status.setTextColor(session == null ? MUTED : TEAL);
        status.setBackground(fill(session == null ? 0xffe7edf4 : 0xffdcf4ea, 20, Color.TRANSPARENT));
        address.setText(device + " · " + LanService.addressLabel());
        updateDevices();
    }

    private void updateDevices() {
        if (dead) return;
        List<LanService.Peer> snapshot = session == null ? new ArrayList<>() : session.peers();
        boolean changed = snapshot.size() != visible.size();
        if (!changed) {
            for (int i = 0; i < snapshot.size(); i++) {
                LanService.Peer a = snapshot.get(i), b = visible.get(i);
                if (!a.id.equals(b.id) || !a.name.equals(b.name) || !a.address.equals(b.address) || a.port != b.port) {
                    changed = true;
                    break;
                }
            }
        }
        visible = snapshot;
        String previous = selected == null ? "" : selected.id;
        selected = null;
        for (LanService.Peer peer : visible) {
            if (peer.id.equals(selectedId)) selected = peer;
        }
        if (selected == null && visible.size() == 1) selected = visible.get(0);
        if (changed || !previous.equals(selected == null ? "" : selected.id) || visible.isEmpty()) renderDevices();
        updateTarget();
    }

    private boolean lastEmptyReady;

    private void renderDevices() {
        boolean online = session != null;
        if (visible.isEmpty() && devices.getChildCount() == 1 && lastEmptyReady == online &&
            devices.getChildAt(0).getTag() == null) return;
        lastEmptyReady = online;
        devices.removeAllViews();
        deviceCount.setText(visible.size() + " ready");
        if (visible.isEmpty()) {
            TextView empty = label(online ? "Looking for ready devices…" : "Turn on Ready to find your devices.", 14, MUTED, false);
            padding(empty, 10, 8, 10, 8);
            empty.setBackground(fill(0xfff3f6fa, 8, Color.TRANSPARENT));
            devices.addView(empty);
            return;
        }
        for (LanService.Peer peer : visible) {
            boolean current = selected != null && selected.id.equals(peer.id);
            TextView entry = label(peer.name + "\n" + peer.address.getHostAddress(), 14, current ? TEAL : INK, true);
            entry.setTag(peer.id);
            entry.setSelected(current);
            entry.setBackground(ripple(current ? 0xffe4f7ef : 0xfff4f7fa, 8, current ? 0xffa4dbc6 : LINE));
            padding(entry, 10, 8, 10, 8);
            entry.setOnClickListener(view -> {
                selectedId = peer.id;
                updateDevices();
            });
            add(devices, entry, devices.getChildCount() == 0 ? 0 : 5);
        }
    }

    private void updateTarget() {
        if (choose == null) return;
        String destination = session == null ? "Turn on Ready on both devices to start." :
            visible.isEmpty() ? "Waiting for another device to go Ready." :
            selected == null ? "Choose a destination in Devices." : "Sending to " + selected.name;
        target.setText(destination);
        textTarget.setText(destination);
        enabled(connect, session != null);
        enabled(choose, selected != null);
        enabled(sendText, selected != null && composer.getText().toString().trim().length() > 0);
    }

    private void showText(boolean value) {
        textPage = value;
        if (value) unread = 0;
        heading.setText(value ? "Share text" : "File transfers");
        subheading.setText(value ? "Send a link, note, or other plain text." : "Send and receive directly over your Wi‑Fi.");
        filesPanel.setVisibility(value ? View.GONE : View.VISIBLE);
        textPanel.setVisibility(value ? View.VISIBLE : View.GONE);
        updateTabs();
        if (value) renderInbox();
    }

    private void updateTabs() {
        transfersTab.setBackground(ripple(textPage ? NAVY : 0xff21344c, 8, Color.TRANSPARENT));
        textTab.setBackground(ripple(textPage ? 0xff21344c : NAVY, 8, Color.TRANSPARENT));
        transfersTab.setSelected(!textPage);
        textTab.setSelected(textPage);
        textTab.setText(unread == 0 ? "Share text" : "Share text (" + unread + ")");
    }

    private void openConnect() {
        LanService current = session;
        if (current == null) return;
        EditText field = new EditText(this);
        field.setSingleLine(true);
        field.setInputType(InputType.TYPE_CLASS_PHONE);
        field.setHint("192.168.1.20");
        LinearLayout frame = vertical();
        padding(frame, 22, 0, 22, 1);
        frame.addView(field);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Connect by IP")
            .setMessage("Enter the other device’s IPv4 address shown in Nearline.")
            .setView(frame).setNegativeButton("Cancel", null).setPositiveButton("Connect", null).create();
        dialog.setOnShowListener(ignored -> dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            String input = field.getText().toString().trim();
            if (!input.matches("(?:[0-9]{1,3}\\.){3}[0-9]{1,3}") ||
                java.util.Arrays.stream(input.split("\\.")).anyMatch(part -> Integer.parseInt(part) > 255)) {
                field.setError("Enter an IPv4 address.");
                return;
            }
            dialog.dismiss();
            showNotice("");
            sender.execute(() -> {
                try {
                    LanService.Peer peer = current.connect(InetAddress.getByName(input));
                    main.post(() -> {
                        if (session != current) return;
                        selectedId = peer.id;
                        updateDevices();
                    });
                } catch (Exception failure) {
                    main.post(() -> { if (session == current) showNotice(LanService.explain(failure, "Couldn’t connect.")); });
                }
            });
        }));
        dialog.show();
    }

    private void openFiles() {
        if (selected == null) return;
        pickerTarget = selected;
        Intent picker = new Intent(Intent.ACTION_OPEN_DOCUMENT).setType("*/*").addCategory(Intent.CATEGORY_OPENABLE)
            .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        launchPicker(picker, FILES);
    }

    private void openFolderPicker() {
        Intent picker = new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE);
        picker.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION | Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);
        launchPicker(picker, FOLDER);
    }

    private void launchPicker(Intent picker, int kind) {
        try {
            picking = true;
            startActivityForResult(picker, kind);
        } catch (RuntimeException ex) {
            picking = false;
            showNotice("The Android file picker is unavailable.");
        }
    }

    private void defaultFolder() {
        Uri previous = storage.tree();
        storage.setTree(null);
        preferences.edit().remove("folder").apply();
        folder.setText(storage.folderLabel());
        releaseFolder(previous);
        showNotice("");
    }

    private void releaseFolder(Uri prior) {
        if (prior == null) return;
        try {
            for (android.content.UriPermission access : getContentResolver().getPersistedUriPermissions()) {
                if (!prior.equals(access.getUri())) continue;
                int flags = (access.isReadPermission() ? Intent.FLAG_GRANT_READ_URI_PERMISSION : 0) |
                    (access.isWritePermission() ? Intent.FLAG_GRANT_WRITE_URI_PERMISSION : 0);
                if (flags != 0) getContentResolver().releasePersistableUriPermission(prior, flags);
            }
        } catch (SecurityException ignored) { }
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        picking = false;
        if (result != RESULT_OK || data == null) return;
        if (request == FOLDER && data.getData() != null) {
            try {
                Uri uri = data.getData();
                int flags = data.getFlags() & (Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
                if ((flags & Intent.FLAG_GRANT_WRITE_URI_PERMISSION) == 0) throw new SecurityException();
                getContentResolver().takePersistableUriPermission(uri, flags);
                storage.setTree(uri);
                preferences.edit().putString("folder", uri.toString()).apply();
                folder.setText(storage.folderLabel());
                showNotice("");
            } catch (SecurityException failure) { showNotice("Android couldn’t grant write access to that folder."); }
            return;
        }
        if (request != FILES || session == null || pickerTarget == null) return;
        LanService current = session;
        LanService.Peer target = null;
        for (LanService.Peer peer : current.peers()) {
            if (peer.id.equals(pickerTarget.id)) target = peer;
        }
        if (target == null) { showNotice("That device went offline. Turn on Ready there and choose the files again."); return; }
        ClipData clip = data.getClipData();
        if (clip == null && data.getData() != null) sendFile(current, target, data.getData());
        else if (clip != null) {
            for (int i = 0; i < clip.getItemCount(); i++) {
                Uri uri = clip.getItemAt(i).getUri();
                if (uri != null) sendFile(current, target, uri);
            }
        }
    }

    private void sendFile(LanService current, LanService.Peer peer, Uri uri) {
        showNotice("");
        sender.execute(() -> {
            try (TransferStorage.Source source = storage.source(uri)) {
                TransferRow[] row = new TransferRow[1];
                main.post(() -> {
                    row[0] = new TransferRow(source.name, "To " + peer.name, source.size);
                    addRow(row[0]);
                });
                try {
                    String actual = current.sendFile(peer, source, count -> main.post(() -> row[0].advance(count)));
                    main.post(() -> row[0].finish(actual.equals(source.name) ? "Sent" : "Sent · Saved as " + actual, true));
                } catch (Exception failure) {
                    main.post(() -> row[0].finish(LanService.explain(failure, "Couldn’t send the file."), false));
                }
            } catch (Exception failure) { main.post(() -> showNotice(LanService.explain(failure, "Couldn’t read the file."))); }
        });
    }

    private void sendMessage() {
        if (session == null || selected == null) return;
        LanService current = session;
        LanService.Peer peer = selected;
        String content = composer.getText().toString();
        if (content.trim().isEmpty()) return;
        if (content.getBytes(StandardCharsets.UTF_8).length > LanService.TEXT_LIMIT) {
            showNotice("Share up to 32 KB of text at a time.");
            return;
        }
        showNotice("");
        sender.execute(() -> {
            try {
                current.sendText(peer, content);
                main.post(() -> {
                    if (composer.getText().toString().equals(content)) composer.setText("");
                    showNotice("Text sent to " + peer.name + ".");
                });
            } catch (Exception failure) { main.post(() -> showNotice(LanService.explain(failure, "Couldn’t send the text."))); }
        });
    }

    private void acceptMessage(String from, String content) {
        if (dead) return;
        messages.add(0, new Message(from, content));
        if (messages.size() > 24) messages.remove(messages.size() - 1);
        if (textPage) renderInbox();
        else { unread++; updateTabs(); }
    }

    private void renderInbox() {
        inbox.removeAllViews();
        if (messages.isEmpty()) inbox.addView(label("Links and notes from other devices appear here.", 14, MUTED, false));
        for (Message message : messages) {
            LinearLayout item = vertical();
            padding(item, 10, 8, 10, 8);
            item.setBackground(fill(0xfff4f7fa, 8, LINE));
            item.addView(label("From " + message.from, 12, TEAL, true));
            TextView body = label(message.content, 15, INK, false);
            body.setTextIsSelectable(true);
            add(item, body, 5);
            addWrap(item, button("Copy text", false, () -> {
                ClipboardManager clipboard = getSystemService(ClipboardManager.class);
                if (clipboard != null) clipboard.setPrimaryClip(ClipData.newPlainText("Nearline", message.content));
                showNotice("Text copied.");
            }), 5);
            add(inbox, item, 6);
        }
    }

    private void addRow(TransferRow row) {
        if (dead) return;
        rows.add(0, row);
        for (int i = rows.size() - 1; i >= 35; i--) if (rows.get(i).finished) rows.remove(i);
        renderActivity();
    }

    private void renderActivity() {
        activity.removeAllViews();
        if (rows.isEmpty()) activity.addView(label("Sent and received files will appear here.", 14, MUTED, false));
        for (TransferRow row : rows) {
            if (row.wrap.getParent() instanceof LinearLayout) ((LinearLayout) row.wrap.getParent()).removeView(row.wrap);
            add(activity, row.wrap, 6);
        }
    }

    private void showNotice(String content) {
        if (dead) return;
        notice.setText(content);
        notice.setVisibility(content.isEmpty() ? View.GONE : View.VISIBLE);
    }

    private final class TransferRow {
        final LinearLayout wrap = vertical();
        final TextView detail;
        final ProgressBar bar;
        final String direction;
        final long bytes;
        boolean finished;
        TransferRow(String file, String direction, long bytes) {
            this.direction = direction;
            this.bytes = bytes;
            padding(wrap, 9, 7, 9, 7);
            wrap.setBackground(fill(0xfff4f7fa, 8, LINE));
            wrap.addView(label(file, 14, INK, true));
            detail = label(direction + " · Preparing", 12, MUTED, false);
            add(wrap, detail, 3);
            bar = new ProgressBar(MainActivity.this, null, android.R.attr.progressBarStyleHorizontal);
            bar.setMax(100);
            bar.setProgressTintList(ColorStateList.valueOf(TEAL));
            add(wrap, bar, 4);
        }
        void advance(long copied) {
            if (finished) return;
            int percent = bytes == 0 ? 100 : (int)(100.0 * copied / bytes);
            detail.setText(direction + " · " + percent + "%");
            bar.setProgress(percent);
        }
        void finish(String result, boolean okay) {
            finished = true;
            detail.setText(direction + " · " + result);
            detail.setTextColor(okay ? TEAL : 0xff9c342b);
            bar.setVisibility(View.GONE);
        }
    }

    private static final class Message {
        final String from, content;
        Message(String from, String content) { this.from = from; this.content = content; }
    }

    private LinearLayout vertical() { LinearLayout view = new LinearLayout(this); view.setOrientation(LinearLayout.VERTICAL); return view; }
    private LinearLayout horizontal() { LinearLayout view = new LinearLayout(this); view.setOrientation(LinearLayout.HORIZONTAL); return view; }
    private LinearLayout.LayoutParams weight() { return new LinearLayout.LayoutParams(0, -2, 1); }
    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private void padding(View view, int left, int top, int right, int bottom) { view.setPadding(dp(left), dp(top), dp(right), dp(bottom)); }
    private void add(LinearLayout parent, View child, int top) { place(parent, child, top, -1); }
    private void addWrap(LinearLayout parent, View child, int top) { place(parent, child, top, -2); }
    private void place(LinearLayout parent, View child, int top, int width) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(width, -2);
        params.topMargin = dp(top);
        parent.addView(child, params);
    }
    private LinearLayout card() {
        LinearLayout box = vertical();
        box.setBackground(fill(PAPER, 14, LINE));
        padding(box, 13, 12, 13, 12);
        return box;
    }
    private TextView label(String value, int size, int color, boolean bold) {
        TextView text = new TextView(this);
        text.setText(value);
        text.setTextColor(color);
        text.setTextSize(size);
        if (bold) text.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        return text;
    }
    private TextView tab(String name, Runnable onClick) {
        TextView tab = button(name, false, onClick);
        tab.setTextColor(0xffd4f1e6);
        return tab;
    }
    private TextView button(String caption, boolean primary, Runnable onClick) {
        android.widget.Button button = new android.widget.Button(this);
        button.setText(caption);
        button.setAllCaps(false);
        button.setTextSize(14);
        button.setTextColor(primary ? 0xff103f31 : INK);
        button.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        button.setMinHeight(dp(44));
        button.setMinimumHeight(dp(44));
        button.setMinWidth(0);
        button.setMinimumWidth(0);
        button.setGravity(Gravity.CENTER);
        padding(button, 12, 6, 12, 6);
        button.setBackground(ripple(primary ? MINT : PAPER, 9, primary ? 0xff87dab6 : LINE));
        button.setOnClickListener(view -> onClick.run());
        return button;
    }
    private void enabled(View view, boolean value) { view.setEnabled(value); view.setAlpha(value ? 1f : 0.58f); }
    private GradientDrawable fill(int value, int radius, int stroke) {
        GradientDrawable object = new GradientDrawable();
        object.setColor(value);
        object.setCornerRadius(dp(radius));
        if (stroke != Color.TRANSPARENT) object.setStroke(dp(1), stroke);
        return object;
    }
    private RippleDrawable ripple(int value, int radius, int stroke) {
        return new RippleDrawable(ColorStateList.valueOf(0x24137958), fill(value, radius, stroke), null);
    }
}
