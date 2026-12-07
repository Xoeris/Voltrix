/* Fills the jump table from the host's glibc. Runs before any library that depends on this one is initialised. */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stddef.h>

extern void *raven_slots[] __attribute__((visibility("hidden")));
extern const char *const raven_names[] __attribute__((visibility("hidden")));

__attribute__((constructor(101))) static void raven_bind(void)
{
    void *libc = dlopen("libc.so.6", RTLD_NOW | RTLD_NOLOAD);
    void *libm = dlopen("libm.so.6", RTLD_NOW);
    for (size_t i = 0; raven_names[i]; i++) {
        void *p = libc ? dlsym(libc, raven_names[i]) : NULL;
        if (!p && libm) p = dlsym(libm, raven_names[i]);
        raven_slots[i] = p;
    }
}
