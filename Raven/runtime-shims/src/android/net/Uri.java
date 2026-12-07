package android.net;

import android.os.Parcel;
import android.os.Parcelable;
import java.io.File;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

/** An immutable URI reference, split on demand: [scheme:][//authority]path[?query][#fragment]. */
public class Uri implements Parcelable, Comparable<Uri> {
    public static final Uri EMPTY = new Uri("");
    private final String text;
    private final String scheme, authority, path, query, fragment;

    private Uri(String text) {
        this.text = text;
        String rest = text;
        int hash = rest.indexOf('#');
        fragment = hash < 0 ? null : rest.substring(hash + 1);
        if (hash >= 0) rest = rest.substring(0, hash);
        int colon = rest.indexOf(':');
        int slash = rest.indexOf('/');
        scheme = colon > 0 && (slash < 0 || colon < slash) ? rest.substring(0, colon) : null;
        if (scheme != null) rest = rest.substring(colon + 1);
        if (scheme != null && !rest.startsWith("/")) {   // opaque, e.g. mailto:
            authority = null;
            path = null;
            query = null;
            return;
        }
        int mark = rest.indexOf('?');
        query = mark < 0 ? null : rest.substring(mark + 1);
        if (mark >= 0) rest = rest.substring(0, mark);
        if (rest.startsWith("//")) {
            int end = rest.indexOf('/', 2);
            authority = end < 0 ? rest.substring(2) : rest.substring(2, end);
            path = end < 0 ? "" : rest.substring(end);
        } else {
            authority = null;
            path = rest;
        }
    }

    public static Uri parse(String uriString) {
        if (uriString == null) throw new NullPointerException("uriString");
        return new Uri(uriString);
    }

    public static Uri fromFile(File file) { return new Uri("file://" + encode(file.getAbsolutePath(), "/")); }

    public static Uri fromParts(String scheme, String ssp, String fragment) {
        return new Uri(scheme + ":" + encode(ssp) + (fragment == null ? "" : "#" + encode(fragment)));
    }

    public static Uri withAppendedPath(Uri baseUri, String pathSegment) {
        return baseUri.buildUpon().appendEncodedPath(pathSegment).build();
    }

    public static String encode(String s) { return encode(s, null); }

    public static String encode(String s, String allow) {
        if (s == null) return null;
        StringBuilder out = new StringBuilder();
        for (byte b : s.getBytes(StandardCharsets.UTF_8)) {
            char c = (char) (b & 0xff);
            boolean plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || "_-!.~'()*".indexOf(c) >= 0 || (allow != null && allow.indexOf(c) >= 0);
            if (plain) out.append(c);
            else out.append('%').append(String.format("%02X", b & 0xff));
        }
        return out.toString();
    }

    public static String decode(String s) {
        if (s == null || s.indexOf('%') < 0) return s;
        java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
        for (int i = 0; i < s.length(); ) {
            if (s.charAt(i) == '%' && i + 2 < s.length()) {
                int high = Character.digit(s.charAt(i + 1), 16), low = Character.digit(s.charAt(i + 2), 16);
                if (high >= 0 && low >= 0) {
                    out.write(high * 16 + low);
                    i += 3;
                    continue;
                }
            }
            int point = s.codePointAt(i);
            byte[] bytes = new String(Character.toChars(point)).getBytes(StandardCharsets.UTF_8);
            out.write(bytes, 0, bytes.length);
            i += Character.charCount(point);
        }
        return new String(out.toByteArray(), StandardCharsets.UTF_8);
    }

    public String getScheme() { return scheme; }
    public String getEncodedAuthority() { return authority; }
    public String getAuthority() { return decode(authority); }
    public String getEncodedPath() { return path; }
    public String getPath() { return decode(path); }
    public String getEncodedQuery() { return query; }
    public String getQuery() { return decode(query); }
    public String getEncodedFragment() { return fragment; }
    public String getFragment() { return decode(fragment); }
    public String getEncodedUserInfo() { return authority == null || authority.indexOf('@') < 0 ? null : authority.substring(0, authority.lastIndexOf('@')); }
    public String getUserInfo() { return decode(getEncodedUserInfo()); }

    private String hostAndPort() { return authority == null ? null : authority.substring(authority.lastIndexOf('@') + 1); }

    private int portColon() {
        String h = hostAndPort();
        if (h == null) return -1;
        int colon = h.lastIndexOf(':');
        return colon > h.lastIndexOf(']') ? colon : -1;
    }

    public String getHost() {
        String h = hostAndPort();
        int colon = portColon();
        return h == null ? null : decode(colon < 0 ? h : h.substring(0, colon));
    }

    public int getPort() {
        int colon = portColon();
        if (colon < 0) return -1;
        try {
            return Integer.parseInt(hostAndPort().substring(colon + 1));
        } catch (NumberFormatException e) {
            return -1;
        }
    }

    public String getEncodedSchemeSpecificPart() {
        int start = scheme == null ? 0 : scheme.length() + 1;
        int hash = text.indexOf('#');
        return text.substring(start, hash < 0 ? text.length() : hash);
    }

    public String getSchemeSpecificPart() { return decode(getEncodedSchemeSpecificPart()); }

    public boolean isHierarchical() { return path != null; }
    public boolean isOpaque() { return path == null; }
    public boolean isRelative() { return scheme == null; }
    public boolean isAbsolute() { return scheme != null; }

    public List<String> getPathSegments() {
        if (path == null) return Collections.emptyList();
        List<String> out = new ArrayList<>();
        for (String part : path.split("/")) if (!part.isEmpty()) out.add(decode(part));
        return Collections.unmodifiableList(out);
    }

    public String getLastPathSegment() {
        List<String> segments = getPathSegments();
        return segments.isEmpty() ? null : segments.get(segments.size() - 1);
    }

    public List<String> getQueryParameters(String key) {
        List<String> out = new ArrayList<>();
        if (query == null) return out;
        for (String pair : query.split("&")) {
            int eq = pair.indexOf('=');
            if (decode(eq < 0 ? pair : pair.substring(0, eq)).equals(key)) out.add(eq < 0 ? "" : decode(pair.substring(eq + 1)));
        }
        return out;
    }

    public String getQueryParameter(String key) {
        List<String> values = getQueryParameters(key);
        return values.isEmpty() ? null : values.get(0);
    }

    public Set<String> getQueryParameterNames() {
        Set<String> names = new LinkedHashSet<>();
        if (query != null) for (String pair : query.split("&")) if (!pair.isEmpty()) names.add(decode(pair.split("=", 2)[0]));
        return names;
    }

    public boolean getBooleanQueryParameter(String key, boolean defaultValue) {
        String value = getQueryParameter(key);
        return value == null ? defaultValue : !value.equalsIgnoreCase("false") && !value.equals("0");
    }

    public Uri normalizeScheme() {
        if (scheme == null || scheme.equals(scheme.toLowerCase(java.util.Locale.ROOT))) return this;
        return new Uri(scheme.toLowerCase(java.util.Locale.ROOT) + text.substring(scheme.length()));
    }

    public Builder buildUpon() {
        Builder builder = new Builder();
        builder.scheme = scheme;
        if (path == null) builder.opaque = getEncodedSchemeSpecificPart();
        else {
            builder.authority = authority;
            builder.path = path;
            builder.query = query;
        }
        builder.fragment = fragment;
        return builder;
    }

    public static final class Builder {
        private String scheme, opaque, authority, path = "", query, fragment;

        public Builder scheme(String value) { scheme = value; return this; }
        public Builder authority(String value) { opaque = null; authority = encode(value, "@:[]"); return this; }
        public Builder encodedAuthority(String value) { opaque = null; authority = value; return this; }
        public Builder path(String value) { return encodedPath(encode(value, "/")); }
        public Builder encodedPath(String value) { opaque = null; path = value == null ? "" : value; return this; }
        public Builder appendPath(String segment) { return appendEncodedPath(encode(segment)); }

        public Builder appendEncodedPath(String segment) {
            opaque = null;
            path = (path.endsWith("/") ? path.substring(0, path.length() - 1) : path) + "/" + (segment.startsWith("/") ? segment.substring(1) : segment);
            return this;
        }

        public Builder opaquePart(String value) { opaque = encode(value); return this; }
        public Builder encodedOpaquePart(String value) { opaque = value; return this; }
        public Builder query(String value) { opaque = null; query = encode(value, "=&"); return this; }
        public Builder encodedQuery(String value) { opaque = null; query = value; return this; }
        public Builder clearQuery() { query = null; return this; }

        public Builder appendQueryParameter(String key, String value) {
            opaque = null;
            String pair = encode(key) + "=" + encode(value);
            query = query == null || query.isEmpty() ? pair : query + "&" + pair;
            return this;
        }

        public Builder fragment(String value) { fragment = encode(value); return this; }
        public Builder encodedFragment(String value) { fragment = value; return this; }

        public Uri build() {
            StringBuilder out = new StringBuilder();
            if (scheme != null) out.append(scheme).append(':');
            if (opaque != null) out.append(opaque);
            else {
                if (authority != null) out.append("//").append(authority);
                if (authority != null && !path.isEmpty() && !path.startsWith("/")) out.append('/');
                out.append(path);
                if (query != null) out.append('?').append(query);
            }
            if (fragment != null) out.append('#').append(fragment);
            return new Uri(out.toString());
        }

        @Override
        public String toString() { return build().toString(); }
    }

    @Override public String toString() { return text; }
    @Override public boolean equals(Object other) { return other instanceof Uri && text.equals(((Uri) other).text); }
    @Override public int hashCode() { return text.hashCode(); }
    @Override public int compareTo(Uri other) { return text.compareTo(other.text); }
    @Override public int describeContents() { return 0; }
    @Override public void writeToParcel(Parcel out, int flags) {}
}
