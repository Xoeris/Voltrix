/* Android's libmediandk (extractor / codec). Not implemented yet: nothing can be created, so callers take their error paths. */
#include <stddef.h>
#include <stdint.h>
#include <sys/types.h>

#define UNSUPPORTED (-10000)   /* AMEDIA_ERROR_UNKNOWN */

const char *AMEDIAFORMAT_KEY_CHANNEL_COUNT = "channel-count";
const char *AMEDIAFORMAT_KEY_DURATION = "durationUs";
const char *AMEDIAFORMAT_KEY_MIME = "mime";
const char *AMEDIAFORMAT_KEY_SAMPLE_RATE = "sample-rate";

void *AMediaExtractor_new(void) { return NULL; }
int AMediaExtractor_delete(void *e) { (void)e; return 0; }
int AMediaExtractor_setDataSource(void *e, const char *loc) { (void)e; (void)loc; return UNSUPPORTED; }
int AMediaExtractor_setDataSourceFd(void *e, int fd, off_t off, off_t len) { (void)e; (void)fd; (void)off; (void)len; return UNSUPPORTED; }
size_t AMediaExtractor_getTrackCount(void *e) { (void)e; return 0; }
void *AMediaExtractor_getTrackFormat(void *e, size_t i) { (void)e; (void)i; return NULL; }
int AMediaExtractor_selectTrack(void *e, size_t i) { (void)e; (void)i; return UNSUPPORTED; }
ssize_t AMediaExtractor_readSampleData(void *e, uint8_t *buf, size_t cap) { (void)e; (void)buf; (void)cap; return -1; }
int64_t AMediaExtractor_getSampleTime(void *e) { (void)e; return -1; }
int AMediaExtractor_advance(void *e) { (void)e; return 0; }
int AMediaExtractor_seekTo(void *e, int64_t us, int mode) { (void)e; (void)us; (void)mode; return UNSUPPORTED; }

void *AMediaCodec_createDecoderByType(const char *mime) { (void)mime; return NULL; }
int AMediaCodec_configure(void *c, const void *fmt, void *surface, void *crypto, uint32_t flags) { (void)c; (void)fmt; (void)surface; (void)crypto; (void)flags; return UNSUPPORTED; }
int AMediaCodec_delete(void *c) { (void)c; return 0; }
int AMediaCodec_start(void *c) { (void)c; return UNSUPPORTED; }
int AMediaCodec_stop(void *c) { (void)c; return 0; }
int AMediaCodec_flush(void *c) { (void)c; return 0; }
ssize_t AMediaCodec_dequeueInputBuffer(void *c, int64_t timeout) { (void)c; (void)timeout; return -1; }
ssize_t AMediaCodec_dequeueOutputBuffer(void *c, void *info, int64_t timeout) { (void)c; (void)info; (void)timeout; return -1; }
uint8_t *AMediaCodec_getInputBuffer(void *c, size_t i, size_t *size) { (void)c; (void)i; if (size) *size = 0; return NULL; }
uint8_t *AMediaCodec_getOutputBuffer(void *c, size_t i, size_t *size) { (void)c; (void)i; if (size) *size = 0; return NULL; }
void *AMediaCodec_getOutputFormat(void *c) { (void)c; return NULL; }
int AMediaCodec_queueInputBuffer(void *c, size_t i, off_t off, size_t size, uint64_t time, uint32_t flags) { (void)c; (void)i; (void)off; (void)size; (void)time; (void)flags; return UNSUPPORTED; }
int AMediaCodec_releaseOutputBuffer(void *c, size_t i, _Bool render) { (void)c; (void)i; (void)render; return UNSUPPORTED; }

int AMediaFormat_delete(void *f) { (void)f; return 0; }
_Bool AMediaFormat_getInt32(void *f, const char *name, int32_t *out) { (void)f; (void)name; (void)out; return 0; }
_Bool AMediaFormat_getInt64(void *f, const char *name, int64_t *out) { (void)f; (void)name; (void)out; return 0; }
_Bool AMediaFormat_getString(void *f, const char *name, const char **out) { (void)f; (void)name; (void)out; return 0; }
