/*
 * Voltrix Ariasphere Audio FX — PipeWire realtime DSP bridge
 * Uses the upstream FxSound DfxDsp engine (AGPL-3.0-or-later, matching fxsound-linux-macos).
 */
#include "DfxDsp.h"
#include <pipewire/pipewire.h>
#include <spa/param/audio/format-utils.h>
#include <spa/pod/builder.h>
#include <spa/utils/result.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cerrno>
#include <cctype>
#include <chrono>
#include <cmath>
#include <csignal>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include <fcntl.h>
#include <poll.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

namespace {
constexpr uint32_t kRate = 48000;
constexpr uint32_t kChannels = 2;
constexpr int kWindowsDefaultEqBands = 10;
constexpr uint32_t kWindowsAverageDelayMs = 32;
constexpr size_t kWindowsPrimeFrames =
    static_cast<size_t>(kRate) * kWindowsAverageDelayMs / 1000u; // 1536 @ 48 kHz (1.5x 1024-frame quantum)
constexpr const char* kWindowsPipeWireLatency = "1024/48000";
constexpr size_t kRingFrames = 1u << 14;
constexpr float kPeakCeiling = 0.977f;

struct Ring {
    std::vector<float> data = std::vector<float>(kRingFrames * kChannels, 0.0f);
    std::atomic<uint64_t> read_pos{0};
    std::atomic<uint64_t> write_pos{0};
    std::atomic<uint64_t> overruns{0};
    std::atomic<uint64_t> underruns{0};
    std::atomic<bool> primed{false};

    void reset() {
        primed.store(false, std::memory_order_release);
        const uint64_t w = write_pos.load(std::memory_order_acquire);
        read_pos.store(w, std::memory_order_release);
    }

    void push(const float* src, size_t frames) {
        uint64_t w = write_pos.load(std::memory_order_relaxed);
        uint64_t r = read_pos.load(std::memory_order_acquire);
        size_t used = static_cast<size_t>(w - r);
        size_t room = used < kRingFrames ? kRingFrames - used : 0;
        if (frames > room) {
            overruns.fetch_add(1, std::memory_order_relaxed);
            frames = room;
        }
        for (size_t i = 0; i < frames; ++i) {
            size_t idx = static_cast<size_t>((w + i) % kRingFrames) * kChannels;
            data[idx] = src[i * 2];
            data[idx + 1] = src[i * 2 + 1];
        }
        write_pos.store(w + frames, std::memory_order_release);
    }

    size_t pop(float* dst, size_t frames) {
        uint64_t r = read_pos.load(std::memory_order_relaxed);
        uint64_t w = write_pos.load(std::memory_order_acquire);
        size_t available = static_cast<size_t>(w - r);

        if (!primed.load(std::memory_order_relaxed)) {
            if (available < kWindowsPrimeFrames) {
                std::fill(dst, dst + frames * kChannels, 0.0f);
                return 0;
            }
            primed.store(true, std::memory_order_release);
        }

        size_t take = std::min(frames, available);
        for (size_t i = 0; i < take; ++i) {
            size_t idx = static_cast<size_t>((r + i) % kRingFrames) * kChannels;
            dst[i * 2] = data[idx];
            dst[i * 2 + 1] = data[idx + 1];
        }
        if (take < frames) {
            std::fill(dst + take * kChannels, dst + frames * kChannels, 0.0f);
            underruns.fetch_add(1, std::memory_order_relaxed);
        }
        read_pos.store(r + take, std::memory_order_release);
        return take;
    }
};

struct OutputDevice {
    uint32_t id{PW_ID_ANY};
    std::string name;
    std::string description;
};

struct App {
    pw_main_loop* loop{};
    pw_context* context{};
    pw_core* core{};
    pw_registry* registry{};
    spa_hook registry_listener{};
    pw_stream* sink{};
    spa_hook sink_listener{};
    pw_stream* output{};
    spa_hook output_listener{};
    DfxDsp dsp;
    std::mutex dsp_mutex;
    std::string current_preset{"General"};
    bool preset_modified{false};
    bool preset_dirty{false};
    std::chrono::steady_clock::time_point last_autosave{std::chrono::steady_clock::now()};
    bool power_on{true};
    std::atomic<bool> control_running{true};
    int control_fd{-1};
    std::thread control_thread;
    Ring ring;
    bool peak_guard_enabled{false};
    float limiter_gain{1.0f};
    std::atomic<uint64_t> input_frames{0};
    std::atomic<uint64_t> output_frames{0};
    std::atomic<float> raw_peak_in{0.0f};
    std::atomic<float> peak_in{0.0f};
    std::atomic<float> peak_out{0.0f};
    std::mutex outputs_mutex;
    std::vector<OutputDevice> outputs;
    std::string selected_output_name;
    std::string sink_node_name{"ariasphere_sink"};
    struct spa_source* fallback_timer{};
    bool recreating_output{false};
};

App* g_app = nullptr;

struct FactoryPreset {
    const char* name;
    const char* file;
};

constexpr std::array<FactoryPreset, 13> kFactoryPresets = {{
    {"General", "General.xafx"},
    {"Music", "Music.xafx"},
    {"Voice", "Voice.xafx"},
    {"Volume Boost", "Volume_Boost.xafx"},
    {"Gaming", "Gaming.xafx"},
    {"Classic Processing", "Classic_Processing.xafx"},
    {"Light Processing", "Light_Processing.xafx"},
    {"Bass Boost", "Bass_Boost.xafx"},
    {"Streaming Video", "Streaming_Video.xafx"},
    {"Movies", "Movies.xafx"},
    {"TV", "TV.xafx"},
    {"Transcription", "Transcription.xafx"},
    {"Default", "Default.xafx"},
}};

std::string trim_copy(std::string value) {
    const auto first = value.find_first_not_of(" \t\r\n");
    if (first == std::string::npos) return {};
    const auto last = value.find_last_not_of(" \t\r\n");
    return value.substr(first, last - first + 1);
}

std::filesystem::path state_dir() {
    if (const char* xdg = std::getenv("XDG_CONFIG_HOME"); xdg && *xdg)
        return std::filesystem::path(xdg) / "voltrix-afx";
    if (const char* home = std::getenv("HOME"); home && *home)
        return std::filesystem::path(home) / ".config/voltrix-afx";
    return std::filesystem::path(".");
}

std::filesystem::path user_data_dir() {
    if (const char* xdg = std::getenv("XDG_DATA_HOME"); xdg && *xdg)
        return std::filesystem::path(xdg) / "voltrix-afx";
    if (const char* home = std::getenv("HOME"); home && *home)
        return std::filesystem::path(home) / ".local/share/voltrix-afx";
    return std::filesystem::path(".");
}

std::filesystem::path custom_presets_dir() {
    return user_data_dir() / "custom-presets";
}

std::filesystem::path autosave_dir() {
    return user_data_dir() / "autosave";
}

std::filesystem::path autosave_path_for_name(const std::string& name) {
    return autosave_dir() / (name + ".xafx");
}

const FactoryPreset* find_factory_preset(const std::string& name) {
    for (const auto& preset : kFactoryPresets)
        if (name == preset.name) return &preset;
    return nullptr;
}

std::string sanitize_preset_filename(const std::string& name) {
    std::string out;
    for (unsigned char c : name) {
        if (std::isalnum(c) || c == '_' || c == '-' || c == ' ')
            out.push_back(static_cast<char>(c));
    }
    return trim_copy(out);
}

std::filesystem::path custom_preset_path_for_name(const std::string& name) {
    const std::string safe = sanitize_preset_filename(name);
    if (safe.empty()) return {};
    return custom_presets_dir() / (safe + ".xafx");
}

std::vector<std::string> list_custom_presets() {
    std::vector<std::string> names;
    std::error_code ec;
    const auto dir = custom_presets_dir();
    if (!std::filesystem::exists(dir, ec)) return names;
    for (const auto& entry : std::filesystem::directory_iterator(dir, ec)) {
        if (!entry.is_regular_file()) continue;
        const auto ext = entry.path().extension();
        if (ext == ".xafx" || ext == ".fac") {
            const std::string stem = entry.path().stem().string();
            if (!find_factory_preset(stem) && std::find(names.begin(), names.end(), stem) == names.end())
                names.push_back(stem);
        }
    }
    std::sort(names.begin(), names.end());
    return names;
}

std::filesystem::path preset_path_for_name(const std::string& name) {
    if (const auto* preset = find_factory_preset(name)) {
        std::vector<std::filesystem::path> dirs;
        if (const char* env_dir = std::getenv("ARIASPHERE_PRESET_DIR"); env_dir && *env_dir)
            dirs.emplace_back(env_dir);
        dirs.push_back(user_data_dir() / "presets");
        dirs.emplace_back("/usr/share/voltrix/ariasphere/presets");
        std::error_code ec;
        if (auto exe = std::filesystem::read_symlink("/proc/self/exe", ec); !ec) {
            dirs.push_back(exe.parent_path() / "presets");
            dirs.push_back(exe.parent_path().parent_path() / "presets");
        }
        for (const auto& dir : dirs) {
            const auto candidate = dir / preset->file;
            if (std::filesystem::exists(candidate, ec))
                return candidate;
        }
        return {};
    }
    const auto custom = custom_preset_path_for_name(name);
    std::error_code ec;
    if (!custom.empty() && std::filesystem::exists(custom, ec))
        return custom;
    const std::string safe = sanitize_preset_filename(name);
    if (!safe.empty()) {
        const auto legacy = custom_presets_dir() / (safe + ".fac");
        if (std::filesystem::exists(legacy, ec))
            return legacy;
    }
    return {};
}

std::string load_saved_preset_name() {
    std::ifstream in(state_dir() / "current-preset");
    std::string name;
    std::getline(in, name);
    name = trim_copy(name);
    if (!preset_path_for_name(name).empty()) return name;
    return "General";
}

void save_preset_name(const std::string& name) {
    std::error_code ec;
    std::filesystem::create_directories(state_dir(), ec);
    std::ofstream out(state_dir() / "current-preset", std::ios::trunc);
    if (out) out << name << "\n";
}

std::string load_saved_output_name() {
    std::ifstream in(state_dir() / "output-node");
    std::string name;
    std::getline(in, name);
    return trim_copy(name);
}

void save_output_name(const std::string& name) {
    std::error_code ec;
    std::filesystem::create_directories(state_dir(), ec);
    std::ofstream out(state_dir() / "output-node", std::ios::trunc);
    if (out) out << name << "\n";
}

std::string discover_default_sink_cli(const std::string& skip_sink) {
    FILE* fp = ::popen("pactl get-default-sink 2>/dev/null", "r");
    if (fp) {
        char buf[512] = {};
        std::string res;
        if (std::fgets(buf, sizeof(buf), fp)) res = trim_copy(buf);
        ::pclose(fp);
        if (!res.empty() && res != skip_sink && res != "auto_null" && res != "fxsound_sink")
            return res;
    }
    fp = ::popen("pactl list short sinks 2>/dev/null", "r");
    if (fp) {
        char buf[512] = {};
        while (std::fgets(buf, sizeof(buf), fp)) {
            std::istringstream iss(buf);
            std::string idx, name;
            iss >> idx >> name;
            if (!name.empty() && name != skip_sink && name != "auto_null" && name != "fxsound_sink") {
                ::pclose(fp);
                return name;
            }
        }
        ::pclose(fp);
    }
    return {};
}

struct PersistentAudioSettings {
    int bands{kWindowsDefaultEqBands};
    float volume_leveling{0.0f};
    float master_gain{0.0f};
    float balance{0.0f};
    float filter_q{1.0f};
    bool power{true};
    bool peak_guard{false};
};

PersistentAudioSettings load_audio_settings() {
    PersistentAudioSettings settings;
    std::ifstream in(state_dir() / "audio-settings.conf");
    std::string line;
    while (std::getline(in, line)) {
        const auto split = line.find('=');
        if (split == std::string::npos) continue;
        const std::string key = line.substr(0, split);
        const std::string value = trim_copy(line.substr(split + 1));
        try {
            if (key == "bands") settings.bands = std::stoi(value);
            else if (key == "volume_leveling") settings.volume_leveling = std::stof(value);
            else if (key == "master_gain") settings.master_gain = std::stof(value);
            else if (key == "balance") settings.balance = std::stof(value);
            else if (key == "filter_q") settings.filter_q = std::stof(value);
            else if (key == "power") settings.power = (value != "0");
            else if (key == "peak_guard") settings.peak_guard = (value == "1" || value == "true");
        } catch (...) {
        }
    }

    if (!(settings.bands == 5 || settings.bands == 10 || settings.bands == 15 ||
          settings.bands == 20 || settings.bands == 31))
        settings.bands = kWindowsDefaultEqBands;
    settings.volume_leveling = std::clamp(
        std::round(settings.volume_leveling * 2.0f) / 2.0f, 0.0f, 4.0f);
    settings.master_gain = std::clamp(std::round(settings.master_gain), -20.0f, 20.0f);
    settings.balance = std::clamp(std::round(settings.balance), -20.0f, 20.0f);
    settings.filter_q = std::clamp(
        std::round(settings.filter_q * 2.0f) / 2.0f, 1.0f, 3.0f);
    return settings;
}

void save_audio_settings_unlocked(App& app) {
    std::error_code ec;
    std::filesystem::create_directories(state_dir(), ec);
    std::ofstream out(state_dir() / "audio-settings.conf", std::ios::trunc);
    if (!out) return;

    out << "bands=" << app.dsp.getNumEqBands() << '\n'
        << "volume_leveling=" << app.dsp.getVolumeLeveling() << '\n'
        << "master_gain=" << app.dsp.getMasterGain() << '\n'
        << "balance=" << app.dsp.getBalance() << '\n'
        << "filter_q=" << app.dsp.getFilterQ() << '\n'
        << "power=" << (app.power_on ? 1 : 0) << '\n'
        << "peak_guard=" << (app.peak_guard_enabled ? 1 : 0) << '\n';
}

std::filesystem::path default_preset_path(App& app) {
    if (const char* requested = std::getenv("ARIASPHERE_PRESET_PATH"); requested && *requested) {
        app.current_preset = "Custom";
        app.preset_modified = false;
        app.preset_dirty = false;
        return std::filesystem::path(requested);
    }

    app.current_preset = load_saved_preset_name();
    const auto autosave = autosave_path_for_name(app.current_preset);
    std::error_code ec;
    if (std::filesystem::exists(autosave, ec)) {
        app.preset_modified = true;
        app.preset_dirty = false;
        return autosave;
    }

    app.preset_modified = false;
    app.preset_dirty = false;
    return preset_path_for_name(app.current_preset);
}

bool apply_preset(App& app, const std::filesystem::path& preset_path) {
    if (preset_path.empty()) return false;
    const std::wstring preset_wide = std::filesystem::absolute(preset_path).wstring();

    if (app.dsp.loadPreset(preset_wide) != 0) {
        std::fprintf(stderr, "Ariasphere: failed to load preset: %s\n", preset_path.c_str());
        return false;
    }

    for (int effect = (int)DfxDsp::Fidelity; effect < (int)DfxDsp::NumEffects; ++effect) {
        const auto e = static_cast<DfxDsp::Effect>(effect);
        const float decoded = app.dsp.getEffectValue(e);
        app.dsp.setEffectValue(e, decoded * 10.0f);
    }

    const int bands = app.dsp.getNumEqBands();
    for (int band = 0; band < bands; ++band) {
        app.dsp.setEqBandFrequency(band, app.dsp.getEqBandFrequency(band));
        app.dsp.setEqBandBoostCut(band, app.dsp.getEqBandBoostCut(band));
    }
    return true;
}

bool autosave_current_preset_unlocked(App& app) {
    if (!app.preset_dirty) return true;
    const bool is_factory = find_factory_preset(app.current_preset) != nullptr;
    const auto dir = is_factory ? autosave_dir() : custom_presets_dir();
    if (!is_factory && preset_path_for_name(app.current_preset).empty())
        return true;

    std::error_code ec;
    std::filesystem::create_directories(dir, ec);
    if (ec) return false;

    std::wstring preset_name(app.current_preset.begin(), app.current_preset.end());
    if (app.dsp.savePreset(preset_name, dir.wstring()) != 0) {
        std::fprintf(stderr, "Ariasphere: failed to save preset: %s\n", app.current_preset.c_str());
        return false;
    }

    app.preset_dirty = false;
    app.last_autosave = std::chrono::steady_clock::now();
    return true;
}

void mark_preset_modified(App& app) {
    app.preset_modified = true;
    app.preset_dirty = true;
}

void configure_dsp(App& app) {
    if (app.dsp.setSignalFormat(32, 2, kRate, 32) != 0) {
        std::fprintf(stderr, "Ariasphere: setSignalFormat failed\n");
        return;
    }

    const auto settings = load_audio_settings();
    app.power_on = settings.power;
    if (std::getenv("ARIASPHERE_PEAK_GUARD") == nullptr)
        app.peak_guard_enabled = settings.peak_guard;
    app.dsp.powerOn(settings.power);
    app.dsp.setNumBands(settings.bands);

    const auto preset = default_preset_path(app);
    if (!apply_preset(app, preset)) {
        std::fprintf(stderr, "Ariasphere: preset load failed; leaving DSP flat\n");
    }

    app.dsp.setVolumeLeveling(settings.volume_leveling);
    app.dsp.setNormalization(0.0f);
    app.dsp.setFilterQ(settings.filter_q);
    app.dsp.setMasterGain(settings.master_gain);
    app.dsp.setBalance(settings.balance);
}

std::filesystem::path control_socket_path() {
    if (const char* runtime = std::getenv("XDG_RUNTIME_DIR"); runtime && *runtime)
        return std::filesystem::path(runtime) / "voltrix-afx/control.sock";
    if (const char* home = std::getenv("HOME"); home && *home)
        return std::filesystem::path(home) / ".cache/voltrix-afx/control.sock";
    return std::filesystem::path("/tmp/voltrix-afx-control.sock");
}

bool parse_float(const std::string& text, float& value) {
    char* end = nullptr;
    errno = 0;
    const float parsed = std::strtof(text.c_str(), &end);
    if (errno != 0 || end == text.c_str() || !end || *end != '\0' || !std::isfinite(parsed))
        return false;
    value = parsed;
    return true;
}

bool parse_int(const std::string& text, int& value) {
    char* end = nullptr;
    errno = 0;
    const long parsed = std::strtol(text.c_str(), &end, 10);
    if (errno != 0 || end == text.c_str() || !end || *end != '\0')
        return false;
    value = static_cast<int>(parsed);
    return true;
}

bool effect_from_name(std::string name, DfxDsp::Effect& effect) {
    std::transform(name.begin(), name.end(), name.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });

    if (name == "clarity" || name == "fidelity") {
        effect = DfxDsp::Fidelity;
    } else if (name == "ambience") {
        effect = DfxDsp::Ambience;
    } else if (name == "surround" || name == "surroundsound") {
        effect = DfxDsp::Surround;
    } else if (name == "dynamic" || name == "dynamicboost") {
        effect = DfxDsp::DynamicBoost;
    } else if (name == "bass" || name == "bassboost") {
        effect = DfxDsp::Bass;
    } else {
        return false;
    }
    return true;
}

std::string json_escape(const std::string& value) {
    std::string out;
    out.reserve(value.size() + 8);
    for (unsigned char c : value) {
        switch (c) {
            case '\\': out += "\\\\"; break;
            case '"': out += "\\\""; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[7];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out += static_cast<char>(c);
                }
        }
    }
    return out;
}

int create_output_stream(App& app);
std::string selected_output_name_copy(App& app);
void save_output_name(const std::string& node_name);

std::string strip_instance_suffix(const std::string& name) {
    const size_t dot = name.rfind('.');
    if (dot != std::string::npos && dot + 1 < name.size()) {
        const bool all_digits = std::all_of(name.begin() + static_cast<std::ptrdiff_t>(dot + 1),
                                            name.end(), [](unsigned char c) { return std::isdigit(c) != 0; });
        if (all_digits) return name.substr(0, dot);
    }
    return name;
}

bool sink_matches_target(const std::string& candidate, const std::string& target) {
    if (target.empty()) return false;
    return candidate == target || strip_instance_suffix(candidate) == strip_instance_suffix(target);
}

bool output_exists(App& app, const std::string& node_name);
void arm_fallback_timer(App& app, uint64_t timeout_ms);

bool output_stream_active(App& app) {
    if (!app.output) return false;
    const char* err = nullptr;
    const pw_stream_state st = pw_stream_get_state(app.output, &err);
    return st == PW_STREAM_STATE_CONNECTING || st == PW_STREAM_STATE_PAUSED || st == PW_STREAM_STATE_STREAMING;
}

void on_fallback_timer(void* userdata, uint64_t) {
    auto* app = static_cast<App*>(userdata);
    if (!app) return;
    const std::string current_selected = selected_output_name_copy(*app);
    const bool target_alive = !current_selected.empty() && output_exists(*app, current_selected);
    if (output_stream_active(*app) && target_alive) return;
    std::string picked;
    {
        std::lock_guard<std::mutex> lock(app->outputs_mutex);
        if (app->outputs.empty()) return;
        for (const auto& d : app->outputs) {
            if (sink_matches_target(d.name, app->selected_output_name)) {
                picked = d.name;
                break;
            }
        }
        if (picked.empty()) picked = app->outputs.front().name;
        app->selected_output_name = picked;
    }
    if (!picked.empty()) {
        std::fprintf(stderr, "Ariasphere output fallback -> %s\n", picked.c_str());
        if (create_output_stream(*app) == 0)
            save_output_name(picked);
    }
}

void arm_fallback_timer(App& app, uint64_t timeout_ms) {
    if (!app.loop || !app.fallback_timer) return;
    timespec ts{};
    ts.tv_sec = static_cast<time_t>(timeout_ms / 1000);
    ts.tv_nsec = static_cast<long>((timeout_ms % 1000) * 1000000ULL);
    pw_loop_update_timer(pw_main_loop_get_loop(app.loop), app.fallback_timer, &ts, nullptr, false);
}

void registry_global(void* userdata, uint32_t id, uint32_t,
                     const char* type, uint32_t,
                     const spa_dict* props) {
    auto* app = static_cast<App*>(userdata);
    if (!app || !type || !props || std::strcmp(type, PW_TYPE_INTERFACE_Node) != 0)
        return;

    const char* media_class = spa_dict_lookup(props, PW_KEY_MEDIA_CLASS);
    const char* node_name = spa_dict_lookup(props, PW_KEY_NODE_NAME);
    if (!media_class || !node_name || std::strcmp(media_class, "Audio/Sink") != 0)
        return;
    if (std::strcmp(node_name, app->sink_node_name.c_str()) == 0 ||
        std::strcmp(node_name, "fxsound_sink") == 0 ||
        std::strcmp(node_name, "auto_null") == 0)
        return;

    const char* description = spa_dict_lookup(props, PW_KEY_NODE_DESCRIPTION);
    if (!description || !*description)
        description = spa_dict_lookup(props, PW_KEY_NODE_NICK);
    if (!description || !*description)
        description = node_name;

    bool should_connect = false;
    {
        std::lock_guard<std::mutex> lock(app->outputs_mutex);
        auto it = std::find_if(app->outputs.begin(), app->outputs.end(),
                               [id](const OutputDevice& d) { return d.id == id; });
        OutputDevice value{id, node_name, description};
        if (it == app->outputs.end())
            app->outputs.push_back(std::move(value));
        else
            *it = std::move(value);

        std::sort(app->outputs.begin(), app->outputs.end(),
                  [](const OutputDevice& a, const OutputDevice& b) {
                      return a.description < b.description;
                  });
        if (!output_stream_active(*app) && (app->selected_output_name.empty() || sink_matches_target(node_name, app->selected_output_name))) {
            app->selected_output_name = node_name;
            should_connect = true;
        }
    }
    if (should_connect) {
        std::fprintf(stderr, "Ariasphere attaching to target sink: %s\n", node_name);
        create_output_stream(*app);
    }
}

void registry_global_remove(void* userdata, uint32_t id) {
    auto* app = static_cast<App*>(userdata);
    if (!app) return;

    bool selected_removed = false;
    {
        std::lock_guard<std::mutex> lock(app->outputs_mutex);
        for (const auto& d : app->outputs) {
            if (d.id == id && d.name == app->selected_output_name) {
                selected_removed = true;
                break;
            }
        }
        app->outputs.erase(
            std::remove_if(app->outputs.begin(), app->outputs.end(),
                           [id](const OutputDevice& d) { return d.id == id; }),
            app->outputs.end());
    }
    if (selected_removed) {
        std::fprintf(stderr, "Ariasphere target sink removed; scheduling fallback\n");
        arm_fallback_timer(*app, 300);
    }
}

const pw_registry_events kRegistryEvents = {
    PW_VERSION_REGISTRY_EVENTS,
    .global = registry_global,
    .global_remove = registry_global_remove,
};

std::string outputs_json(App& app) {
    std::lock_guard<std::mutex> lock(app.outputs_mutex);
    std::ostringstream out;
    out << "{\"ok\":true,\"selected\":\"" << json_escape(app.selected_output_name)
        << "\",\"outputs\":[";
    for (size_t i = 0; i < app.outputs.size(); ++i) {
        if (i) out << ",";
        const auto& device = app.outputs[i];
        out << "{\"id\":" << device.id
            << ",\"name\":\"" << json_escape(device.name)
            << "\",\"description\":\"" << json_escape(device.description) << "\"}";
    }
    out << "]}";
    return out.str();
}

bool output_exists(App& app, const std::string& node_name) {
    std::lock_guard<std::mutex> lock(app.outputs_mutex);
    return std::any_of(app.outputs.begin(), app.outputs.end(),
                       [&](const OutputDevice& d) { return d.name == node_name; });
}

std::string selected_output_name_copy(App& app) {
    std::lock_guard<std::mutex> lock(app.outputs_mutex);
    return app.selected_output_name;
}

std::string status_json(App& app) {
    std::lock_guard<std::mutex> lock(app.dsp_mutex);
    std::ostringstream out;
    out.setf(std::ios::fixed);
    out.precision(4);

    const bool is_custom = find_factory_preset(app.current_preset) == nullptr;
    out << "{\"ok\":true"
        << ",\"preset\":\"" << json_escape(app.current_preset) << "\""
        << ",\"custom\":" << (is_custom ? "true" : "false")
        << ",\"modified\":" << (app.preset_modified ? "true" : "false")
        << ",\"power\":" << (app.power_on ? "true" : "false")
        << ",\"peak_guard\":" << (app.peak_guard_enabled ? "true" : "false")
        << ",\"output\":\"" << json_escape(selected_output_name_copy(app)) << "\""
        << ",\"effects\":{"
        << "\"clarity\":" << app.dsp.getEffectValue(DfxDsp::Fidelity) * 10.0f
        << ",\"ambience\":" << app.dsp.getEffectValue(DfxDsp::Ambience) * 10.0f
        << ",\"surround\":" << app.dsp.getEffectValue(DfxDsp::Surround) * 10.0f
        << ",\"dynamic\":" << app.dsp.getEffectValue(DfxDsp::DynamicBoost) * 10.0f
        << ",\"bass\":" << app.dsp.getEffectValue(DfxDsp::Bass) * 10.0f
        << "}"
        << ",\"audio\":{"
        << "\"volume_leveling\":" << app.dsp.getVolumeLeveling()
        << ",\"master_gain\":" << app.dsp.getMasterGain()
        << ",\"balance\":" << app.dsp.getBalance()
        << ",\"filter_q\":" << app.dsp.getFilterQ()
        << "}"
        << ",\"bands\":" << app.dsp.getNumEqBands()
        << ",\"engine\":{\"rate\":" << kRate
        << ",\"channels\":" << kChannels
        << ",\"latency_frames\":" << kWindowsPrimeFrames
        << ",\"latency_ms\":" << kWindowsAverageDelayMs
        << ",\"input_frames\":" << app.input_frames.load(std::memory_order_relaxed)
        << ",\"output_frames\":" << app.output_frames.load(std::memory_order_relaxed)
        << ",\"underruns\":" << app.ring.underruns.load(std::memory_order_relaxed)
        << ",\"overruns\":" << app.ring.overruns.load(std::memory_order_relaxed)
        << "}"
        << ",\"eq\":[";

    for (int band = 0; band < app.dsp.getNumEqBands(); ++band) {
        if (band) out << ",";
        out << "{\"f\":" << app.dsp.getEqBandFrequency(band)
            << ",\"g\":" << app.dsp.getEqBandBoostCut(band) << "}";
    }

    out << "]"
        << ",\"meters\":{"
        << "\"input_peak\":" << app.raw_peak_in.load(std::memory_order_relaxed)
        << ",\"output_peak\":" << app.peak_out.load(std::memory_order_relaxed)
        << "}}";
    return out.str();
}

std::string presets_json() {
    const auto custom = list_custom_presets();
    std::ostringstream out;
    out << "{\"ok\":true,\"presets\":[";
    bool first = true;
    for (const auto& preset : kFactoryPresets) {
        if (!first) out << ",";
        first = false;
        out << "\"" << json_escape(preset.name) << "\"";
    }
    for (const auto& name : custom) {
        if (!first) out << ",";
        first = false;
        out << "\"" << json_escape(name) << "\"";
    }
    out << "],\"entries\":[";
    first = true;
    for (const auto& preset : kFactoryPresets) {
        if (!first) out << ",";
        first = false;
        out << "{\"name\":\"" << json_escape(preset.name) << "\",\"custom\":false}";
    }
    for (const auto& name : custom) {
        if (!first) out << ",";
        first = false;
        out << "{\"name\":\"" << json_escape(name) << "\",\"custom\":true}";
    }
    out << "]}";
    return out.str();
}

bool set_output_device(App& app, const std::string& node_name);

std::string handle_control_command(App& app, const std::string& input) {
    const std::string command = trim_copy(input);
    if (command.empty()) return "{\"ok\":false,\"error\":\"empty command\"}";

    if (command == "STATUS") return status_json(app);
    if (command == "PRESETS") return presets_json();
    if (command == "OUTPUTS") return outputs_json(app);
    if (command.rfind("OUTPUT ", 0) == 0) {
        const std::string node_name = trim_copy(command.substr(7));
        if (node_name.empty() || !output_exists(app, node_name))
            return "{\"ok\":false,\"error\":\"unknown output device\"}";
        if (!set_output_device(app, node_name))
            return "{\"ok\":false,\"error\":\"output switch failed\"}";
        return "{\"ok\":true}";
    }
    if (command == "METERS") {
        const float input_peak = app.raw_peak_in.exchange(0.0f, std::memory_order_relaxed);
        const float output_peak = app.peak_out.exchange(0.0f, std::memory_order_relaxed);
        std::ostringstream out;
        out.setf(std::ios::fixed);
        out.precision(6);
        out << "{\"ok\":true,\"input\":" << input_peak
            << ",\"output\":" << output_peak << "}";
        return out.str();
    }

    if (command == "SPECTRUM") {
        float bands[10] = {};
        {
            std::lock_guard<std::mutex> lock(app.dsp_mutex);
            app.dsp.getSpectrumBandValues(bands, 10);
        }

        std::ostringstream out;
        out.setf(std::ios::fixed);
        out.precision(6);
        out << "{\"ok\":true,\"bands\":[";
        for (int i = 0; i < 10; ++i) {
            if (i) out << ",";
            float value = std::isfinite(bands[i]) ? bands[i] : 0.0f;
            value = std::clamp(value, 0.0f, 1.0f);
            out << value;
        }
        out << "]}";
        return out.str();
    }

    if (command.rfind("PRESET ", 0) == 0) {
        const std::string name = trim_copy(command.substr(7));
        const auto preset_path = preset_path_for_name(name);
        if (preset_path.empty())
            return "{\"ok\":false,\"error\":\"unknown preset\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        if (!autosave_current_preset_unlocked(app))
            return "{\"ok\":false,\"error\":\"autosave failed\"}";

        const bool is_factory = find_factory_preset(name) != nullptr;
        const auto autosave = autosave_path_for_name(name);
        std::error_code ec;
        const bool has_autosave = is_factory && std::filesystem::exists(autosave, ec);
        const auto& load_path = has_autosave ? autosave : preset_path;
        if (!apply_preset(app, load_path))
            return "{\"ok\":false,\"error\":\"preset load failed\"}";

        app.current_preset = name;
        app.preset_modified = has_autosave;
        app.preset_dirty = false;
        save_preset_name(name);
        return "{\"ok\":true}";
    }

    if (command.rfind("SAVEPRESET ", 0) == 0) {
        const std::string safe = sanitize_preset_filename(command.substr(11));
        if (safe.empty() || find_factory_preset(safe) != nullptr)
            return "{\"ok\":false,\"error\":\"invalid or reserved preset name\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        std::error_code ec;
        const auto dir = custom_presets_dir();
        std::filesystem::create_directories(dir, ec);
        if (ec) return "{\"ok\":false,\"error\":\"cannot create custom presets dir\"}";

        std::wstring wname(safe.begin(), safe.end());
        if (app.dsp.savePreset(wname, dir.wstring()) != 0)
            return "{\"ok\":false,\"error\":\"save preset failed\"}";

        app.current_preset = safe;
        app.preset_modified = false;
        app.preset_dirty = false;
        save_preset_name(safe);
        return "{\"ok\":true}";
    }

    if (command == "SAVECURRENT") {
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        std::error_code ec;
        std::filesystem::path dir;
        std::string file_stem;
        if (const auto* factory = find_factory_preset(app.current_preset)) {
            dir = user_data_dir() / "presets";
            file_stem = std::filesystem::path(factory->file).stem().string();
        } else {
            dir = custom_presets_dir();
            file_stem = sanitize_preset_filename(app.current_preset);
            if (file_stem.empty() || find_factory_preset(file_stem) != nullptr)
                file_stem = "Custom";
            app.current_preset = file_stem;
        }
        std::filesystem::create_directories(dir, ec);
        if (ec) return "{\"ok\":false,\"error\":\"cannot create presets dir\"}";

        std::wstring wstem(file_stem.begin(), file_stem.end());
        if (app.dsp.savePreset(wstem, dir.wstring()) != 0)
            return "{\"ok\":false,\"error\":\"save current preset failed\"}";

        std::filesystem::remove(autosave_path_for_name(app.current_preset), ec);
        if (!find_factory_preset(app.current_preset))
            std::filesystem::remove(custom_presets_dir() / (file_stem + ".fac"), ec);
        app.preset_modified = false;
        app.preset_dirty = false;
        save_preset_name(app.current_preset);
        return "{\"ok\":true,\"preset\":\"" + json_escape(app.current_preset) + "\"}";
    }

    if (command.rfind("DELETEPRESET ", 0) == 0) {
        const std::string name = trim_copy(command.substr(13));
        if (find_factory_preset(name) != nullptr)
            return "{\"ok\":false,\"error\":\"cannot delete factory preset\"}";
        const auto custom = custom_preset_path_for_name(name);
        std::error_code ec;
        if (custom.empty() || !std::filesystem::exists(custom, ec))
            return "{\"ok\":false,\"error\":\"custom preset not found\"}";
        std::filesystem::remove(custom, ec);
        if (app.current_preset == name) {
            std::lock_guard<std::mutex> lock(app.dsp_mutex);
            const auto gen = preset_path_for_name("General");
            if (!gen.empty()) apply_preset(app, gen);
            app.current_preset = "General";
            app.preset_modified = false;
            app.preset_dirty = false;
            save_preset_name("General");
        }
        return "{\"ok\":true}";
    }

    if (command.rfind("EXPORTPRESET ", 0) == 0) {
        const std::filesystem::path target(trim_copy(command.substr(13)));
        if (target.empty() || !target.has_parent_path())
            return "{\"ok\":false,\"error\":\"invalid export path\"}";
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        const std::string stem = target.stem().string();
        std::wstring wname(stem.begin(), stem.end());
        if (app.dsp.savePreset(wname, target.parent_path().wstring()) != 0)
            return "{\"ok\":false,\"error\":\"export failed\"}";
        return "{\"ok\":true}";
    }

    if (command.rfind("IMPORTPRESET ", 0) == 0) {
        const std::filesystem::path src(trim_copy(command.substr(13)));
        std::error_code ec;
        if (src.empty() || !std::filesystem::exists(src, ec))
            return "{\"ok\":false,\"error\":\"preset file not found\"}";
        std::string safe = sanitize_preset_filename(src.stem().string());
        if (safe.empty()) safe = "Imported Preset";
        if (find_factory_preset(safe) != nullptr) safe += " Custom";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        if (!apply_preset(app, src))
            return "{\"ok\":false,\"error\":\"invalid .xafx preset\"}";
        const auto dir = custom_presets_dir();
        std::filesystem::create_directories(dir, ec);
        std::wstring wname(safe.begin(), safe.end());
        app.dsp.savePreset(wname, dir.wstring());
        app.current_preset = safe;
        app.preset_modified = false;
        app.preset_dirty = false;
        save_preset_name(safe);
        return "{\"ok\":true}";
    }

    if (command == "RESET") {
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        const auto* factory = find_factory_preset(app.current_preset);
        const std::string name = factory ? app.current_preset : "General";
        std::error_code ec;
        std::filesystem::remove(autosave_path_for_name(name), ec);
        if (const auto* target_factory = find_factory_preset(name))
            std::filesystem::remove(user_data_dir() / "presets" / target_factory->file, ec);
        const auto path = preset_path_for_name(name);
        if (path.empty() || !apply_preset(app, path))
            return "{\"ok\":false,\"error\":\"reset failed\"}";

        app.current_preset = name;
        app.preset_modified = false;
        app.preset_dirty = false;
        save_preset_name(name);
        return "{\"ok\":true}";
    }

    if (command.rfind("POWER ", 0) == 0) {
        const std::string value = trim_copy(command.substr(6));
        if (value != "0" && value != "1")
            return "{\"ok\":false,\"error\":\"power expects 0 or 1\"}";

        const bool on = value == "1";
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        app.dsp.powerOn(on);
        app.power_on = on;
        save_audio_settings_unlocked(app);
        return "{\"ok\":true}";
    }

    if (command.rfind("PEAKGUARD ", 0) == 0) {
        const std::string value = trim_copy(command.substr(10));
        if (value != "0" && value != "1")
            return "{\"ok\":false,\"error\":\"peakguard expects 0 or 1\"}";
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        app.peak_guard_enabled = (value == "1");
        save_audio_settings_unlocked(app);
        return "{\"ok\":true}";
    }

    if (command.rfind("EFFECT ", 0) == 0) {
        std::istringstream stream(command.substr(7));
        std::string effect_name, value_text;
        stream >> effect_name >> value_text;

        DfxDsp::Effect effect;
        float value = 0.0f;
        if (!effect_from_name(effect_name, effect) || !parse_float(value_text, value) ||
            value < 0.0f || value > 10.0f)
            return "{\"ok\":false,\"error\":\"invalid effect command\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        app.dsp.setEffectValue(effect, value);
        mark_preset_modified(app);
        return "{\"ok\":true}";
    }

    if (command.rfind("EQ ", 0) == 0 || command.rfind("EQFREQ ", 0) == 0) {
        const bool frequency = command.rfind("EQFREQ ", 0) == 0;
        const size_t prefix = frequency ? 7 : 3;

        std::istringstream stream(command.substr(prefix));
        std::string band_text, value_text;
        stream >> band_text >> value_text;

        int band = -1;
        float value = 0.0f;
        if (!parse_int(band_text, band) || !parse_float(value_text, value))
            return "{\"ok\":false,\"error\":\"invalid eq command\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        if (band < 0 || band >= app.dsp.getNumEqBands())
            return "{\"ok\":false,\"error\":\"eq band out of range\"}";

        if (frequency) {
            float min_freq = 0.0f, max_freq = 0.0f;
            app.dsp.getEqBandFrequencyRange(band, &min_freq, &max_freq);
            if (value < min_freq || value > max_freq)
                return "{\"ok\":false,\"error\":\"frequency out of range\"}";
            app.dsp.setEqBandFrequency(band, value);
        } else {
            if (value < -12.0f || value > 12.0f)
                return "{\"ok\":false,\"error\":\"gain out of range\"}";
            app.dsp.setEqBandBoostCut(band, value);
        }

        mark_preset_modified(app);
        return "{\"ok\":true}";
    }

    if (command.rfind("BANDS ", 0) == 0) {
        int bands = 0;
        if (!parse_int(trim_copy(command.substr(6)), bands) ||
            !(bands == 5 || bands == 10 || bands == 15 || bands == 20 || bands == 31))
            return "{\"ok\":false,\"error\":\"bands must be 5, 10, 15, 20, or 31\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        app.dsp.setNumBands(bands);
        save_audio_settings_unlocked(app);
        return "{\"ok\":true}";
    }

    if (command.rfind("AUDIO ", 0) == 0) {
        std::istringstream stream(command.substr(6));
        std::string control, value_text;
        stream >> control >> value_text;
        float value = 0.0f;
        if (!parse_float(value_text, value))
            return "{\"ok\":false,\"error\":\"invalid audio control\"}";

        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        if (control == "volume") {
            if (value < 0.0f || value > 4.0f)
                return "{\"ok\":false,\"error\":\"volume range is 0..4\"}";
            value = std::round(value * 2.0f) / 2.0f;
            app.dsp.setVolumeLeveling(value);
        } else if (control == "master") {
            if (value < -20.0f || value > 20.0f)
                return "{\"ok\":false,\"error\":\"master range is -20..20\"}";
            value = std::round(value);
            app.dsp.setMasterGain(value);
        } else if (control == "balance") {
            if (value < -20.0f || value > 20.0f)
                return "{\"ok\":false,\"error\":\"balance range is -20..20\"}";
            value = std::round(value);
            app.dsp.setBalance(value);
        } else if (control == "filterq") {
            if (value < 1.0f || value > 3.0f)
                return "{\"ok\":false,\"error\":\"filterq range is 1..3\"}";
            value = std::round(value * 2.0f) / 2.0f;
            app.dsp.setFilterQ(value);
        } else {
            return "{\"ok\":false,\"error\":\"unknown audio control\"}";
        }
        save_audio_settings_unlocked(app);
        return "{\"ok\":true}";
    }

    return "{\"ok\":false,\"error\":\"unknown command\"}";
}

void control_server(App* app) {
    const auto socket_path = control_socket_path();
    std::error_code ec;
    std::filesystem::create_directories(socket_path.parent_path(), ec);
    ::chmod(socket_path.parent_path().c_str(), 0700);
    ::unlink(socket_path.c_str());

    const int server = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (server < 0) {
        std::perror("Ariasphere control socket");
        return;
    }

    sockaddr_un address{};
    address.sun_family = AF_UNIX;
    const std::string socket_string = socket_path.string();
    if (socket_string.size() >= sizeof(address.sun_path)) {
        ::close(server);
        return;
    }
    std::strncpy(address.sun_path, socket_string.c_str(), sizeof(address.sun_path) - 1);

    if (::bind(server, reinterpret_cast<sockaddr*>(&address), sizeof(address)) < 0) {
        std::perror("Ariasphere control bind");
        ::close(server);
        return;
    }

    ::chmod(socket_path.c_str(), 0600);
    if (::listen(server, 8) < 0) {
        std::perror("Ariasphere control listen");
        ::close(server);
        ::unlink(socket_path.c_str());
        return;
    }

    app->control_fd = server;
    std::fprintf(stderr, "Ariasphere control: %s\n", socket_path.c_str());

    while (app->control_running.load(std::memory_order_relaxed)) {
        const auto now = std::chrono::steady_clock::now();
        if (now - app->last_autosave >= std::chrono::seconds(30)) {
            std::lock_guard<std::mutex> lock(app->dsp_mutex);
            if (app->preset_dirty)
                autosave_current_preset_unlocked(*app);
            else
                app->last_autosave = now;
        }

        pollfd item{server, POLLIN, 0};
        const int ready = ::poll(&item, 1, 250);
        if (ready <= 0 || !(item.revents & POLLIN)) continue;

        const int client = ::accept4(server, nullptr, nullptr, SOCK_CLOEXEC);
        if (client < 0) continue;

        char buffer[8192] = {};
        const ssize_t received = ::recv(client, buffer, sizeof(buffer) - 1, 0);
        if (received > 0) {
            buffer[received] = '\0';
            std::string response = handle_control_command(*app, buffer);
            response.push_back('\n');
            ::send(client, response.data(), response.size(), MSG_NOSIGNAL);
        }
        ::close(client);
    }

    ::close(server);
    app->control_fd = -1;
    ::unlink(socket_path.c_str());
}

void update_peak_max(std::atomic<float>& target, float value) {
    float current = target.load(std::memory_order_relaxed);
    while (value > current &&
           !target.compare_exchange_weak(current, value,
                                         std::memory_order_relaxed,
                                         std::memory_order_relaxed)) {
    }
}

static inline float soft_limit_sample(float x) {
    constexpr float kSoftKnee = 0.90f;
    const float ax = std::fabs(x);
    if (ax <= kSoftKnee)
        return x;
    const float headroom = kPeakCeiling - kSoftKnee;
    const float excess = (ax - kSoftKnee) / headroom;
    const float limited = kSoftKnee + headroom * std::tanh(excess);
    return x < 0.0f ? -limited : limited;
}

void apply_peak_guard(App& app, float* samples, size_t frames) {
    float peak = 0.0f;
    for (size_t i = 0; i < frames * 2; ++i)
        peak = std::max(peak, std::fabs(samples[i]));
    update_peak_max(app.peak_in, peak);

    if (!app.peak_guard_enabled) {
        app.limiter_gain = 1.0f;
        update_peak_max(app.peak_out, peak);
        return;
    }

    // Per-sample smooth envelope follower (~0.5 ms attack, ~800 ms release at 48 kHz)
    // to prevent buffer-boundary step clicks and audible volume pumping.
    constexpr float kAttackCoeff = 0.045f;
    constexpr float kReleaseCoeff = 0.000025f;
    float out_peak = 0.0f;
    float gain = app.limiter_gain;
    for (size_t f = 0; f < frames; ++f) {
        const size_t idx = f * 2;
        const float frame_peak = std::max(std::fabs(samples[idx]), std::fabs(samples[idx + 1]));
        const float target = (frame_peak > kPeakCeiling && frame_peak > 0.0f)
            ? (kPeakCeiling / frame_peak)
            : 1.0f;
        const float coeff = (target < gain) ? kAttackCoeff : kReleaseCoeff;
        gain += (target - gain) * coeff;

        const float l = soft_limit_sample(samples[idx] * gain);
        const float r = soft_limit_sample(samples[idx + 1] * gain);
        samples[idx] = l;
        samples[idx + 1] = r;
        out_peak = std::max(out_peak, std::max(std::fabs(l), std::fabs(r)));
    }
    app.limiter_gain = gain;
    update_peak_max(app.peak_out, out_peak);
}

void on_sink_state(void* userdata, pw_stream_state old_state, pw_stream_state state, const char* error) {
    std::fprintf(stderr, "Ariasphere sink: %s -> %s%s%s\n",
        pw_stream_state_as_string(old_state), pw_stream_state_as_string(state),
        error ? " (" : "", error ? error : "");
    if (error) std::fprintf(stderr, ")\n");
    if (auto* app = static_cast<App*>(userdata); app && state != PW_STREAM_STATE_STREAMING) {
        app->ring.reset();
        app->limiter_gain = 1.0f;
    }
}

void on_output_state(void* userdata, pw_stream_state old_state, pw_stream_state state, const char* error) {
    std::fprintf(stderr, "Ariasphere output: %s -> %s%s%s\n",
        pw_stream_state_as_string(old_state), pw_stream_state_as_string(state),
        error ? " (" : "", error ? error : "");
    if (error) std::fprintf(stderr, ")\n");
    if (auto* app = static_cast<App*>(userdata); app) {
        if (state != PW_STREAM_STATE_STREAMING) {
            app->ring.primed.store(false, std::memory_order_release);
        }
        if (!app->recreating_output &&
            (state == PW_STREAM_STATE_ERROR ||
             (state == PW_STREAM_STATE_UNCONNECTED && old_state != PW_STREAM_STATE_UNCONNECTED))) {
            arm_fallback_timer(*app, 500);
        }
    }
}

void on_param_changed(void*, uint32_t id, const struct spa_pod* param) {
    if (id != SPA_PARAM_Format || !param) return;
    spa_audio_info_raw info{};
    if (spa_format_audio_raw_parse(param, &info) >= 0) {
        std::fprintf(stderr, "Ariasphere negotiated audio: format=%d rate=%u channels=%u\n",
            (int)info.format, info.rate, info.channels);
    }
}

void on_sink_process(void* userdata) {
    auto* app = static_cast<App*>(userdata);
    pw_buffer* pb = pw_stream_dequeue_buffer(app->sink);
    if (!pb) return;
    spa_buffer* sb = pb->buffer;
    if (!sb || sb->n_datas == 0) { pw_stream_queue_buffer(app->sink, pb); return; }
    spa_data& d = sb->datas[0];
    if (!d.data || !d.chunk) { pw_stream_queue_buffer(app->sink, pb); return; }

    auto* ptr = reinterpret_cast<float*>(static_cast<uint8_t*>(d.data) + d.chunk->offset);
    size_t frames = d.chunk->size / (sizeof(float) * kChannels);
    if (frames > 0) {
        float raw_peak = 0.0f;
        for (size_t i = 0; i < frames * kChannels; ++i)
            raw_peak = std::max(raw_peak, std::fabs(ptr[i]));
        update_peak_max(app->raw_peak_in, raw_peak);

        int rc = 0;
        {
            std::lock_guard<std::mutex> lock(app->dsp_mutex);
            rc = app->dsp.processAudio(reinterpret_cast<short int*>(ptr),
                                       reinterpret_cast<short int*>(ptr),
                                       static_cast<int>(frames), 0);
        }
        if (rc == 0) {
            apply_peak_guard(*app, ptr, frames);
            // Match 45% sink loudness at 50% UI volume ((0.45 / 0.50)^3 = 0.729) without changing visual %.
            constexpr float kOutputTrim = 0.729f;
            for (size_t i = 0; i < frames * kChannels; ++i)
                ptr[i] *= kOutputTrim;
            app->ring.push(ptr, frames);
            app->input_frames.fetch_add(frames, std::memory_order_relaxed);
        }
    }
    pw_stream_queue_buffer(app->sink, pb);
}

void on_output_process(void* userdata) {
    auto* app = static_cast<App*>(userdata);
    pw_buffer* pb = pw_stream_dequeue_buffer(app->output);
    if (!pb) return;
    spa_buffer* sb = pb->buffer;
    if (!sb || sb->n_datas == 0) { pw_stream_queue_buffer(app->output, pb); return; }
    spa_data& d = sb->datas[0];
    if (!d.data || !d.chunk) { pw_stream_queue_buffer(app->output, pb); return; }

    size_t max_frames = d.maxsize / (sizeof(float) * kChannels);
    size_t frames = pb->requested ? std::min<size_t>(pb->requested, max_frames) : max_frames;
    auto* ptr = reinterpret_cast<float*>(d.data);
    app->ring.pop(ptr, frames);
    d.chunk->offset = 0;
    d.chunk->stride = sizeof(float) * kChannels;
    d.chunk->size = static_cast<uint32_t>(frames * sizeof(float) * kChannels);
    app->output_frames.fetch_add(frames, std::memory_order_relaxed);
    pw_stream_queue_buffer(app->output, pb);
}

const pw_stream_events kSinkEvents = {
    PW_VERSION_STREAM_EVENTS,
    .state_changed = on_sink_state,
    .param_changed = on_param_changed,
    .process = on_sink_process,
};

const pw_stream_events kOutputEvents = {
    PW_VERSION_STREAM_EVENTS,
    .state_changed = on_output_state,
    .param_changed = on_param_changed,
    .process = on_output_process,
};

int create_output_stream(App& app) {
    const char* output_name = std::getenv("ARIASPHERE_OUTPUT_NAME");
    if (!output_name || !*output_name) output_name = "ariasphere_processed_output";

    if (app.output) {
        app.recreating_output = true;
        spa_hook_remove(&app.output_listener);
        pw_stream_destroy(app.output);
        app.output = nullptr;
        app.recreating_output = false;
    }
    app.ring.reset();

    const std::string selected_output = selected_output_name_copy(app);

    pw_properties* out_props = pw_properties_new(
        PW_KEY_MEDIA_TYPE, "Audio",
        PW_KEY_MEDIA_CATEGORY, "Playback",
        PW_KEY_MEDIA_ROLE, "DSP",
        PW_KEY_NODE_NAME, output_name,
        PW_KEY_NODE_DESCRIPTION, "Ariasphere Processed Output",
        PW_KEY_NODE_AUTOCONNECT, "true",
        // Never allow WirePlumber to fall back or move our processed stream onto ariasphere_sink (feedback loop).
        "node.dont-fallback", "true",
        "node.dont-reconnect", "true",
        "node.link-group", "ariasphere-afx",
        "node.passive", "true",
        PW_KEY_NODE_LATENCY, kWindowsPipeWireLatency,
        "audio.channels", "2",
        "audio.position", "[ FL FR ]",
        nullptr);
    if (!out_props) return -ENOMEM;
    if (!selected_output.empty() && selected_output != app.sink_node_name) {
        pw_properties_set(out_props, PW_KEY_TARGET_OBJECT, selected_output.c_str());
    }

    app.output = pw_stream_new(
        app.core,
        "Ariasphere Processed Output",
        out_props);
    if (!app.output) return -ENOMEM;
    pw_stream_add_listener(app.output, &app.output_listener, &kOutputEvents, &app);

    uint8_t buffer[1024];
    spa_audio_info_raw info{};
    info.format = SPA_AUDIO_FORMAT_F32;
    info.rate = kRate;
    info.channels = kChannels;
    info.position[0] = SPA_AUDIO_CHANNEL_FL;
    info.position[1] = SPA_AUDIO_CHANNEL_FR;

    spa_pod_builder builder = SPA_POD_BUILDER_INIT(buffer, sizeof(buffer));
    const spa_pod* params[1] = {
        spa_format_audio_raw_build(&builder, SPA_PARAM_EnumFormat, &info)
    };

    const int rc = pw_stream_connect(
        app.output,
        PW_DIRECTION_OUTPUT,
        PW_ID_ANY,
        static_cast<pw_stream_flags>(
            PW_STREAM_FLAG_AUTOCONNECT |
            PW_STREAM_FLAG_MAP_BUFFERS |
            PW_STREAM_FLAG_RT_PROCESS),
        params,
        1);

    if (rc < 0) {
        spa_hook_remove(&app.output_listener);
        pw_stream_destroy(app.output);
        app.output = nullptr;
    }
    return rc;
}

int switch_output_on_loop(struct spa_loop*, bool, uint32_t,
                          const void* data, size_t size, void* userdata) {
    auto* app = static_cast<App*>(userdata);
    if (!app || !data || size == 0) return -EINVAL;

    const char* value = static_cast<const char*>(data);
    const size_t len = strnlen(value, size);
    if (len == 0 || len >= size) return -EINVAL;

    std::string previous;
    {
        std::lock_guard<std::mutex> lock(app->outputs_mutex);
        previous = app->selected_output_name;
        app->selected_output_name.assign(value, len);
    }

    const int rc = create_output_stream(*app);
    if (rc < 0) {
        {
            std::lock_guard<std::mutex> lock(app->outputs_mutex);
            app->selected_output_name = previous;
        }
        create_output_stream(*app);
        return rc;
    }
    return 0;
}

bool set_output_device(App& app, const std::string& node_name) {
    if (!app.loop || node_name.empty()) return false;

    const int rc = pw_loop_invoke(
        pw_main_loop_get_loop(app.loop),
        switch_output_on_loop,
        0,
        node_name.c_str(),
        node_name.size() + 1,
        true,
        &app);

    if (rc < 0) return false;
    save_output_name(node_name);
    return true;
}

int connect_streams(App& app) {
    const char* sink_description = std::getenv("ARIASPHERE_SINK_DESCRIPTION");
    if (!sink_description || !*sink_description) sink_description = "Ariasphere";

    auto* sink_props = pw_properties_new(
        PW_KEY_MEDIA_TYPE, "Audio",
        PW_KEY_MEDIA_CATEGORY, "Playback",
        PW_KEY_MEDIA_ROLE, "DSP",
        PW_KEY_MEDIA_CLASS, "Audio/Sink",
        PW_KEY_NODE_NAME, app.sink_node_name.c_str(),
        PW_KEY_NODE_DESCRIPTION, sink_description,
        PW_KEY_NODE_NICK, sink_description,
        PW_KEY_NODE_VIRTUAL, "true",
        PW_KEY_NODE_AUTOCONNECT, "false",
        // Share link-group with ariasphere_processed_output so PipeWire schedules
        // both streams on the real output clock domain (prevents split-clock stalls
        // and accidental microphone clocking that freeze Spotify playback).
        "node.link-group", "ariasphere-afx",
        PW_KEY_NODE_LATENCY, kWindowsPipeWireLatency,
        "audio.channels", "2",
        "audio.position", "[ FL FR ]",
        nullptr);

    app.sink = pw_stream_new(
        app.core,
        "Ariasphere",
        sink_props);
    if (!app.sink) return -ENOMEM;
    pw_stream_add_listener(app.sink, &app.sink_listener, &kSinkEvents, &app);

    uint8_t buffer[1024];
    spa_audio_info_raw info{};
    info.format = SPA_AUDIO_FORMAT_F32;
    info.rate = kRate;
    info.channels = kChannels;
    info.position[0] = SPA_AUDIO_CHANNEL_FL;
    info.position[1] = SPA_AUDIO_CHANNEL_FR;

    spa_pod_builder builder = SPA_POD_BUILDER_INIT(buffer, sizeof(buffer));
    const spa_pod* params[1] = {
        spa_format_audio_raw_build(&builder, SPA_PARAM_EnumFormat, &info)
    };

    int rc = pw_stream_connect(
        app.sink,
        PW_DIRECTION_INPUT,
        PW_ID_ANY,
        static_cast<pw_stream_flags>(
            PW_STREAM_FLAG_MAP_BUFFERS |
            PW_STREAM_FLAG_RT_PROCESS),
        params,
        1);
    if (rc < 0) return rc;

    app.fallback_timer = pw_loop_add_timer(pw_main_loop_get_loop(app.loop), on_fallback_timer, &app);
    arm_fallback_timer(app, 1500);
    if (!output_exists(app, app.selected_output_name))
        return 0;
    return create_output_stream(app);
}

void handle_signal(int) {
    if (g_app && g_app->loop) pw_main_loop_quit(g_app->loop);
}

void destroy_pipewire(App& app) {
    if (app.fallback_timer && app.loop) {
        pw_loop_destroy_source(pw_main_loop_get_loop(app.loop), app.fallback_timer);
        app.fallback_timer = nullptr;
    }
    if (app.output) { spa_hook_remove(&app.output_listener); pw_stream_destroy(app.output); app.output = nullptr; }
    if (app.sink) { spa_hook_remove(&app.sink_listener); pw_stream_destroy(app.sink); app.sink = nullptr; }
    spa_hook_remove(&app.registry_listener);
    if (app.registry) { pw_proxy_destroy(reinterpret_cast<pw_proxy*>(app.registry)); app.registry = nullptr; }
    if (app.core) { pw_core_disconnect(app.core); app.core = nullptr; }
    if (app.context) { pw_context_destroy(app.context); app.context = nullptr; }
    if (app.loop) { pw_main_loop_destroy(app.loop); app.loop = nullptr; }
    pw_deinit();
}

} // namespace

int main(int argc, char** argv) {
    pw_init(&argc, &argv);
    App app;
    g_app = &app;
    std::signal(SIGINT, handle_signal);
    std::signal(SIGTERM, handle_signal);

    if (const char* sn = std::getenv("ARIASPHERE_SINK_NAME"); sn && *sn)
        app.sink_node_name = sn;

    if (const char* guard = std::getenv("ARIASPHERE_PEAK_GUARD")) {
        const std::string value = trim_copy(guard);
        app.peak_guard_enabled =
            value == "1" || value == "true" || value == "TRUE" ||
            value == "yes" || value == "YES" || value == "on" || value == "ON";
    }

    configure_dsp(app);

    if (const char* target_object = std::getenv("ARIASPHERE_TARGET_OBJECT");
        target_object && *target_object) {
        app.selected_output_name = target_object;
    } else {
        app.selected_output_name = load_saved_output_name();
    }
    if (app.selected_output_name.empty() || app.selected_output_name == app.sink_node_name) {
        app.selected_output_name = discover_default_sink_cli(app.sink_node_name);
        if (!app.selected_output_name.empty())
            save_output_name(app.selected_output_name);
    }

    app.loop = pw_main_loop_new(nullptr);
    if (!app.loop) return 2;

    app.context = pw_context_new(pw_main_loop_get_loop(app.loop), nullptr, 0);
    if (!app.context) {
        pw_main_loop_destroy(app.loop);
        pw_deinit();
        return 2;
    }

    app.core = pw_context_connect(app.context, nullptr, 0);
    if (!app.core) {
        pw_context_destroy(app.context);
        pw_main_loop_destroy(app.loop);
        pw_deinit();
        return 2;
    }

    app.registry = pw_core_get_registry(app.core, PW_VERSION_REGISTRY, 0);
    if (!app.registry) {
        pw_core_disconnect(app.core);
        pw_context_destroy(app.context);
        pw_main_loop_destroy(app.loop);
        pw_deinit();
        return 2;
    }
    pw_registry_add_listener(app.registry, &app.registry_listener, &kRegistryEvents, &app);

    int rc = connect_streams(app);
    if (rc < 0) {
        std::fprintf(stderr, "Ariasphere PipeWire connect failed: %s\n", spa_strerror(rc));
        destroy_pipewire(app);
        return 3;
    }

    std::fprintf(stderr,
        "Ariasphere Audio FX ready: 48kHz stereo -> output=%s; preset=%s; EQ=%d-band\n",
        app.selected_output_name.empty() ? "default" : app.selected_output_name.c_str(),
        app.current_preset.c_str(),
        app.dsp.getNumEqBands());

    app.control_thread = std::thread(control_server, &app);
    pw_main_loop_run(app.loop);

    app.control_running.store(false, std::memory_order_relaxed);
    if (app.control_thread.joinable())
        app.control_thread.join();

    {
        std::lock_guard<std::mutex> lock(app.dsp_mutex);
        autosave_current_preset_unlocked(app);
        save_audio_settings_unlocked(app);
    }

    destroy_pipewire(app);
    return 0;
}
