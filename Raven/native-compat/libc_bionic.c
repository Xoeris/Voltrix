/* The parts of Android's C library (bionic) whose behaviour or ABI differs from glibc. Everything else is a plain forward. */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <locale.h>
#include <stdarg.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

#define BIONIC(impl, name) __asm__(".symver " #impl ", " #name "@LIBC")

/* bionic's stdin/stdout/stderr are &__sF[0..2]; map those addresses to the host streams. */
#define BIONIC_FILE_SIZE 152
char raven_sF[3 * BIONIC_FILE_SIZE];
__asm__(".symver raven_sF, __sF@LIBC");

static FILE *host(FILE *f)
{
    char *p = (char *)f;
    if (p < raven_sF || p >= raven_sF + sizeof raven_sF) return f;
    switch ((p - raven_sF) / BIONIC_FILE_SIZE) {
        case 0: return stdin;
        case 1: return stdout;
        default: return stderr;
    }
}

int *raven_errno(void) { return __errno_location(); }
BIONIC(raven_errno, __errno);

int raven_fclose(FILE *f) { return fclose(host(f)); }
BIONIC(raven_fclose, fclose);
int raven_fflush(FILE *f) { return fflush(f ? host(f) : NULL); }
BIONIC(raven_fflush, fflush);
int raven_vfprintf(FILE *f, const char *fmt, va_list ap) { return vfprintf(host(f), fmt, ap); }
BIONIC(raven_vfprintf, vfprintf);
int raven_fprintf(FILE *f, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    int r = vfprintf(host(f), fmt, ap);
    va_end(ap);
    return r;
}
BIONIC(raven_fprintf, fprintf);
int raven_fputc(int c, FILE *f) { return fputc(c, host(f)); }
BIONIC(raven_fputc, fputc);
size_t raven_fread(void *p, size_t s, size_t n, FILE *f) { return fread(p, s, n, host(f)); }
BIONIC(raven_fread, fread);
size_t raven_fwrite(const void *p, size_t s, size_t n, FILE *f) { return fwrite(p, s, n, host(f)); }
BIONIC(raven_fwrite, fwrite);
int raven_fseek(FILE *f, long off, int whence) { return fseek(host(f), off, whence); }
BIONIC(raven_fseek, fseek);
int raven_fseeko(FILE *f, off_t off, int whence) { return fseeko(host(f), off, whence); }
BIONIC(raven_fseeko, fseeko);
off_t raven_ftello(FILE *f) { return ftello(host(f)); }
BIONIC(raven_ftello, ftello);

/* bionic's strerror_r is the POSIX one (returns int); glibc's plain symbol is the GNU one. */
extern int __xpg_strerror_r(int, char *, size_t);
int raven_strerror_r(int e, char *buf, size_t n) { return __xpg_strerror_r(e, buf, n); }
BIONIC(raven_strerror_r, strerror_r);

int raven_open_2(const char *path, int flags) { return open(path, flags); }
BIONIC(raven_open_2, __open_2);

/* bionic's LC_ALL_MASK also sets the LC_ALL bit, which glibc rejects. */
locale_t raven_newlocale(int mask, const char *locale, locale_t base) { return newlocale(mask & LC_ALL_MASK, locale, base); }
BIONIC(raven_newlocale, newlocale);

void raven_set_abort_message(const char *msg) { if (msg) fprintf(stderr, "abort message: %s\n", msg); }
BIONIC(raven_set_abort_message, android_set_abort_message);
