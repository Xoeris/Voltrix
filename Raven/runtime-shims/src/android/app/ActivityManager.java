package android.app;

import java.util.ArrayList;
import java.util.List;

/** Reports this JVM as the one running app process, with its heap as the app's memory budget. */
public class ActivityManager {
    public static class MemoryInfo {
        public long availMem;
        public long totalMem;
        public long advertisedMem;
        public long threshold;
        public boolean lowMemory;
    }

    public static class RunningAppProcessInfo {
        public static final int IMPORTANCE_FOREGROUND = 100;
        public static final int IMPORTANCE_FOREGROUND_SERVICE = 125;
        public static final int IMPORTANCE_VISIBLE = 200;
        public static final int IMPORTANCE_PERCEPTIBLE = 230;
        public static final int IMPORTANCE_SERVICE = 300;
        public static final int IMPORTANCE_CACHED = 400;
        public static final int IMPORTANCE_GONE = 1000;

        public String processName;
        public int pid;
        public int uid;
        public String[] pkgList;
        public int importance = IMPORTANCE_FOREGROUND;
        public int lastTrimLevel;
        public int lru;

        public RunningAppProcessInfo() {}

        public RunningAppProcessInfo(String processName, int pid, String[] pkgList) {
            this.processName = processName;
            this.pid = pid;
            this.pkgList = pkgList;
        }
    }

    private static final int MEGABYTE = 1024 * 1024;
    private final String packageName;

    public ActivityManager() { this(null); }
    public ActivityManager(String packageName) { this.packageName = packageName; }

    public boolean isLowRamDevice() { return false; }
    public int getMemoryClass() { return (int) Math.min(Runtime.getRuntime().maxMemory() / MEGABYTE, 512); }
    public int getLargeMemoryClass() { return getMemoryClass(); }

    public void getMemoryInfo(MemoryInfo out) {
        java.lang.management.OperatingSystemMXBean os = java.lang.management.ManagementFactory.getOperatingSystemMXBean();
        if (os instanceof com.sun.management.OperatingSystemMXBean) {
            com.sun.management.OperatingSystemMXBean host = (com.sun.management.OperatingSystemMXBean) os;
            out.totalMem = host.getTotalMemorySize();
            out.availMem = host.getFreeMemorySize();
        } else {
            out.totalMem = out.availMem = Runtime.getRuntime().maxMemory();
        }
        out.advertisedMem = out.totalMem;
        out.threshold = 256L * MEGABYTE;
        out.lowMemory = out.availMem < out.threshold;
    }

    public List<RunningAppProcessInfo> getRunningAppProcesses() {
        List<RunningAppProcessInfo> list = new ArrayList<>();
        list.add(new RunningAppProcessInfo(packageName, (int) ProcessHandle.current().pid(), new String[] {packageName}));
        return list;
    }

    public static void getMyMemoryState(RunningAppProcessInfo outState) {
        outState.pid = (int) ProcessHandle.current().pid();
        outState.importance = RunningAppProcessInfo.IMPORTANCE_FOREGROUND;
    }

    public void killBackgroundProcesses(String packageName) {}
    public static boolean isUserAMonkey() { return false; }
    public static boolean isRunningInTestHarness() { return false; }
}
