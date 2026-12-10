#include <oboe/Oboe.h>
#include <oboe/LatencyTuner.h>
#include <android/log.h>
#include <dlfcn.h>

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>

#define LOG_TAG "TumThaiOboe"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, LOG_TAG, __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

namespace {

using BassChannelGetDataFn = uint32_t (*)(uint32_t handle, void* buffer, uint32_t length);

constexpr uint32_t kBassError = 0xFFFFFFFFu;
constexpr int32_t kChannels = 2;
constexpr int32_t kBytesPerFrame = kChannels * static_cast<int32_t>(sizeof(float));

std::mutex g_mutex;
std::shared_ptr<oboe::AudioStream> g_stream;
std::unique_ptr<oboe::LatencyTuner> g_latencyTuner;
std::atomic<int32_t> g_mixerHandle{0};
std::atomic<bool> g_disconnectRequested{false};
std::atomic<BassChannelGetDataFn> g_bassChannelGetData{nullptr};

bool resolveBassChannelGetData()
{
    if (g_bassChannelGetData.load(std::memory_order_acquire) != nullptr)
        return true;

    void* sym = dlsym(RTLD_DEFAULT, "BASS_ChannelGetData");
    if (sym == nullptr)
    {
        void* handle = dlopen("libbass.so", RTLD_NOW | RTLD_NOLOAD);
        if (handle == nullptr)
            handle = dlopen("libbass.so", RTLD_NOW);

        if (handle != nullptr)
            sym = dlsym(handle, "BASS_ChannelGetData");
    }

    if (sym == nullptr)
    {
        LOGE("Failed to resolve BASS_ChannelGetData from libbass.so: %s", dlerror());
        return false;
    }

    g_bassChannelGetData.store(reinterpret_cast<BassChannelGetDataFn>(sym), std::memory_order_release);
    return true;
}

class TumThaiDataCallback final : public oboe::AudioStreamDataCallback
{
public:
    oboe::DataCallbackResult onAudioReady(
        oboe::AudioStream* stream,
        void* audioData,
        int32_t numFrames) override
    {
        if (audioData == nullptr || numFrames <= 0)
            return oboe::DataCallbackResult::Continue;

        const uint32_t bytesRequested = static_cast<uint32_t>(numFrames) * static_cast<uint32_t>(kBytesPerFrame);
        const int32_t mixer = g_mixerHandle.load(std::memory_order_acquire);
        const BassChannelGetDataFn getData = g_bassChannelGetData.load(std::memory_order_acquire);

        if (mixer == 0 || getData == nullptr)
        {
            std::memset(audioData, 0, bytesRequested);
            return oboe::DataCallbackResult::Continue;
        }

        const uint32_t bytesRead = getData(static_cast<uint32_t>(mixer), audioData, bytesRequested);

        if (bytesRead == kBassError || bytesRead == 0)
        {
            std::memset(audioData, 0, bytesRequested);
        }
        else if (bytesRead < bytesRequested)
        {
            std::memset(static_cast<uint8_t*>(audioData) + bytesRead, 0, bytesRequested - bytesRead);
        }

        if (g_latencyTuner != nullptr)
            g_latencyTuner->tune();

        (void)stream;
        return oboe::DataCallbackResult::Continue;
    }
};

class TumThaiErrorCallback final : public oboe::AudioStreamErrorCallback
{
public:
    void onErrorAfterClose(oboe::AudioStream* stream, oboe::Result error) override
    {
        (void)stream;
        LOGW("Oboe stream closed with error %d (%s); signalling reconnect.",
             static_cast<int>(error), oboe::convertToText(error));
        g_disconnectRequested.store(true, std::memory_order_release);
    }
};

TumThaiDataCallback g_dataCallback;
TumThaiErrorCallback g_errorCallback;

void stopLocked()
{
    g_mixerHandle.store(0, std::memory_order_release);
    g_disconnectRequested.store(false, std::memory_order_release);

    if (g_stream != nullptr)
    {
        g_stream->requestStop();
        g_stream->close();
        g_stream.reset();
    }

    g_latencyTuner.reset();
}

} // namespace

extern "C" {

__attribute__((visibility("default")))
int32_t tumthai_oboe_open(
    int32_t preferredSampleRate,
    int32_t allowExclusive,
    int32_t* outSampleRate,
    int32_t* outFramesPerBurst,
    int32_t* outBufferFrames,
    int32_t* outSharingMode,
    int32_t* outApi,
    int32_t* outPerfMode)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    stopLocked();

    oboe::AudioStreamBuilder builder;
    builder.setDirection(oboe::Direction::Output)
           ->setPerformanceMode(oboe::PerformanceMode::LowLatency)
           ->setSharingMode(allowExclusive ? oboe::SharingMode::Exclusive : oboe::SharingMode::Shared)
           ->setUsage(oboe::Usage::Game)
           ->setContentType(oboe::ContentType::Music)
           ->setFormat(oboe::AudioFormat::Float)
           ->setChannelCount(oboe::ChannelCount::Stereo)
           ->setSampleRateConversionQuality(oboe::SampleRateConversionQuality::Medium)
           ->setDataCallback(&g_dataCallback)
           ->setErrorCallback(&g_errorCallback);

    if (preferredSampleRate > 0)
        builder.setSampleRate(preferredSampleRate);

    std::shared_ptr<oboe::AudioStream> stream;
    oboe::Result result = builder.openStream(stream);

    if (result != oboe::Result::OK && allowExclusive)
    {
        LOGW("Oboe Exclusive openStream failed (%s); retrying Shared.", oboe::convertToText(result));
        builder.setSharingMode(oboe::SharingMode::Shared);
        result = builder.openStream(stream);
    }

    if (result != oboe::Result::OK || stream == nullptr)
    {
        LOGE("Oboe openStream failed: %d (%s)", static_cast<int>(result), oboe::convertToText(result));
        return static_cast<int32_t>(result);
    }

    const int32_t framesPerBurst = stream->getFramesPerBurst();
    const int32_t capacity = stream->getBufferCapacityInFrames();

    if (framesPerBurst > 0)
    {
        int32_t target = framesPerBurst * 2;
        if (capacity > 0 && target > capacity)
            target = capacity;
        stream->setBufferSizeInFrames(target);
    }

    g_stream = std::move(stream);
    g_latencyTuner = std::make_unique<oboe::LatencyTuner>(*g_stream);

    if (outSampleRate)     *outSampleRate     = g_stream->getSampleRate();
    if (outFramesPerBurst) *outFramesPerBurst = g_stream->getFramesPerBurst();
    if (outBufferFrames)   *outBufferFrames   = g_stream->getBufferSizeInFrames();
    if (outSharingMode)    *outSharingMode    = static_cast<int32_t>(g_stream->getSharingMode());
    if (outApi)            *outApi            = static_cast<int32_t>(g_stream->getAudioApi());
    if (outPerfMode)       *outPerfMode       = static_cast<int32_t>(g_stream->getPerformanceMode());

    LOGI("Opened Oboe stream: api=%d rate=%d burst=%d buf=%d/%d sharing=%d perf=%d",
         static_cast<int>(g_stream->getAudioApi()),
         g_stream->getSampleRate(),
         g_stream->getFramesPerBurst(),
         g_stream->getBufferSizeInFrames(),
         g_stream->getBufferCapacityInFrames(),
         static_cast<int>(g_stream->getSharingMode()),
         static_cast<int>(g_stream->getPerformanceMode()));

    return 0;
}

__attribute__((visibility("default")))
int32_t tumthai_oboe_start(int32_t bassMixerHandle)
{
    std::lock_guard<std::mutex> lock(g_mutex);

    if (g_stream == nullptr || bassMixerHandle == 0)
        return -1;

    if (!resolveBassChannelGetData())
        return -2;

    g_mixerHandle.store(bassMixerHandle, std::memory_order_release);
    g_disconnectRequested.store(false, std::memory_order_release);

    oboe::Result result = g_stream->requestStart();
    if (result != oboe::Result::OK)
    {
        LOGE("Oboe requestStart failed: %d (%s)", static_cast<int>(result), oboe::convertToText(result));
        g_mixerHandle.store(0, std::memory_order_release);
        return static_cast<int32_t>(result);
    }

    return 0;
}

__attribute__((visibility("default")))
void tumthai_oboe_pause()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_stream != nullptr)
        g_stream->requestPause();
}

__attribute__((visibility("default")))
int32_t tumthai_oboe_resume()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_stream == nullptr)
        return -1;

    oboe::Result result = g_stream->requestStart();
    if (result != oboe::Result::OK)
    {
        g_disconnectRequested.store(true, std::memory_order_release);
        return static_cast<int32_t>(result);
    }

    return 0;
}

__attribute__((visibility("default")))
void tumthai_oboe_stop()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    stopLocked();
}

__attribute__((visibility("default")))
double tumthai_oboe_get_latency_ms()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_stream == nullptr)
        return 0.0;

    auto latency = g_stream->calculateLatencyMillis();
    if (latency)
        return latency.value();

    const int32_t rate = g_stream->getSampleRate();
    const int32_t buf = g_stream->getBufferSizeInFrames();
    return rate > 0 ? (buf * 1000.0) / rate : 0.0;
}

__attribute__((visibility("default")))
int32_t tumthai_oboe_consume_disconnect()
{
    return g_disconnectRequested.exchange(false, std::memory_order_acq_rel) ? 1 : 0;
}

__attribute__((visibility("default")))
int32_t tumthai_oboe_get_xrun_count()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_stream == nullptr)
        return 0;

    auto xruns = g_stream->getXRunCount();
    return xruns ? xruns.value() : 0;
}

} // extern "C"
