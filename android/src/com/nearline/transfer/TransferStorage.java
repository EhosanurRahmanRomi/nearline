package com.nearline.transfer;

import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.Environment;
import android.provider.DocumentsContract;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.webkit.MimeTypeMap;
import java.io.Closeable;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;

final class TransferStorage {
    private static final String DEFAULT_LABEL = "Downloads / Nearline";
    private final ContentResolver resolver;
    private final File cache;
    private final Object folderCommit = new Object();
    private volatile Uri tree;

    TransferStorage(Context context, Uri tree) {
        resolver = context.getContentResolver();
        cache = context.getCacheDir();
        this.tree = tree;
    }

    void setTree(Uri value) { tree = value; }
    Uri tree() { return tree; }

    String folderLabel() {
        Uri current = tree;
        if (current == null) return DEFAULT_LABEL;
        try {
            String id = DocumentsContract.getTreeDocumentId(current);
            return id.startsWith("primary:") ? "Internal storage / " + id.substring(8) : id;
        } catch (IllegalArgumentException ignored) {
            return "Selected folder";
        }
    }

    Source source(Uri uri) throws Exception {
        String name = "Nearline file";
        long size = -1;
        try (Cursor entry = resolver.query(uri, new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}, null, null, null)) {
            if (entry != null && entry.moveToFirst()) {
                if (!entry.isNull(0)) name = entry.getString(0);
                if (!entry.isNull(1)) size = entry.getLong(1);
            }
        }
        name = Protocol.cleanName(name);
        InputStream input = resolver.openInputStream(uri);
        if (input == null) throw new IOException("Android couldn’t open the selected file.");
        if (size >= 0) return new Source(name, size, input, null);

        File spool = null;
        try (InputStream original = input) {
            spool = File.createTempFile("nearline-send-", ".part", cache);
            byte[] buffer = new byte[Protocol.BUFFER];
            try (OutputStream output = new FileOutputStream(spool)) {
                int count;
                while ((count = original.read(buffer)) != -1) {
                    if (Thread.currentThread().isInterrupted()) throw new IOException("File preparation stopped.");
                    output.write(buffer, 0, count);
                }
            }
            return new Source(name, spool.length(), new FileInputStream(spool), spool);
        } catch (Exception failure) {
            if (spool != null) spool.delete();
            throw failure;
        }
    }

    Destination destination(String name) throws Exception {
        Uri current = tree;
        if (current == null) {
            String ext = name.contains(".") ? name.substring(name.lastIndexOf('.') + 1).toLowerCase(Locale.ROOT) : "";
            String type = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
            ContentValues entry = new ContentValues();
            entry.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
            entry.put(MediaStore.MediaColumns.MIME_TYPE, type == null ? "application/octet-stream" : type);
            entry.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/Nearline");
            entry.put(MediaStore.MediaColumns.IS_PENDING, 1);
            Uri item = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, entry);
            if (item == null) throw new IOException("Android couldn’t create the download.");
            return new Destination(item, null, name);
        }
        Uri parent = DocumentsContract.buildDocumentUriUsingTree(current, DocumentsContract.getTreeDocumentId(current));
        Uri item = DocumentsContract.createDocument(resolver, parent, "application/octet-stream",
            ".nearline-" + UUID.randomUUID() + ".part");
        if (item == null) throw new IOException("Android couldn’t write to the selected folder.");
        return new Destination(item, current, name);
    }

    static final class Source implements Closeable {
        final String name;
        final long size;
        final InputStream input;
        final File spool;
        Source(String name, long size, InputStream input, File spool) {
            this.name = name;
            this.size = size;
            this.input = input;
            this.spool = spool;
        }
        @Override public void close() throws IOException {
            try { input.close(); }
            finally { if (spool != null) spool.delete(); }
        }
    }

    final class Destination implements AutoCloseable {
        private Uri item;
        private final Uri chosenTree;
        private final String name;
        private boolean committed;

        Destination(Uri item, Uri chosenTree, String name) { this.item = item; this.chosenTree = chosenTree; this.name = name; }

        OutputStream open() throws Exception {
            OutputStream stream = resolver.openOutputStream(item, "wt");
            if (stream == null) throw new IOException("Android couldn’t open the receive file.");
            return stream;
        }

        String commit() throws Exception {
            if (chosenTree == null) {
                ContentValues complete = new ContentValues();
                complete.put(MediaStore.MediaColumns.IS_PENDING, 0);
                if (resolver.update(item, complete, null, null) != 1) throw new IOException("Android couldn’t publish the download.");
            } else {
                synchronized (folderCommit) {
                    String available = unusedName(chosenTree, name);
                    Uri renamed = DocumentsContract.renameDocument(resolver, item, available);
                    if (renamed == null) throw new IOException("The selected folder couldn’t finalize the file.");
                    item = renamed;
                }
            }
            committed = true;
            try (Cursor entry = resolver.query(item, new String[]{OpenableColumns.DISPLAY_NAME}, null, null, null)) {
                if (entry != null && entry.moveToFirst() && !entry.isNull(0)) return entry.getString(0);
            } catch (RuntimeException ignored) { }
            return name;
        }

        @Override public void close() {
            if (committed) return;
            try {
                if (chosenTree == null) resolver.delete(item, null, null);
                else DocumentsContract.deleteDocument(resolver, item);
            } catch (Exception ignored) { }
        }
    }

    private String unusedName(Uri current, String name) throws IOException {
        Uri children = DocumentsContract.buildChildDocumentsUriUsingTree(current, DocumentsContract.getTreeDocumentId(current));
        Set<String> names = new HashSet<>();
        try (Cursor cursor = resolver.query(children, new String[]{DocumentsContract.Document.COLUMN_DISPLAY_NAME}, null, null, null)) {
            if (cursor == null) throw new IOException("The selected folder couldn’t list its files.");
            while (cursor.moveToNext()) {
                if (!cursor.isNull(0)) names.add(cursor.getString(0).toLowerCase(Locale.ROOT));
            }
        }
        if (!names.contains(name.toLowerCase(Locale.ROOT))) return name;
        for (int index = 1; index < 10_000; index++) {
            String candidate = Protocol.numberName(name, index);
            if (!names.contains(candidate.toLowerCase(Locale.ROOT))) return candidate;
        }
        throw new IOException("Too many files share this name in the receive folder.");
    }
}
