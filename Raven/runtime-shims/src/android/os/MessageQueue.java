package android.os;

import java.util.Comparator;
import java.util.PriorityQueue;
import java.util.concurrent.atomic.AtomicLong;

public final class MessageQueue extends com.xoeris.raven.gen.MessageQueueBase {
    private static final AtomicLong SEQ = new AtomicLong(0);
    private final PriorityQueue<Message> queue = new PriorityQueue<>(
            Comparator.comparingLong((Message m) -> m.when).thenComparingLong(m -> m.seq));
    private boolean quitting;
    private boolean quitSafe;

    synchronized boolean enqueueMessage(Message msg, long when) {
        if (quitting) return false;
        msg.when = when;
        msg.seq = SEQ.incrementAndGet();
        queue.add(msg);
        notifyAll();
        return true;
    }

    synchronized void removeCallbacks(Handler h, Runnable r) {
        queue.removeIf(m -> m.target == h && (r == null || m.callback == r));
    }

    synchronized void removeMessages(Handler h, int what) {
        queue.removeIf(m -> m.target == h && m.what == what);
    }

    public synchronized boolean isIdle() {
        return queue.isEmpty();
    }

    synchronized void quit(boolean safe) {
        if (quitting) return;
        quitting = true;
        quitSafe = safe;
        long now = System.currentTimeMillis();
        if (!safe) {
            queue.clear();
        } else {
            // Real Android quitSafely() semantics: keep due messages (when <= now), drop future delayed ones.
            queue.removeIf(m -> m.when > now);
        }
        notifyAll();
    }

    synchronized Message next() {
        while (true) {
            long now = System.currentTimeMillis();
            Message head = queue.peek();
            if (head == null) {
                if (quitting) return null;
                try {
                    wait();
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    return null;
                }
                continue;
            }

            if (head.when <= now) {
                return queue.poll();
            }

            if (quitting && quitSafe) {
                // Wait for pending already-enqueued messages whose target time is in the future
                long waitMs = head.when - now;
                try {
                    wait(waitMs);
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    return null;
                }
                continue;
            }

            if (quitting) {
                return null;
            }

            long waitMs = head.when - now;
            try {
                wait(waitMs);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                return null;
            }
        }
    }
}
