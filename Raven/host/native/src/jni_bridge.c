#include <jni.h>
#include <stdint.h>
#include <stdlib.h>

extern int64_t raven_wl_create(const char* title, const char* app_id, int32_t width, int32_t height);
extern int32_t raven_wl_present(int64_t handle, const uint32_t* pixels, int32_t width, int32_t height);
extern int32_t raven_wl_poll_events(int64_t handle, int32_t* out_buf, int32_t max_ints);
extern void raven_wl_destroy(int64_t handle);

int64_t raven_jni_create(
    JNIEnv* env, jclass cls, jstring jtitle, jstring japp_id, jint width, jint height)
{
    (void)cls;
    const char* title = jtitle ? (*env)->GetStringUTFChars(env, jtitle, NULL) : "RAVEN";
    const char* app_id = japp_id ? (*env)->GetStringUTFChars(env, japp_id, NULL) : "raven.app";
    int64_t handle = raven_wl_create(title, app_id, (int32_t)width, (int32_t)height);
    if (jtitle) (*env)->ReleaseStringUTFChars(env, jtitle, title);
    if (japp_id) (*env)->ReleaseStringUTFChars(env, japp_id, app_id);
    return (jlong)handle;
}

jboolean raven_jni_present(
    JNIEnv* env, jclass cls, jlong handle, jintArray jpixels, jint width, jint height)
{
    (void)cls;
    if (!jpixels || handle == 0) return JNI_FALSE;
    jint* elems = (*env)->GetIntArrayElements(env, jpixels, NULL);
    if (!elems) return JNI_FALSE;
    int32_t ok = raven_wl_present((int64_t)handle, (const uint32_t*)elems, (int32_t)width, (int32_t)height);
    (*env)->ReleaseIntArrayElements(env, jpixels, elems, JNI_ABORT);
    return ok ? JNI_TRUE : JNI_FALSE;
}

jintArray raven_jni_poll_events(
    JNIEnv* env, jclass cls, jlong handle)
{
    (void)cls;
    if (handle == 0) return NULL;
    int32_t buf[256];
    int32_t count = raven_wl_poll_events((int64_t)handle, buf, 256);
    if (count <= 0) return NULL;
    jintArray arr = (*env)->NewIntArray(env, count);
    if (!arr) return NULL;
    (*env)->SetIntArrayRegion(env, arr, 0, count, (const jint*)buf);
    return arr;
}

void raven_jni_destroy(
    JNIEnv* env, jclass cls, jlong handle)
{
    (void)env;
    (void)cls;
    if (handle != 0) {
        raven_wl_destroy((int64_t)handle);
    }
}
