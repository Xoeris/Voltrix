/* JNI bridge from RAVEN's android.database.sqlite shims (com.xoeris.raven.db.Sqlite) to the host's libsqlite3.
 * Text crosses as UTF-16 both ways, so every Java string survives unchanged. Errors are returned as codes and thrown in Java. */
#include <jni.h>
#include <sqlite3.h>
#include <stdint.h>
#include <string.h>

#define FN(name) Java_com_xoeris_raven_db_Sqlite_##name
#define DB(h) ((sqlite3 *)(intptr_t)(h))
#define ST(h) ((sqlite3_stmt *)(intptr_t)(h))

/* Android adds LOCALIZED and UNICODE collations; this orders ASCII letters case-insensitively and the rest by byte. */
static int android_collation(void *unused, int na, const void *a, int nb, const void *b) {
    int n = na < nb ? na : nb;
    int c = sqlite3_strnicmp(a, b, n);
    (void)unused;
    if (c != 0) return c;
    if (na != nb) return na - nb;
    return memcmp(a, b, (size_t)n);
}

/* Returns the connection, or 0 with the result code in rc[0]. */
JNIEXPORT jlong JNICALL FN(open)(JNIEnv *env, jclass c, jbyteArray path, jboolean readOnly, jboolean create, jintArray rc) {
    jsize n = (*env)->GetArrayLength(env, path);
    char name[4096];
    sqlite3 *db = NULL;
    jint code;
    (void)c;
    if (n >= (jsize)sizeof name) {
        code = SQLITE_CANTOPEN;
    } else {
        (*env)->GetByteArrayRegion(env, path, 0, n, (jbyte *)name);
        name[n] = 0;
        int flags = SQLITE_OPEN_FULLMUTEX | (readOnly ? SQLITE_OPEN_READONLY : SQLITE_OPEN_READWRITE | (create ? SQLITE_OPEN_CREATE : 0));
        code = sqlite3_open_v2(name, &db, flags, NULL);
    }
    (*env)->SetIntArrayRegion(env, rc, 0, 1, &code);
    if (code != SQLITE_OK) {
        sqlite3_close_v2(db);
        return 0;
    }
    sqlite3_busy_timeout(db, 5000);
    sqlite3_create_collation(db, "LOCALIZED", SQLITE_UTF8, NULL, android_collation);
    sqlite3_create_collation(db, "UNICODE", SQLITE_UTF8, NULL, android_collation);
    return (jlong)(intptr_t)db;
}

JNIEXPORT void JNICALL FN(close)(JNIEnv *env, jclass c, jlong db) {
    (void)env; (void)c;
    sqlite3_close_v2(DB(db));
}

JNIEXPORT jstring JNICALL FN(errorMessage)(JNIEnv *env, jclass c, jlong db) {
    const jchar *m = sqlite3_errmsg16(DB(db));
    jsize n = 0;
    (void)c;
    while (m && m[n]) n++;
    return (*env)->NewString(env, m, n);
}

JNIEXPORT jint JNICALL FN(errorCode)(JNIEnv *env, jclass c, jlong db) {
    (void)env; (void)c;
    return sqlite3_errcode(DB(db));
}

/* Compiles the first statement of sql. rc[0] receives the result code; a blank or comment-only sql gives 0 with SQLITE_OK. */
JNIEXPORT jlong JNICALL FN(prepare)(JNIEnv *env, jclass c, jlong db, jstring sql, jintArray rc) {
    const jchar *chars = (*env)->GetStringChars(env, sql, NULL);
    jsize n = (*env)->GetStringLength(env, sql);
    sqlite3_stmt *stmt = NULL;
    jint code;
    (void)c;
    code = sqlite3_prepare16_v2(DB(db), chars, n * 2, &stmt, NULL);
    (*env)->ReleaseStringChars(env, sql, chars);
    (*env)->SetIntArrayRegion(env, rc, 0, 1, &code);
    return (jlong)(intptr_t)stmt;
}

JNIEXPORT void JNICALL FN(finalizeStatement)(JNIEnv *env, jclass c, jlong st) {
    (void)env; (void)c;
    sqlite3_finalize(ST(st));
}

JNIEXPORT jint JNICALL FN(bindNull)(JNIEnv *env, jclass c, jlong st, jint i) {
    (void)env; (void)c;
    return sqlite3_bind_null(ST(st), i);
}

JNIEXPORT jint JNICALL FN(bindLong)(JNIEnv *env, jclass c, jlong st, jint i, jlong v) {
    (void)env; (void)c;
    return sqlite3_bind_int64(ST(st), i, v);
}

JNIEXPORT jint JNICALL FN(bindDouble)(JNIEnv *env, jclass c, jlong st, jint i, jdouble v) {
    (void)env; (void)c;
    return sqlite3_bind_double(ST(st), i, v);
}

JNIEXPORT jint JNICALL FN(bindText)(JNIEnv *env, jclass c, jlong st, jint i, jstring v) {
    const jchar *chars = (*env)->GetStringChars(env, v, NULL);
    jsize n = (*env)->GetStringLength(env, v);
    (void)c;
    int code = sqlite3_bind_text16(ST(st), i, chars, n * 2, SQLITE_TRANSIENT);
    (*env)->ReleaseStringChars(env, v, chars);
    return code;
}

JNIEXPORT jint JNICALL FN(bindBlob)(JNIEnv *env, jclass c, jlong st, jint i, jbyteArray v) {
    jsize n = (*env)->GetArrayLength(env, v);
    (void)c;
    if (n == 0) return sqlite3_bind_zeroblob(ST(st), i, 0);
    jbyte *bytes = (*env)->GetByteArrayElements(env, v, NULL);
    int code = sqlite3_bind_blob(ST(st), i, bytes, n, SQLITE_TRANSIENT);
    (*env)->ReleaseByteArrayElements(env, v, bytes, JNI_ABORT);
    return code;
}

JNIEXPORT jint JNICALL FN(step)(JNIEnv *env, jclass c, jlong st) {
    (void)env; (void)c;
    return sqlite3_step(ST(st));
}

JNIEXPORT jint JNICALL FN(columnCount)(JNIEnv *env, jclass c, jlong st) {
    (void)env; (void)c;
    return sqlite3_column_count(ST(st));
}

JNIEXPORT jstring JNICALL FN(columnName)(JNIEnv *env, jclass c, jlong st, jint i) {
    const jchar *m = sqlite3_column_name16(ST(st), i);
    jsize n = 0;
    (void)c;
    while (m && m[n]) n++;
    return (*env)->NewString(env, m, n);
}

JNIEXPORT jint JNICALL FN(columnType)(JNIEnv *env, jclass c, jlong st, jint i) {
    (void)env; (void)c;
    return sqlite3_column_type(ST(st), i);
}

JNIEXPORT jlong JNICALL FN(columnLong)(JNIEnv *env, jclass c, jlong st, jint i) {
    (void)env; (void)c;
    return sqlite3_column_int64(ST(st), i);
}

JNIEXPORT jdouble JNICALL FN(columnDouble)(JNIEnv *env, jclass c, jlong st, jint i) {
    (void)env; (void)c;
    return sqlite3_column_double(ST(st), i);
}

JNIEXPORT jstring JNICALL FN(columnText)(JNIEnv *env, jclass c, jlong st, jint i) {
    const jchar *text = sqlite3_column_text16(ST(st), i);
    (void)c;
    if (!text) return NULL;
    return (*env)->NewString(env, text, sqlite3_column_bytes16(ST(st), i) / 2);
}

JNIEXPORT jbyteArray JNICALL FN(columnBlob)(JNIEnv *env, jclass c, jlong st, jint i) {
    const void *blob = sqlite3_column_blob(ST(st), i);
    int n = sqlite3_column_bytes(ST(st), i);
    jbyteArray out = (*env)->NewByteArray(env, n);
    (void)c;
    if (out && n > 0) (*env)->SetByteArrayRegion(env, out, 0, n, blob);
    return out;
}

JNIEXPORT jint JNICALL FN(changes)(JNIEnv *env, jclass c, jlong db) {
    (void)env; (void)c;
    return sqlite3_changes(DB(db));
}

JNIEXPORT jlong JNICALL FN(lastInsertRowId)(JNIEnv *env, jclass c, jlong db) {
    (void)env; (void)c;
    return sqlite3_last_insert_rowid(DB(db));
}
