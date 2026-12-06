#pragma once
#include <algorithm>
#include <cstdint>
#include <optional>
#include <span>
#include "upstream/nvt_stylus.hpp"

namespace sheng {
// An absolute pressure sample, not an input event. In particular, receiving
// a Bluetooth report alone must never manufacture a position or a pen-down.
inline std::optional<unsigned> pressure(nvt::StylusModel model, std::span<const uint8_t> report) {
    if (report.size() < 3 || report[0] != 5) return {};
    return std::min<unsigned>(report[1] | (unsigned(report[2]) << 8),
                              nvt::stylusProfile(model).maximum_pressure);
}
struct Position { int x, y, tilt_x, tilt_y; };
struct Scan { std::optional<Position> in_range; };
// Input is a complete, transport-validated NT36532E frame. An ignored frame
// is distinct from a valid stylus scan with no tip in range.
class ScreenPen {
    nvt::StylusDecoder decoder;
public:
    explicit ScreenPen(nvt::StylusModel model) : decoder(model) {}
    void reset() { decoder.reset(); }
    std::optional<Scan> read(std::span<const uint8_t> frame,
                             const nvt::StylusMutualMatrix *interference = nullptr) {
        nvt::RawStylusFrame raw;
        if (!nvt::parseRawStylusFrame(frame.data(), frame.size(), raw)) return {};
        if (interference) nvt::preprocessStylusInterference(raw, *interference);
        auto result = decoder.process(raw);
        if (!result.active) return Scan{};
        const auto &c = result.coordinates;
        return Scan{Position{std::clamp(c.tip_y,0,30479),20319-std::clamp(c.tip_x,0,20319),
                             std::clamp(c.tilt_x,-60,60),-std::clamp(c.tilt_y,-60,60)}};
    }
};
}
