package android.database.sqlite;

/** Reference-counted close, as on Android. */
public abstract class SQLiteClosable implements java.io.Closeable {
    private int references = 1;

    protected abstract void onAllReferencesReleased();

    /** @deprecated kept for callers built against old SDKs. */
    @Deprecated
    protected void onAllReferencesReleasedFromContainer() { onAllReferencesReleased(); }

    public void acquireReference() {
        synchronized (this) {
            if (references <= 0) throw new IllegalStateException("attempt to re-open an already-closed object: " + this);
            references++;
        }
    }

    public void releaseReference() {
        boolean last;
        synchronized (this) {
            last = --references == 0;
        }
        if (last) onAllReferencesReleased();
    }

    /** @deprecated kept for callers built against old SDKs. */
    @Deprecated
    public void releaseReferenceFromContainer() { releaseReference(); }

    @Override
    public void close() { releaseReference(); }
}
