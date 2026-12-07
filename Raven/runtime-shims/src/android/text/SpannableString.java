package android.text;

import java.util.ArrayList;
import java.util.List;

/** Fixed characters with attached spans. The spans are kept for the app to query; drawing does not apply them yet. */
public class SpannableString implements Spannable, GetChars {
    private static final class Mark {
        final Object what;
        int start, end, flags;
        Mark(Object what) { this.what = what; }
    }

    private final String text;
    private final List<Mark> marks = new ArrayList<>();

    public SpannableString(CharSequence source) { text = source.toString(); }

    public static SpannableString valueOf(CharSequence source) {
        return source instanceof SpannableString ? (SpannableString) source : new SpannableString(source);
    }

    @Override public int length() { return text.length(); }
    @Override public char charAt(int index) { return text.charAt(index); }
    @Override public CharSequence subSequence(int start, int end) { return new SpannableString(text.substring(start, end)); }
    @Override public String toString() { return text; }
    @Override public void getChars(int start, int end, char[] dest, int destoff) { text.getChars(start, end, dest, destoff); }

    private Mark find(Object what) {
        for (Mark mark : marks) if (mark.what == what) return mark;
        return null;
    }

    @Override
    public void setSpan(Object what, int start, int end, int flags) {
        Mark mark = find(what);
        if (mark == null) marks.add(mark = new Mark(what));
        mark.start = start;
        mark.end = end;
        mark.flags = flags;
    }

    @Override public void removeSpan(Object what) { marks.remove(find(what)); }

    @Override
    @SuppressWarnings("unchecked")
    public <T> T[] getSpans(int start, int end, Class<T> type) {
        List<T> found = new ArrayList<>();
        for (Mark mark : marks) {
            if (type.isInstance(mark.what) && mark.start <= end && mark.end >= start) found.add((T) mark.what);
        }
        return found.toArray((T[]) java.lang.reflect.Array.newInstance(type, 0));
    }

    @Override public int getSpanStart(Object what) { Mark m = find(what); return m == null ? -1 : m.start; }
    @Override public int getSpanEnd(Object what) { Mark m = find(what); return m == null ? -1 : m.end; }
    @Override public int getSpanFlags(Object what) { Mark m = find(what); return m == null ? 0 : m.flags; }

    @Override
    public int nextSpanTransition(int start, int limit, Class type) {
        for (Mark mark : marks) {
            if (type != null && !type.isInstance(mark.what)) continue;
            if (mark.start > start && mark.start < limit) limit = mark.start;
            if (mark.end > start && mark.end < limit) limit = mark.end;
        }
        return limit;
    }
}
