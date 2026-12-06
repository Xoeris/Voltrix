#define _GNU_SOURCE
#include <security/pam_appl.h>
#include <sys/types.h>
#include <sys/stat.h>
#include <pwd.h>
#include <grp.h>
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <sys/wait.h>


static const char *dropin_path = "/etc/systemd/system/voltrix.service.d/50-session-user.conf";

static int converse(int n, const struct pam_message **messages,
                    struct pam_response **responses, void *data) {
    if (n <= 0 || n > 32) return PAM_CONV_ERR;
    const char *password = data;
    struct pam_response *out = calloc((size_t)n, sizeof(*out));
    if (!out) return PAM_BUF_ERR;
    for (int i = 0; i < n; i++) {
        if (messages[i]->msg_style == PAM_PROMPT_ECHO_OFF || messages[i]->msg_style == PAM_PROMPT_ECHO_ON) {
            out[i].resp = strdup(password);
            if (!out[i].resp) {
                for (int j = 0; j < i; j++) free(out[j].resp);
                free(out); return PAM_BUF_ERR;
            }
        } else if (messages[i]->msg_style != PAM_TEXT_INFO && messages[i]->msg_style != PAM_ERROR_MSG) {
            for (int j = 0; j < i; j++) free(out[j].resp);
            free(out); return PAM_CONV_ERR;
        }
    }
    *responses = out;
    return PAM_SUCCESS;
}

static int write_all(int fd, const char *buf, size_t len) {
    while (len) {
        ssize_t n = write(fd, buf, len);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return -1;
        buf += n; len -= (size_t)n;
    }
    return 0;
}

int main(int argc, char **argv) {
    if (argc != 2 || geteuid() != 0 || getuid() == 0) return 2;
    const char *name = argv[1];
    if (!*name || strlen(name) > 64) return 2;
    for (const char *p = name; *p; p++)
        if (!( (*p >= 'a' && *p <= 'z') || (*p >= 'A' && *p <= 'Z') ||
               (*p >= '0' && *p <= '9') || *p == '_' || *p == '-' )) return 2;
    struct passwd *account = getpwnam(name);
    if (!account || account->pw_uid < 1000 || account->pw_uid >= 65534 ||
        account->pw_uid == getuid() || strncmp(account->pw_dir, "/home/", 6) != 0 ||
        account->pw_shell[0] == '\0' || strstr(account->pw_shell, "nologin") ||
        strstr(account->pw_shell, "false")) return 3;

    char password[4096];
    size_t used = 0;
    while (used < sizeof(password) - 1) {
        ssize_t n = read(STDIN_FILENO, password + used, sizeof(password) - 1 - used);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) break;
        used += (size_t)n;
        if (memchr(password, '\n', used)) break;
    }
    if (used && password[used - 1] == '\n') used--;
    password[used] = '\0';

    struct pam_conv conv = { .conv = converse, .appdata_ptr = password };
    pam_handle_t *pamh = NULL;
    int status = pam_start("login", name, &conv, &pamh);
    if (status == PAM_SUCCESS) status = pam_authenticate(pamh, 0);
    if (status == PAM_SUCCESS) status = pam_acct_mgmt(pamh, 0);
    if (pamh) pam_end(pamh, status);
    memset(password, 0, sizeof(password));
    if (status != PAM_SUCCESS) return 5;

    if (mkdir("/etc/systemd/system/voltrix.service.d", 0755) < 0 && errno != EEXIST) return 6;
    int fd = open(dropin_path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC | O_NOFOLLOW, 0644);
    if (fd < 0) return 6;
    char config[256];
    int len = snprintf(config, sizeof(config), "[Service]\nUser=%s\nEnvironment=VOLTRIX_SESSION_USER=%s\nWorkingDirectory=~\n", name, name);
    int ok = len > 0 && (size_t)len < sizeof(config) && write_all(fd, config, (size_t)len) == 0 && fsync(fd) == 0;
    if (close(fd) < 0) ok = 0;
    if (!ok) { unlink(dropin_path); return 6; }
    if (chown(dropin_path, 0, 0) < 0 || chmod(dropin_path, 0644) < 0) return 6;

    char marker_dir[128], marker_path[160];
    snprintf(marker_dir, sizeof(marker_dir), "/run/voltrix-session-auth");
    if (mkdir(marker_dir, 0755) < 0 && errno != EEXIST) return 7;
    snprintf(marker_path, sizeof(marker_path), "%s/%lu", marker_dir, (unsigned long)account->pw_uid);
    fd = open(marker_path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC | O_NOFOLLOW, 0600);
    if (fd < 0) return 7;
    char marker[96];
    len = snprintf(marker, sizeof(marker), "%lu %ld\n", (unsigned long)account->pw_uid, (long)getpid());
    ok = len > 0 && write_all(fd, marker, (size_t)len) == 0 && fsync(fd) == 0;
    if (close(fd) < 0) ok = 0;
    if (!ok || chown(marker_path, account->pw_uid, account->pw_gid) < 0 || chmod(marker_path, 0600) < 0) {
        unlink(marker_path); return 7;
    }

    clearenv();
    setenv("PATH", "/usr/sbin:/usr/bin", 1);
    if (setgroups(0, NULL) || setgid(0) || setuid(0)) return 8;
    pid_t child = fork();
    if (child < 0) { unlink(marker_path); return 8; }
    if (child == 0) {
        setsid();
        execl("/usr/bin/systemd-run", "systemd-run", "--quiet", "--no-block", "--collect",
              "--unit=voltrix-account-switch", "/usr/bin/sh", "-c",
              "/usr/bin/systemctl daemon-reload && /usr/bin/systemctl restart voltrix.service", (char *)NULL);
        _exit(127);
    }
    int result;
    if (waitpid(child, &result, 0) < 0 || !WIFEXITED(result) || WEXITSTATUS(result)) { unlink(marker_path); return 8; }
    return 0;
}
