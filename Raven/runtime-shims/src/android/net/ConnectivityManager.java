package android.net;

/** RAVEN does not bridge the host's network state yet: no network is reported as active and callbacks never fire. */
public class ConnectivityManager {
    public static final String CONNECTIVITY_ACTION = "android.net.conn.CONNECTIVITY_CHANGE";

    public static class NetworkCallback {
        public NetworkCallback() {}
        public NetworkCallback(int flags) {}
        public void onAvailable(Network network) {}
        public void onLosing(Network network, int maxMsToLive) {}
        public void onLost(Network network) {}
        public void onUnavailable() {}
        public void onCapabilitiesChanged(Network network, NetworkCapabilities capabilities) {}
        public void onLinkPropertiesChanged(Network network, LinkProperties properties) {}
        public void onBlockedStatusChanged(Network network, boolean blocked) {}
    }

    public NetworkInfo getActiveNetworkInfo() { return null; }
    public Network getActiveNetwork() { return null; }
    public NetworkCapabilities getNetworkCapabilities(Network network) { return null; }
    public NetworkInfo getNetworkInfo(int networkType) { return null; }
    public NetworkInfo getNetworkInfo(Network network) { return null; }
    public Network[] getAllNetworks() { return new Network[0]; }
    public boolean isActiveNetworkMetered() { return false; }
    public void registerDefaultNetworkCallback(NetworkCallback callback) {}
    public void registerNetworkCallback(NetworkRequest request, NetworkCallback callback) {}
    public void unregisterNetworkCallback(NetworkCallback callback) {}
}
