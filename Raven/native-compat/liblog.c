/* Android's liblog: prints to stderr in logcat's "P/tag: message" form. */
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>

static char priority(int p) { return p >= 0 && p <= 8 ? "??VDIWEFS"[p] : '?'; }

int __android_log_write(int prio, const char *tag, const char *text)
{
    return fprintf(stderr, "%c/%s: %s\n", priority(prio), tag ? tag : "", text ? text : "");
}

int __android_log_vprint(int prio, const char *tag, const char *fmt, va_list ap)
{
    char line[1024];
    vsnprintf(line, sizeof line, fmt, ap);
    return __android_log_write(prio, tag, line);
}

int __android_log_print(int prio, const char *tag, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    int r = __android_log_vprint(prio, tag, fmt, ap);
    va_end(ap);
    return r;
}

void __android_log_assert(const char *cond, const char *tag, const char *fmt, ...)
{
    fprintf(stderr, "F/%s: assertion failed: %s\n", tag ? tag : "", cond ? cond : fmt ? fmt : "");
    abort();
}
