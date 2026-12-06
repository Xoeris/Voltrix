#include <pipewire/pipewire.h>
#include <spa/param/video/format-utils.h>
#include <spa/param/props.h>
#include <spa/debug/types.h>
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

typedef struct {
    struct pw_thread_loop *loop;
    struct pw_stream *stream;
    struct spa_hook stream_listener;
    uint32_t width;
    uint32_t height;
    uint32_t fps;
    uint32_t node_id;
    int streaming;
    int failed;
    pthread_mutex_t lock;
    pthread_cond_t cond;
    uint8_t *latest_frame;
    size_t frame_bytes;
} SerpherPwStream;

static pthread_once_t g_pw_init_once = PTHREAD_ONCE_INIT;
static void init_pw_once(void) {
    pw_init(NULL, NULL);
}

static void on_state_changed(void *userdata, enum pw_stream_state old,
                             enum pw_stream_state state, const char *error) {
    SerpherPwStream *s = (SerpherPwStream *)userdata;
    pthread_mutex_lock(&s->lock);
    if (state == PW_STREAM_STATE_PAUSED || state == PW_STREAM_STATE_STREAMING) {
        uint32_t id = pw_stream_get_node_id(s->stream);
        if (id != SPA_ID_INVALID) {
            s->node_id = id;
        }
        s->streaming = (state == PW_STREAM_STATE_STREAMING);
        pthread_cond_broadcast(&s->cond);
    } else if (state == PW_STREAM_STATE_ERROR) {
        s->failed = 1;
        pthread_cond_broadcast(&s->cond);
    }
    pthread_mutex_unlock(&s->lock);
}

static void on_param_changed(void *userdata, uint32_t id, const struct spa_pod *param) {
    SerpherPwStream *s = (SerpherPwStream *)userdata;
    if (param == NULL || id != SPA_PARAM_Format) return;

    uint8_t buffer[1024];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(buffer, sizeof(buffer));
    const struct spa_pod *params[1];
    uint32_t stride = s->width * 4;
    uint32_t size = stride * s->height;

    params[0] = spa_pod_builder_add_object(
        &b,
        SPA_TYPE_OBJECT_ParamBuffers, SPA_PARAM_Buffers,
        SPA_PARAM_BUFFERS_buffers, SPA_POD_CHOICE_RANGE_Int(4, 2, 8),
        SPA_PARAM_BUFFERS_blocks, SPA_POD_Int(1),
        SPA_PARAM_BUFFERS_size, SPA_POD_Int((int32_t)size),
        SPA_PARAM_BUFFERS_stride, SPA_POD_Int((int32_t)stride),
        SPA_PARAM_BUFFERS_dataType, SPA_POD_CHOICE_FLAGS_Int((1 << SPA_DATA_MemPtr))
    );
    pw_stream_update_params(s->stream, params, 1);
}

static void on_process(void *userdata) {
    SerpherPwStream *s = (SerpherPwStream *)userdata;
    struct pw_buffer *b = pw_stream_dequeue_buffer(s->stream);
    if (b == NULL) return;

    struct spa_buffer *buf = b->buffer;
    uint8_t *dst = (uint8_t *)buf->datas[0].data;
    if (dst != NULL) {
        uint32_t stride = s->width * 4;
        size_t need = (size_t)stride * s->height;
        if (buf->datas[0].maxsize >= need) {
            pthread_mutex_lock(&s->lock);
            if (s->latest_frame != NULL && s->frame_bytes == need) {
                memcpy(dst, s->latest_frame, need);
            } else {
                memset(dst, 0x18, need);
            }
            pthread_mutex_unlock(&s->lock);
            buf->datas[0].chunk->offset = 0;
            buf->datas[0].chunk->stride = (int32_t)stride;
            buf->datas[0].chunk->size = (uint32_t)need;
        }
    }
    pw_stream_queue_buffer(s->stream, b);
}

static const struct pw_stream_events g_stream_events = {
    PW_VERSION_STREAM_EVENTS,
    .state_changed = on_state_changed,
    .param_changed = on_param_changed,
    .process = on_process,
};

SerpherPwStream *serpher_pw_create(uint32_t width, uint32_t height, uint32_t fps, uint32_t *out_node_id) {
    pthread_once(&g_pw_init_once, init_pw_once);

    SerpherPwStream *s = (SerpherPwStream *)calloc(1, sizeof(SerpherPwStream));
    if (!s) return NULL;
    s->width = width > 0 ? width : 1920;
    s->height = height > 0 ? height : 1080;
    s->fps = fps > 0 ? fps : 30;
    s->node_id = SPA_ID_INVALID;
    s->frame_bytes = (size_t)s->width * s->height * 4;
    s->latest_frame = (uint8_t *)calloc(1, s->frame_bytes);
    pthread_mutex_init(&s->lock, NULL);
    pthread_cond_init(&s->cond, NULL);

    s->loop = pw_thread_loop_new("voltrix-serpher", NULL);
    if (!s->loop) {
        free(s->latest_frame);
        free(s);
        return NULL;
    }

    pw_thread_loop_lock(s->loop);
    struct pw_properties *props = pw_properties_new(
        PW_KEY_MEDIA_TYPE, "Video",
        PW_KEY_MEDIA_CATEGORY, "Capture",
        PW_KEY_MEDIA_ROLE, "Screen",
        PW_KEY_NODE_NAME, "voltrix-serpher-screen",
        PW_KEY_NODE_DESCRIPTION, "Voltrix Desktop ScreenCast",
        NULL
    );

    s->stream = pw_stream_new_simple(
        pw_thread_loop_get_loop(s->loop),
        "voltrix-serpher",
        props,
        &g_stream_events,
        s
    );
    if (!s->stream) {
        pw_thread_loop_unlock(s->loop);
        pw_thread_loop_destroy(s->loop);
        free(s->latest_frame);
        free(s);
        return NULL;
    }

    uint8_t buffer[1024];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(buffer, sizeof(buffer));
    const struct spa_pod *params[1];
    struct spa_rectangle def_size = SPA_RECTANGLE(s->width, s->height);
    struct spa_fraction def_fps = SPA_FRACTION(s->fps, 1);
    struct spa_fraction min_fps = SPA_FRACTION(1, 1);
    struct spa_fraction max_fps = SPA_FRACTION(60, 1);

    params[0] = spa_pod_builder_add_object(
        &b,
        SPA_TYPE_OBJECT_Format, SPA_PARAM_EnumFormat,
        SPA_FORMAT_mediaType, SPA_POD_Id(SPA_MEDIA_TYPE_video),
        SPA_FORMAT_mediaSubtype, SPA_POD_Id(SPA_MEDIA_SUBTYPE_raw),
        SPA_FORMAT_VIDEO_format, SPA_POD_CHOICE_ENUM_Id(2, SPA_VIDEO_FORMAT_BGRx, SPA_VIDEO_FORMAT_RGBA),
        SPA_FORMAT_VIDEO_size, SPA_POD_Rectangle(&def_size),
        SPA_FORMAT_VIDEO_framerate, SPA_POD_CHOICE_RANGE_Fraction(&def_fps, &min_fps, &max_fps)
    );

    int res = pw_stream_connect(
        s->stream,
        PW_DIRECTION_OUTPUT,
        PW_ID_ANY,
        PW_STREAM_FLAG_DRIVER | PW_STREAM_FLAG_ALLOC_BUFFERS,
        params,
        1
    );
    pw_thread_loop_unlock(s->loop);

    if (res < 0 || pw_thread_loop_start(s->loop) < 0) {
        pw_thread_loop_lock(s->loop);
        pw_stream_destroy(s->stream);
        pw_thread_loop_unlock(s->loop);
        pw_thread_loop_destroy(s->loop);
        free(s->latest_frame);
        free(s);
        return NULL;
    }

    struct timespec ts;
    clock_gettime(CLOCK_REALTIME, &ts);
    ts.tv_sec += 3;
    pthread_mutex_lock(&s->lock);
    while (s->node_id == SPA_ID_INVALID && !s->failed) {
        if (pthread_cond_timedwait(&s->cond, &s->lock, &ts) != 0) break;
    }
    uint32_t assigned = s->node_id;
    pthread_mutex_unlock(&s->lock);

    if (assigned == SPA_ID_INVALID) {
        pw_thread_loop_stop(s->loop);
        pw_stream_destroy(s->stream);
        pw_thread_loop_destroy(s->loop);
        free(s->latest_frame);
        free(s);
        return NULL;
    }

    if (out_node_id) *out_node_id = assigned;
    return s;
}

void serpher_pw_push_rgba(SerpherPwStream *s, const uint8_t *rgba, uint32_t width, uint32_t height) {
    if (!s || !rgba || width != s->width || height != s->height) return;
    size_t pixels = (size_t)width * height;
    pthread_mutex_lock(&s->lock);
    if (s->latest_frame && s->frame_bytes == pixels * 4) {
        // Convert RGBA -> BGRx for PipeWire video consumers (AnyDesk, OBS, Chromium)
        for (size_t i = 0; i < pixels; i++) {
            size_t o = i * 4;
            s->latest_frame[o + 0] = rgba[o + 2];
            s->latest_frame[o + 1] = rgba[o + 1];
            s->latest_frame[o + 2] = rgba[o + 0];
            s->latest_frame[o + 3] = 0xFF;
        }
    }
    pthread_mutex_unlock(&s->lock);
    pw_thread_loop_lock(s->loop);
    pw_stream_trigger_process(s->stream);
    pw_thread_loop_unlock(s->loop);
}

void serpher_pw_destroy(SerpherPwStream *s) {
    if (!s) return;
    if (s->loop) {
        pw_thread_loop_stop(s->loop);
        if (s->stream) pw_stream_destroy(s->stream);
        pw_thread_loop_destroy(s->loop);
    }
    pthread_mutex_destroy(&s->lock);
    pthread_cond_destroy(&s->cond);
    free(s->latest_frame);
    free(s);
}
