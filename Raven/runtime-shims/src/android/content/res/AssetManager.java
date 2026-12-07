package android.content.res;

import com.xoeris.raven.runtime.ApkResourceStore;
import java.io.ByteArrayInputStream;
import java.io.FileNotFoundException;
import java.io.IOException;
import java.io.InputStream;

/** The APK's assets/ directory. */
public final class AssetManager extends com.xoeris.raven.gen.AssetManagerBase {
    private final ApkResourceStore store;

    AssetManager(ApkResourceStore store) { this.store = store; }

    public InputStream open(String fileName) throws IOException {
        byte[] bytes = store == null ? null : store.readFile("assets/" + fileName);
        if (bytes == null) throw new FileNotFoundException(fileName);
        return new ByteArrayInputStream(bytes);
    }

    public InputStream open(String fileName, int accessMode) throws IOException { return open(fileName); }

    /** Direct children of an assets directory ("" is the root). */
    public String[] list(String path) throws IOException { return store == null ? new String[0] : store.listFiles("assets/" + (path == null || path.isEmpty() ? "" : path + "/")); }
}
