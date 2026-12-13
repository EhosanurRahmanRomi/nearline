package com.nearline.transfer;

import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.regex.Pattern;
import org.json.JSONObject;

final class Protocol {
    static final int PORT = 43871;
    static final int VERSION = 1;
    static final int IDLE_MS = 45_000;
    static final int BUFFER = 256 * 1024;
    private static final int MAX_FRAME = 16 * 1024;
    private static final Pattern BAD_CHAR = Pattern.compile("[\\\\/:*?\"<>|\\p{Cntrl}]");
    private static final Pattern RESERVED = Pattern.compile("CON|PRN|AUX|NUL|CONIN\\$|CONOUT\\$|(?:COM|LPT)[0-9¹²³]", Pattern.CASE_INSENSITIVE);

    interface Progress { void update(long bytes); }

    static JSONObject read(InputStream stream) throws Exception {
        DataInputStream input = new DataInputStream(stream);
        int length = input.readInt();
        if (length < 1 || length > MAX_FRAME) throw new IOException("The other device sent an invalid message.");
        byte[] data = new byte[length];
        input.readFully(data);
        return new JSONObject(new String(data, StandardCharsets.UTF_8));
    }

    static void write(OutputStream stream, JSONObject data) throws Exception {
        byte[] encoded = data.toString().getBytes(StandardCharsets.UTF_8);
        if (encoded.length > MAX_FRAME) throw new IOException("The transfer message is too large.");
        DataOutputStream output = new DataOutputStream(stream);
        output.writeInt(encoded.length);
        output.write(encoded);
        output.flush();
    }

    static void copy(InputStream input, OutputStream output, long bytes, Progress progress) throws IOException {
        byte[] buffer = new byte[BUFFER];
        long total = 0;
        long latest = android.os.SystemClock.elapsedRealtime();
        while (total < bytes) {
            int count = input.read(buffer, 0, (int)Math.min(buffer.length, bytes - total));
            if (count < 0) throw new EOFException("The connection ended before the file finished.");
            if (count == 0) continue;
            output.write(buffer, 0, count);
            total += count;
            long now = android.os.SystemClock.elapsedRealtime();
            if (total == bytes || now - latest >= 125) {
                progress.update(total);
                latest = now;
            }
        }
        output.flush();
    }

    static JSONObject reply(boolean okay) throws Exception { return new JSONObject().put("Ok", okay); }

    static void expectOkay(JSONObject reply) throws IOException {
        if (!reply.optBoolean("Ok")) throw new IOException(reply.optString("Error", "The other device could not accept the transfer."));
    }

    static String label(String value) {
        String result = value.replaceAll("[\\p{Cc}\\p{Cf}]", "").trim();
        if (result.isEmpty()) return "Nearby device";
        return result.length() > 64 ? result.substring(0, 64) : result;
    }

    static boolean acceptable(String name) {
        if (name.isEmpty() || name.length() > 255 || name.endsWith(".") || name.endsWith(" ") ||
            BAD_CHAR.matcher(name).find() || name.toLowerCase(Locale.ROOT).startsWith(".nearline-")) return false;
        return !RESERVED.matcher(name.split("\\.", 2)[0].trim()).matches();
    }

    static String cleanName(String original) {
        String candidate = BAD_CHAR.matcher(original).replaceAll("_").replaceAll("[. ]+$", "");
        if (candidate.length() > 255) candidate = limit(candidate, 255);
        if (acceptable(candidate)) return candidate;
        candidate = "File " + limit(candidate, 250);
        return acceptable(candidate) ? candidate : "Nearline file";
    }

    static String numberName(String name, int index) {
        int dot = name.lastIndexOf('.');
        String suffix = " (" + index + ")";
        String ext = dot > 0 ? name.substring(dot) : "";
        if (ext.length() >= 255 - suffix.length()) ext = "";
        return limit(name.substring(0, name.length() - ext.length()), 255 - suffix.length() - ext.length()) + suffix + ext;
    }

    private static String limit(String name, int length) {
        if (name.length() <= length) return name;
        int limit = Character.isHighSurrogate(name.charAt(length - 1)) ? length - 1 : length;
        return name.substring(0, limit);
    }
}
